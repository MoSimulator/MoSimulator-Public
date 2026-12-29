using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Steamworks;
using UnityEngine;

namespace GameSystems.Modding
{
    /// <summary>
    /// The LZ4 "quick load" copies of LZMA mod bundles, kept in persistentDataPath/ModCache (see
    /// <see cref="ModBundles.OpenAsync"/> for why). Each copy is named for its original's file name, size
    /// and time, so a mod that has been updated never opens an old copy, and records where its original
    /// is, so copies of mods that have gone can be found and removed.
    ///
    /// A copy takes about twice its mod's space, so while the disk holding them has less than
    /// <see cref="MinFreeDiskBytes"/> free none are made, and those not in use are removed. Players can turn
    /// copies off altogether (<see cref="SetEnabled"/>, the Quick-Load Mods setting).
    /// </summary>
    public static class ModCache
    {
        public const long MinFreeDiskBytes = 10L * 1024 * 1024 * 1024;

        private const string SourceSuffix = ".source";
        private const string PartialSuffix = ".partial";

        private static readonly Regex WorkshopItem =
            new(@"[\\/]workshop[\\/]content[\\/]\d+[\\/](\d+)(?:[\\/]|$)", RegexOptions.IgnoreCase);

        // File names of copies opened this session. A bundle reads its file long after opening (audio streams
        // from it), so these stay until their mod is released.
        private static readonly HashSet<string> Open = new(StringComparer.OrdinalIgnoreCase);
        private static bool _tidied;

        /// <summary>Whether copies are made and used. Off removes the ones not in use.</summary>
        public static bool Enabled { get; private set; } = true;

        private static string Folder => Path.Combine(Application.persistentDataPath, "ModCache");

        /// <summary>The up-to-date copy of a bundle if there is one, otherwise the bundle itself.</summary>
        public static string ReadablePath(string bundlePath)
        {
            var copy = Enabled && File.Exists(bundlePath) ? CopyPath(bundlePath) : null;
            if (copy == null || !File.Exists(copy))
            {
                return bundlePath;
            }

            Open.Add(Path.GetFileName(copy));
            return copy;
        }

        public static void SetEnabled(bool enabled)
        {
            if (enabled == Enabled)
            {
                return;
            }

            Enabled = enabled;
            if (!enabled)
            {
                RemoveCopies(_ => true);
            }
        }

        /// <summary>
        /// Whether a copy may be made: copies are enabled and there is space. When there is not space, copies
        /// not in use are removed to give it back.
        /// </summary>
        public static bool CanMakeCopy()
        {
            if (!Enabled)
            {
                return false;
            }

            if (!SystemResources.TryGetFreeDiskBytes(Application.persistentDataPath, out var free) ||
                free >= MinFreeDiskBytes)
            {
                return true;
            }

            RemoveCopies(_ => true);
            return false;
        }

        public static IEnumerator MakeCopy(string bundlePath, Action<float> onProgress)
        {
            var copy = CopyPath(bundlePath);
            Directory.CreateDirectory(Folder);
            var partial = copy + PartialSuffix;
            var request = AssetBundle.RecompressAssetBundleAsync(bundlePath, partial, BuildCompression.LZ4Runtime);
            while (!request.isDone)
            {
                onProgress(request.progress);
                yield return null;
            }

            try
            {
                if (!request.success)
                {
                    Debug.LogWarning($"Could not make an LZ4 copy of '{bundlePath}' ({request.result}): {request.humanReadableResult}");
                    File.Delete(partial);
                    yield break;
                }

                var source = Path.GetFullPath(bundlePath);
                File.Move(partial, copy);
                File.WriteAllText(copy + SourceSuffix, source);

                // Copies of earlier versions of this mod, left when it updated.
                RemoveCopies(entry => SamePath(entry.Source, source) && !SamePath(entry.Copy, copy));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"Could not keep the LZ4 copy of '{bundlePath}': {exception.Message}");
            }
        }

        /// <summary>
        /// Removes the copies of every bundle under <paramref name="folder"/>, for a mod being uninstalled
        /// or updated. Call once its bundles are closed.
        /// </summary>
        public static void ForgetCopiesUnder(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return;
            }

            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                       Path.DirectorySeparatorChar;
            RemoveCopies(entry => entry.Source != null &&
                                  entry.Source.StartsWith(root, StringComparison.OrdinalIgnoreCase), includeOpen: true);
        }

        /// <summary>
        /// Once a session, before mods load. Removes copies whose original is gone or has changed, or belongs
        /// to a Workshop item no longer subscribed to (when Steam is running), plus every copy while disk space
        /// is short or copies are off. A copy with no record of its original, as made before there were records, goes too.
        /// </summary>
        public static void Tidy()
        {
            if (_tidied || !Directory.Exists(Folder))
            {
                return;
            }

            _tidied = true;
            foreach (var partial in Directory.GetFiles(Folder, "*" + PartialSuffix))
            {
                TryDelete(partial);
            }

            var lowOnDisk = SystemResources.TryGetFreeDiskBytes(Folder, out var free) && free < MinFreeDiskBytes;
            RemoveCopies(entry => !Enabled || lowOnDisk || !IsCurrent(entry));

            foreach (var record in Directory.GetFiles(Folder, "*" + SourceSuffix))
            {
                if (!File.Exists(record.Substring(0, record.Length - SourceSuffix.Length)))
                {
                    TryDelete(record);
                }
            }
        }

        /// <summary>Named for the original's size and time as well, so an updated mod gets a fresh copy.</summary>
        private static string CopyPath(string bundlePath)
        {
            var source = new FileInfo(bundlePath);
            return Path.Combine(Folder, $"{source.Name}_{source.Length:x}_{source.LastWriteTimeUtc.Ticks:x}");
        }

        private static bool IsCurrent((string Copy, string Source) entry)
        {
            if (entry.Source == null || !File.Exists(entry.Source) || !SamePath(CopyPath(entry.Source), entry.Copy))
            {
                return false;
            }

            var item = WorkshopItem.Match(entry.Source);
            if (!item.Success || !SteamClient.IsValid)
            {
                return true;
            }

            try
            {
                return new Steamworks.Ugc.Item(ulong.Parse(item.Groups[1].Value)).IsSubscribed;
            }
            catch (Exception)
            {
                return true;
            }
        }

        private static void RemoveCopies(Func<(string Copy, string Source), bool> which, bool includeOpen = false)
        {
            if (!Directory.Exists(Folder))
            {
                return;
            }

            var copies = Directory.GetFiles(Folder)
                .Where(file => !file.EndsWith(SourceSuffix) && !file.EndsWith(PartialSuffix))
                .ToList();
            foreach (var copy in copies)
            {
                var name = Path.GetFileName(copy);
                if (!includeOpen && Open.Contains(name))
                {
                    continue;
                }

                var record = copy + SourceSuffix;
                if (!which((copy, ReadSource(record))) || !TryDelete(copy))
                {
                    continue;
                }

                TryDelete(record);
                Open.Remove(name);
            }
        }

        private static string ReadSource(string record)
        {
            try
            {
                return File.Exists(record) ? File.ReadAllText(record).Trim() : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static bool SamePath(string a, string b) =>
            a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        private static bool TryDelete(string file)
        {
            try
            {
                File.Delete(file);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Still open (Windows will not delete it); the next startup's tidy gets it.
                return false;
            }
        }
    }
}
