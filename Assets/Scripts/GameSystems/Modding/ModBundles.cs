using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameSystems.Management;
using RobotFramework;
using UnityEngine;

namespace GameSystems.Modding
{
    /// <summary>
    /// Checks shared by everything that opens mod bundles and assemblies, so they agree on what is already
    /// open. Unity refuses to open a bundle whose files are already open however the second copy was
    /// reached, so identity here is the bundle's name rather than the folder it was found in.
    /// </summary>
    public static class ModBundles
    {
        private const string RobotCountKeyPrefix = "ModRobotCount_";
        private const string RobotsKeyPrefix = "ModRobots_";

        /// <summary>The open bundle with this name, or null. Names are the manifest's bundle id.</summary>
        public static AssetBundle FindLoaded(string bundleName)
        {
            if (string.IsNullOrWhiteSpace(bundleName))
            {
                return null;
            }

            return AssetBundle.GetAllLoadedAssetBundles().FirstOrDefault(bundle =>
                bundle != null && string.Equals(bundle.name, bundleName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Opens a mod bundle, from an LZ4 copy if the original is LZMA, making that copy the first time
        /// (see <see cref="ModCache"/>).
        ///
        /// Mods have been built LZMA: one compressed stream Unity must decompress whole before it can read any
        /// asset. Measured on a 98 MB mod, that took 4 of the 7 s a load took; the LZ4 copy opens in under 0.1 s
        /// and loads in 3 s, at about twice the disk space. Making the copy costs about what one LZMA load does,
        /// so the first load is no slower than before. <paramref name="onProgress"/> runs from 0 to 1.
        /// </summary>
        public static IEnumerator OpenAsync(string bundlePath, Action<float> onProgress, Action<AssetBundle> onOpened)
        {
            var path = bundlePath;
            var converting = 0f;
            if (IsLzma(bundlePath))
            {
                path = ModCache.ReadablePath(bundlePath);
                if (path == bundlePath && ModCache.CanMakeCopy())
                {
                    converting = 0.9f;
                    yield return ModCache.MakeCopy(bundlePath, progress => onProgress?.Invoke(progress * converting));
                    path = ModCache.ReadablePath(bundlePath);
                }
            }

            var request = AssetBundle.LoadFromFileAsync(path);
            while (!request.isDone)
            {
                onProgress?.Invoke(Mathf.Lerp(converting, 1f, request.progress));
                yield return null;
            }

            onOpened(request.assetBundle);
        }

        /// <summary>
        /// Whether any of a bundle's data is LZMA. Unity has no API for this, so it reads the header: the
        /// block table, LZ4 compressed after it, gives each data block's compression.
        /// </summary>
        private static bool IsLzma(string bundlePath)
        {
            try
            {
                using var reader = new BinaryReader(File.OpenRead(bundlePath));
                if (ReadString(reader) != "UnityFS") return false;

                var version = ReadUInt32(reader);
                ReadString(reader);
                ReadString(reader);
                reader.ReadBytes(8);
                var packedInfoSize = (int)ReadUInt32(reader);
                var infoSize = (int)ReadUInt32(reader);
                var flags = ReadUInt32(reader);
                if (version >= 7)
                {
                    reader.BaseStream.Position = (reader.BaseStream.Position + 15) / 16 * 16;
                }

                if ((flags & 0x80) != 0)
                {
                    reader.BaseStream.Seek(-packedInfoSize, SeekOrigin.End);
                }

                var info = reader.ReadBytes(packedInfoSize);
                switch (flags & 0x3F)
                {
                    case 0: break;
                    case 2:
                    case 3: info = DecodeLz4(info, infoSize); break;
                    default: return true;
                }

                var blockCount = (info[16] << 24) | (info[17] << 16) | (info[18] << 8) | info[19];
                for (var i = 0; i < blockCount; i++)
                {
                    if ((info[20 + i * 10 + 9] & 0x3F) == 1) return true;
                }

                return false;
            }
            catch (Exception exception) when (exception is IOException || exception is IndexOutOfRangeException ||
                                              exception is ArgumentException)
            {
                return false;
            }
        }

        private static string ReadString(BinaryReader reader)
        {
            var text = new System.Text.StringBuilder();
            for (var c = reader.ReadByte(); c != 0; c = reader.ReadByte()) text.Append((char)c);
            return text.ToString();
        }

        private static uint ReadUInt32(BinaryReader reader)
        {
            var bytes = reader.ReadBytes(4);
            return (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
        }

        private static byte[] DecodeLz4(byte[] source, int size)
        {
            var output = new byte[size];
            int read = 0, written = 0;
            while (read < source.Length && written < size)
            {
                var token = source[read++];
                var literals = token >> 4;
                if (literals == 15)
                {
                    byte extra;
                    do literals += extra = source[read++]; while (extra == 255);
                }

                Array.Copy(source, read, output, written, literals);
                read += literals;
                written += literals;
                if (read >= source.Length || written >= size) break;

                var offset = source[read++] | (source[read++] << 8);
                var length = token & 15;
                if (length == 15)
                {
                    byte extra;
                    do length += extra = source[read++]; while (extra == 255);
                }

                for (var i = 0; i < length + 4; i++, written++) output[written] = output[written - offset];
            }

            return output;
        }

        /// <summary>The already-loaded assembly a mod DLL would produce, or null. Mod DLLs are named for their assembly.</summary>
        public static Assembly FindLoadedAssembly(string dllFileName)
        {
            if (string.IsNullOrWhiteSpace(dllFileName))
            {
                return null;
            }

            var assemblyName = Path.GetFileNameWithoutExtension(dllFileName);
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly =>
                string.Equals(assembly.GetName().Name, assemblyName, StringComparison.Ordinal));
        }

        /// <summary>
        /// Loads every asset in a bundle as a request of its own, reporting how far it has got. Loading a
        /// modpack in one call does the same work but has nothing to report until it is finished. Whatever
        /// loads the modpack next finds it all in memory.
        /// </summary>
        public static IEnumerator PreloadAssets(AssetBundle bundle, Action<float> onProgress)
        {
            var pending = bundle.GetAllAssetNames().Select(assetName => bundle.LoadAssetAsync(assetName)).ToList();
            var total = pending.Count;

            while (pending.Count > 0)
            {
                pending.RemoveAll(request => request.isDone);
                onProgress?.Invoke(1f - pending.Count / (float)total);
                yield return null;
            }
        }

        /// <summary>
        /// How many robots, variants included, a modpack held the last time it loaded, or 0 if it never has.
        /// A bundle cannot say what it holds until it is loaded, so the loading screen counts against this.
        /// </summary>
        public static int RememberedRobotCount(string modpackGuid)
        {
            return string.IsNullOrWhiteSpace(modpackGuid) ? 0 : PlayerPrefs.GetInt(RobotCountKeyPrefix + modpackGuid, 0);
        }

        public static void RememberRobotCount(BaseModpackSO modpack)
        {
            var robotCount = modpack.Robots?
                .Where(robot => robot != null)
                .Sum(robot => 1 + (robot.AlternateRobots?.Count ?? 0)) ?? 0;
            PlayerPrefs.SetInt(RobotCountKeyPrefix + modpack.GetGuid(), robotCount);
        }

        /// <summary>What a robot's select button shows, kept so a mod's robots can be listed before it loads.</summary>
        [Serializable]
        public class RobotSummary
        {
            public string guid;
            public int teamNumber;
            public string name;
            public string teamName;
            public string[] variantNames;

            /// <summary>Where the robot is in its mod's bundle, so it can load without the rest of the mod.</summary>
            public string assetPath;

            public static RobotSummary Of(RobotMetadataSO robot)
            {
                return new RobotSummary
                {
                    guid = robot.GetGuid(),
                    teamNumber = robot.TeamNumber,
                    name = string.IsNullOrWhiteSpace(robot.RobotName) ? robot.TeamName : robot.RobotName,
                    teamName = robot.TeamName,
                    variantNames = robot.AlternateRobots?.Select(variant => variant?.DisplayName).ToArray() ??
                                   Array.Empty<string>()
                };
            }
        }

        [Serializable]
        private class RobotSummaryList
        {
            public RobotSummary[] robots;
        }

        /// <summary>
        /// A mod's robots without loading it: the list its manifest carries, or for a mod built before manifests
        /// had one, what it held the last time it loaded.
        /// </summary>
        public static RobotSummary[] KnownRobots(ModpackManifest manifest)
        {
            return manifest?.robots is { Length: > 0 } listed ? listed : RememberedRobots(manifest?.modpack?.metadataGuid);
        }

        /// <summary>The robots a modpack held the last time it loaded, or none if it never has.</summary>
        public static RobotSummary[] RememberedRobots(string modpackGuid)
        {
            var json = string.IsNullOrWhiteSpace(modpackGuid) ? null : PlayerPrefs.GetString(RobotsKeyPrefix + modpackGuid, null);
            return string.IsNullOrEmpty(json)
                ? Array.Empty<RobotSummary>()
                : JsonUtility.FromJson<RobotSummaryList>(json)?.robots ?? Array.Empty<RobotSummary>();
        }

        /// <summary>
        /// Notes a loaded modpack's robots. With its bundle, it also notes where each robot is, found by its
        /// name: a bundle lists its assets by path but cannot say which object came from which.
        /// </summary>
        public static void RememberRobots(BaseModpackSO modpack, AssetBundle bundle)
        {
            var assetNames = bundle != null ? bundle.GetAllAssetNames() : Array.Empty<string>();
            var earlier = RememberedRobots(modpack.GetGuid());
            string AssetPathOf(RobotMetadataSO robot)
            {
                var matches = assetNames.Where(asset => asset.EndsWith(".asset") &&
                                                        Path.GetFileNameWithoutExtension(asset) ==
                                                        robot.name.ToLowerInvariant()).ToList();
                return matches.Count == 1
                    ? matches[0]
                    : earlier.FirstOrDefault(summary => summary.guid == robot.GetGuid())?.assetPath;
            }

            var robots = modpack.Robots?.Where(robot => robot != null).Select(robot =>
            {
                var summary = RobotSummary.Of(robot);
                summary.assetPath = AssetPathOf(robot);
                return summary;
            }).ToArray();
            PlayerPrefs.SetString(RobotsKeyPrefix + modpack.GetGuid(),
                JsonUtility.ToJson(new RobotSummaryList { robots = robots ?? Array.Empty<RobotSummary>() }));
        }

        /// <summary>
        /// Points a freshly opened bundle's materials at the game's own copies of their shaders, where this
        /// platform needs it. A bundle packs its own copy of shaders such as URP Lit, compiled for its target;
        /// macOS and Linux bundles can contain copies that render pink regardless of which editor platform built them.
        /// Apply the repair on macOS and Linux for every build host. Materials with no matching shader in the game
        /// keep the bundled one.
        /// </summary>
        public static void UseGameShadersIfNeeded(AssetBundle bundle, ModpackManifest manifest, string modName)
        {
            var platform = Application.platform;
            var needsShaderRepair = platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.OSXEditor ||
                                    platform == RuntimePlatform.LinuxPlayer || platform == RuntimePlatform.LinuxEditor;
            if (!needsShaderRepair || bundle == null)
            {
                return;
            }

            var host = string.IsNullOrEmpty(manifest?.buildHost) ? "an unknown platform" : manifest.buildHost;
            var rebound = BindToGameShaders(bundle, modName);
            Debug.Log($"Mod '{modName}' was built on {host}; bound {rebound} materials to the game's own shaders.");
        }

        /// <summary>Rebinds every material in the bundle to the game's shader of the same name. Returns how many changed.</summary>
        public static int BindToGameShaders(AssetBundle bundle, string modName)
        {
            var rebound = 0;
            var kept = new HashSet<string>();
            var materials = new HashSet<Material>(bundle.LoadAllAssets<Material>());
            // Older bundles include preloads only as metadata dependencies, so LoadAllAssets<Material>
            // does not expose their materials. Follow those references before repairing the shaders.
            foreach (var robot in bundle.LoadAllAssets<RobotMetadataSO>())
            {
                if (robot == null) continue;
                CollectMaterials(robot.RobotPreloadGamePiece, materials);
                if (robot.AlternateRobots == null) continue;
                foreach (var variant in robot.AlternateRobots)
                {
                    CollectMaterials(variant?.PreloadGamePiece, materials);
                }
            }

            foreach (var material in materials)
            {
                if (material == null || material.shader == null)
                {
                    continue;
                }

                var own = Shader.Find(material.shader.name);
                if (own == null)
                {
                    kept.Add(material.shader.name);
                }
                else if (own != material.shader)
                {
                    // Changing shaders resets the render queue to the shader default (opaque for URP Lit).
                    // Keep the mod's queue, including transparency, alpha testing and sorting offsets.
                    var renderQueue = material.renderQueue;
                    material.shader = own;
                    material.renderQueue = renderQueue;
                    rebound++;
                }
            }

            if (kept.Count > 0)
            {
                Debug.LogWarning($"Mod '{modName}' uses shaders the game does not have ({string.Join(", ", kept)}); " +
                                 "those keep the copies packed in the bundle and may render pink on this platform.");
            }

            return rebound;
        }

        private static void CollectMaterials(GameObject prefab, HashSet<Material> materials)
        {
            if (prefab == null) return;
            foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
            {
                materials.UnionWith(renderer.sharedMaterials);
            }
        }
    }
}
