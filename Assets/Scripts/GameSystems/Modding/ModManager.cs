using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameSystems.Management;
using GameSystems.Settings;
using MoSimCore.GameSelection;
using UnityEngine;
using Microsoft.Win32;
using Steamworks;

namespace GameSystems.Modding
{
    public class ModManager : MonoBehaviour
    {
        /// <summary>At most this many mods stay loaded at once; base game packs are not counted.</summary>
        public const int MaxLoadedMods = 10;

        /// <summary>And at most this many robots across them.</summary>
        public const int MaxLoadedRobots = 100;

        /// <summary>With less memory than this free, loading a mod first unloads others that can go.</summary>
        private const long MinFreeMemoryBytes = 1L << 30;

        private readonly HashSet<string> _keptModpacks = new(StringComparer.OrdinalIgnoreCase);

        public static string ModsPath => Path.Combine(Application.persistentDataPath, "Mods");
        
        /// <summary>
        /// Gets the Steam Workshop mods path based on the current platform.
        /// Typically: {SteamAppsPath}/workshop/content/{AppID}/
        /// </summary>
        public static string SteamWorkshopModsPath
        {
            get
            {
                var steamAppsPath = GetSteamAppsPath();
                if (string.IsNullOrEmpty(steamAppsPath))
                    return null;
                var dir = new DirectoryInfo(steamAppsPath);
                var steamApps = dir.Parent?.Parent;
                if (steamApps == null || steamApps.Name != "steamapps")
                    return null;
                return Path.Combine(steamApps.FullName, "workshop", "content", SteamClient.AppId.Value.ToString());
            }
        }

        /// <summary>
        /// Gets the platform-specific folder name for asset bundles (e.g., "standalonewindows64")
        /// </summary>
        private static string PlatformBundleFolder
        {
            get
            {
#if UNITY_STANDALONE_WIN
                return "standalonewindows64";
#elif UNITY_STANDALONE_OSX
                return "standaloneosx";
#elif UNITY_STANDALONE_LINUX
                return "standalonelinux64";
#else
                return null;
#endif
            }
        }
        
        private RobotLoader _robotLoader;

        public List<LoadedMod> LoadedMods { get; } = new();

        /// <summary>Raised after a mod is removed from the loaded-mod registry.</summary>
        public event Action<LoadedMod> ModUnloading;

        /// <summary>Folders with no manifest, reported together rather than one warning each.</summary>
        private readonly List<string> _skippedMods = new();
        private int _unselectedMods;

        public bool ModsLoaded { get; private set; }

        private void Start()
        {
            _robotLoader = FindFirstObjectByType<RobotLoader>();
        }

        private void ReportProgress(float progress, string message)
        {
            if (!_robotLoader)
            {
                _robotLoader = FindFirstObjectByType<RobotLoader>();
            }

            _robotLoader?.ReportProgress(progress, message);
        }

        public IEnumerator LoadMods(IReadOnlyCollection<string> selectedModpackGuids)
        {
            LoadedMods.Clear();
            _skippedMods.Clear();
            _unselectedMods = 0;
            ModsLoaded = false;
            ModCache.Tidy();

            var selectedGuids = new HashSet<string>(selectedModpackGuids ?? Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            _robotLoader ??= FindFirstObjectByType<RobotLoader>();

            ReportProgress(RobotLoader.ModProgressStart, "Loading modpacks...");

            var modDirectories = new List<string>();
            var steamWorkshopModDirectories = new List<string>();

            // Collect local mods
            if (Directory.Exists(ModsPath))
            {
                modDirectories.AddRange(Directory.GetDirectories(ModsPath));
            }
            // else TODO: Delete as deprecated once no longer needed
            // {
            //     Directory.CreateDirectory(ModsPath);
            //     Debug.Log("Created Mods directory at: " + ModsPath);
            // }

            // Collect Steam Workshop mods if available
            if (Directory.Exists(SteamWorkshopModsPath))
            {
                Debug.Log($"Found Steam Workshop mods directory: {SteamWorkshopModsPath}");
                var workshopContentPath = SteamWorkshopModsPath;
                var appIdDirectories = Directory.GetDirectories(workshopContentPath);
                steamWorkshopModDirectories.AddRange(OrderNewestFirst(appIdDirectories));
                // foreach (var appIdDir in appIdDirectories)
                // {
                //     var modFolders = Directory.GetDirectories(appIdDir);
                //     steamWorkshopModDirectories.AddRange(modFolders);
                // }
            }
            else
            {
                Debug.LogWarning($"Steam Workshop mods directory not found at {SteamWorkshopModsPath}. Mods will not be loaded from Steam Workshop.");
            }

            var totalModDirectories = modDirectories.Count + steamWorkshopModDirectories.Count;
            
            if (totalModDirectories == 0)
            {
                ModsLoaded = true;
                ReportProgress(1f, "No mods found.");
                yield break;
            }

            var modsToLoad = new List<(string BundleSearchPath, ModpackManifest Manifest)>();

            // Local mods
            foreach (var modDir in modDirectories)
            {
                if (TryResolveMod(modDir, selectedGuids, false, out var bundleSearchPath, out var modManifest))
                {
                    modsToLoad.Add((bundleSearchPath, modManifest));
                }
            }

            // Steam Workshop mods
            foreach (var workshopModDir in steamWorkshopModDirectories)
            {
                if (TryResolveMod(workshopModDir, selectedGuids, true, out var bundleSearchPath, out var modManifest))
                {
                    modsToLoad.Add((bundleSearchPath, modManifest));
                }
            }

            Debug.Log($"[Mods] {modDirectories.Count} local and {steamWorkshopModDirectories.Count} Workshop mod folders; " +
                      $"loading the {modsToLoad.Count} selected" +
                      (modsToLoad.Count > 0 ? ": " + string.Join(", ", modsToLoad.Select(mod => mod.Manifest?.name)) : "") +
                      $" ({_unselectedMods} not selected).");

            // Only the selected packs take any time, so they share the mods' stretch of the bar between them.
            for (var i = 0; i < modsToLoad.Count; i++)
            {
                var progressStart = Mathf.Lerp(RobotLoader.ModProgressStart, 1f, i / (float)modsToLoad.Count);
                var progressEnd = Mathf.Lerp(RobotLoader.ModProgressStart, 1f, (i + 1f) / modsToLoad.Count);
                yield return LoadModBundle(modsToLoad[i].BundleSearchPath, modsToLoad[i].Manifest, progressStart,
                    progressEnd);
            }

            if (!_robotLoader)
            {
                _robotLoader = FindFirstObjectByType<RobotLoader>();
                if (_robotLoader == null)
                {
                    Debug.LogError("ModManager could not find RobotLoader component.");
                }
            }

            if (_robotLoader)
            {
                foreach (var loadedMod in LoadedMods)
                {
                    if (loadedMod.ModpackSO)
                    {
                        _robotLoader.RegisterModpack(loadedMod.ModpackSO);
                    }
                }
            }
            else
            {
                Debug.LogWarning("ModManager could not register loaded modpacks because RobotLoader component was not found.");
            }
            
            if (_skippedMods.Count > 0)
            {
                Debug.LogWarning($"Skipped {_skippedMods.Count} mod folder(s) with no modpack.json: " +
                                 string.Join(", ", _skippedMods));
            }

            ModsLoaded = true;
            ReportProgress(1f, "Finished loading mods.");
        }

        private bool TryResolveMod(string modDirectory, ISet<string> selectedModpackGuids, bool isWorkshopMod,
            out string bundleSearchPath, out ModpackManifest modManifest)
        {
            if (!TryReadManifest(modDirectory, isWorkshopMod, out bundleSearchPath, out modManifest))
            {
                // No manifest at all, rather than one that could not be read.
                if (bundleSearchPath == null)
                {
                    _skippedMods.Add(Path.GetFileName(modDirectory));
                }

                return false;
            }

            var modpackGuid = modManifest?.modpack?.metadataGuid;
            if (string.IsNullOrWhiteSpace(modpackGuid) || !selectedModpackGuids.Contains(modpackGuid))
            {
                _unselectedMods++;
                return false;
            }

            var gameId = modManifest.gameId;
            if (!string.IsNullOrWhiteSpace(gameId) && SelectedGameManager.Instance?.GameOptions != null &&
                !SelectedGameManager.Instance.GameOptions.Any(option => option != null && option.name == gameId))
            {
                Debug.LogWarning($"Mod '{modManifest.name}' targets game '{gameId}', which is not loaded.");
            }

            return true;
        }

        /// <summary>
        /// Reads a mod folder's manifest. False with a null folder when the folder has no manifest, and with
        /// the folder set when the manifest could not be read.
        /// </summary>
        private static bool TryReadManifest(string modDirectory, bool isWorkshopMod, out string bundleSearchPath,
            out ModpackManifest modManifest)
        {
            modManifest = null;
            string manifestPath;

            if (isWorkshopMod)
            {
                // For Steam Workshop mods: look for manifest in platform-specific directory
                bundleSearchPath = Path.Combine(modDirectory, PlatformBundleFolder);
                manifestPath = Path.Combine(bundleSearchPath, "modpack.json");
            }
            else
            {
                // For local mods: prefer a root manifest, then fall back to the platform folder.
                manifestPath = Path.Combine(modDirectory, "modpack.json");
                bundleSearchPath = modDirectory;

                if (!File.Exists(manifestPath))
                {
                    bundleSearchPath = Path.Combine(modDirectory, PlatformBundleFolder);
                    manifestPath = Path.Combine(bundleSearchPath, "modpack.json");
                }
            }

            if (!File.Exists(manifestPath))
            {
                bundleSearchPath = null;
                return false;
            }

            try
            {
                var manifestJson = File.ReadAllText(manifestPath);
                modManifest = JsonUtility.FromJson<ModpackManifest>(manifestJson);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"Failed to read mod manifest at '{manifestPath}': {exception.Message}");
                return false;
            }

            return modManifest != null;
        }

        private IEnumerator LoadModBundle(string modDirectory, ModpackManifest modManifest, float progressStart,
            float progressEnd)
        {
            var bundlePath = Path.Combine(modDirectory, modManifest.id);
            var assetsStart = Mathf.Lerp(progressStart, progressEnd, 0.2f);

            // Which robot is loading cannot be told from the assets finishing, so the count follows the bar.
            var robotCount = modManifest.robots is { Length: > 0 } listed
                ? listed.Sum(robot => 1 + (robot.variantNames?.Length ?? 0))
                : ModBundles.RememberedRobotCount(modManifest.modpack?.metadataGuid);
            string ProgressMessage(float assetProgress)
            {
                if (robotCount == 0)
                {
                    return $"Loading {modManifest.name}...";
                }

                var robot = Mathf.Min(robotCount, Mathf.FloorToInt(assetProgress * robotCount) + 1);
                return $"Loading {modManifest.name} robot {robot}/{robotCount}...";
            }

            ReportProgress(progressStart, ProgressMessage(0f));

            // The assembly has to be in place before the bundle is read. Deserialising the bundle first
            // means any prefab backed by a mod script cannot resolve it, which leaves the robot without
            // its materials and renders it pink. The runtime path in ModBrowser already loads in this
            // order, which is why selecting a mod from the browser produced a correct model.
            var modAssembly = TryLoadAssembly(modDirectory, modManifest);

            // Already open from an earlier visit to this menu, or by the Workshop browser: Unity would refuse
            // a second load and hand back nothing.
            var openBundle = ModBundles.FindLoaded(modManifest.id);
            var ownsBundle = openBundle == null;
            if (ownsBundle)
            {
                MakeRoom(incomingMods: 1);
                yield return ModBundles.OpenAsync(bundlePath,
                    progress => ReportProgress(Mathf.Lerp(progressStart, assetsStart, progress), ProgressMessage(0f)),
                    bundle => openBundle = bundle);
            }

            if (openBundle == null)
            {
                Debug.LogError($"Failed to load AssetBundle at path: {bundlePath}");
                ReportProgress(progressEnd, $"Failed to load mod '{modManifest.name}'.");
                yield break;
            }

            var loadedMod = new LoadedMod
            {
                Directory = modDirectory,
                ModManifest = modManifest,
                LoadedBundle = openBundle,
                ModAssembly = modAssembly
            };
            
            // Also for a bundle someone else opened: in the editor, one left from an earlier play session is
            // open with its assets unloaded.
            yield return ModBundles.PreloadAssets(openBundle, progress =>
                ReportProgress(Mathf.Lerp(assetsStart, progressEnd, progress), ProgressMessage(progress)));

            var modpacks = openBundle.LoadAllAssets<BaseModpackSO>();
            if (modpacks.Length == 0)
            {
                Debug.LogWarning($"No modpack metadata found in mod '{modManifest.name}'");
                ReportProgress(progressEnd, $"No modpack metadata found for '{modManifest.name}'.");
                yield break;
            }
            
            var modpackMetadata = ModpackResolver.Resolve(modManifest, modpacks);

            // A second Workshop item holding the same mod (a test upload beside the real one) shares its bundle
            // name, so it resolves to the copy already open. That one is already in the list.
            if (modpackMetadata && !ownsBundle && LoadedMods.Any(mod => mod.ModpackSO == modpackMetadata))
            {
                ReportProgress(progressEnd, $"Skipped duplicate of '{modManifest.name}'.");
                yield break;
            }

            if (modpackMetadata)
            {
                if (ownsBundle)
                {
                    ModBundles.UseGameShadersIfNeeded(openBundle, modManifest, modManifest.name);
                }

                loadedMod.ModpackSO = modpackMetadata;
                TrackLoadedMod(loadedMod);
                ModBundles.RememberRobotCount(modpackMetadata);
                Debug.Log($"Successfully loaded mod '{modManifest.name}' with modpack '{modpackMetadata.ModpackName}'.");
                ReportProgress(progressEnd, $"Loaded mod '{modManifest.name}'.");
            }
            else
            {
                Debug.LogWarning($"Modpack metadata '{modManifest.name}' not found in mod '{modManifest.name}'");
                ReportProgress(progressEnd, $"Skipped mod '{modManifest.name}': metadata not found.");
            }
        }

        /// <summary>
        /// Adds a successfully loaded mod to those resident, then makes room (see <see cref="MakeRoom"/>).
        /// Base-game packs are not added here and therefore do not consume a slot.
        /// </summary>
        public LoadedMod TrackLoadedMod(string directory, ModpackManifest manifest, BaseModpackSO modpack,
            AssetBundle bundle, Assembly assembly = null)
        {
            if (modpack == null)
            {
                return null;
            }

            var existing = LoadedMods.FirstOrDefault(mod =>
                mod != null && mod.ModpackSO == modpack);
            if (existing != null)
            {
                existing.Directory = directory;
                existing.ModManifest = manifest;
                existing.LoadedBundle = existing.LoadedBundle ?? bundle;
                existing.ModAssembly = existing.ModAssembly ?? assembly;
                return existing;
            }

            var loadedMod = new LoadedMod
            {
                Directory = directory,
                ModManifest = manifest,
                ModpackSO = modpack,
                LoadedBundle = bundle,
                ModAssembly = assembly
            };
            TrackLoadedMod(loadedMod);
            return loadedMod;
        }

        private void TrackLoadedMod(LoadedMod loadedMod)
        {
            if (loadedMod == null || loadedMod.ModpackSO == null)
            {
                return;
            }

            if (!LoadedMods.Contains(loadedMod))
            {
                var existing = LoadedMods.FirstOrDefault(mod =>
                    mod != null && mod.ModpackSO == loadedMod.ModpackSO);
                if (existing != null)
                {
                    return;
                }

                LoadedMods.Add(loadedMod);
                ModBundles.RememberRobots(loadedMod.ModpackSO, loadedMod.LoadedBundle);
            }

            MakeRoom(loadedMod);
        }

        /// <summary>
        /// Keeps a modpack loaded whatever else is, for one needed beyond the local players' choices - another
        /// player's, in an online match. Undo with <see cref="AllowUnload"/>.
        /// </summary>
        public void KeepLoaded(string modpackGuid)
        {
            if (!string.IsNullOrWhiteSpace(modpackGuid))
            {
                _keptModpacks.Add(modpackGuid);
            }
        }

        public void AllowUnload(string modpackGuid) => _keptModpacks.Remove(modpackGuid ?? "");

        /// <summary>
        /// Unloads mods until no more than <see cref="MaxLoadedMods"/> (counting <paramref name="incomingMods"/>
        /// about to load) and <see cref="MaxLoadedRobots"/> are loaded and, when free memory is under
        /// <see cref="MinFreeMemoryBytes"/>, until about that much has been given back - or until nothing else
        /// can go. Never a base game pack (they are not in <see cref="LoadedMods"/>), one a player has chosen
        /// or <see cref="KeepLoaded"/> holds, one a loaded favourites pack takes robots from, or
        /// <paramref name="keep"/>. Mods for other games go first, then the smallest, as those reload fastest.
        /// </summary>
        public void MakeRoom(LoadedMod keep = null, int incomingMods = 0)
        {
            var memoryShort = SystemResources.TryGetAvailableMemoryBytes(out var free) ? MinFreeMemoryBytes - free : 0;
            foreach (var mod in UnloadCandidates(keep).ToList())
            {
                var overCaps = LoadedMods.Count + incomingMods > MaxLoadedMods ||
                               LoadedMods.Sum(loaded => loaded.ModpackSO?.Robots?.Count ?? 0) > MaxLoadedRobots;
                if (!overCaps && memoryShort <= 0)
                {
                    return;
                }

                // Its file size understates what it holds in memory, so this errs towards unloading another.
                memoryShort -= BundleSize(mod);
                UnloadMod(mod, RobotLoader.Instance);
            }
        }

        private IEnumerable<LoadedMod> UnloadCandidates(LoadedMod keep)
        {
            var inUse = new HashSet<string>(_keptModpacks, StringComparer.OrdinalIgnoreCase);
            var players = MatchManager.Instance?.MatchSettings?.playerSettings;
            if (players != null)
            {
                foreach (var player in players)
                {
                    if (!string.IsNullOrWhiteSpace(player?.modpackGuid))
                    {
                        inUse.Add(player.modpackGuid);
                    }
                }
            }

            var activeGame = SelectedGameManager.Instance != null ? SelectedGameManager.Instance.SelectedGame : null;
            return LoadedMods
                .Where(mod => mod != null && mod != keep && mod.ModpackSO != null &&
                              !inUse.Contains(mod.ModpackSO.GetGuid()) && !FeedsFavorites(mod))
                .OrderBy(mod => mod.ModpackSO.GameOption == activeGame ? 1 : 0)
                .ThenBy(mod => BundleSize(mod) is > 0 and var size ? size : long.MaxValue);
        }

        /// <summary>Whether a loaded favourites pack holds robots from this mod's bundle, which unloading would destroy.</summary>
        private static bool FeedsFavorites(LoadedMod mod)
        {
            var robots = mod.ModpackSO.Robots;
            var loader = RobotLoader.Instance;
            return robots != null && loader != null && loader.LoadedModpacks.OfType<FavoritesModpackSO>()
                .Any(pack => pack != null && pack.Robots != null && pack.Robots.Any(robots.Contains));
        }

        private static long BundleSize(LoadedMod mod)
        {
            try
            {
                var bundle = new FileInfo(Path.Combine(mod.Directory ?? "", mod.ModManifest?.id ?? ""));
                return bundle.Exists ? bundle.Length : 0;
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
            {
                return 0;
            }
        }

        /// <summary>
        /// Fully releases one loaded mod: unregisters it, releases retained bundles, and unloads all
        /// loaded bundle assets. Assembly unloading is intentionally not performed here.
        /// </summary>
        public void UnloadMod(LoadedMod loadedMod, RobotLoader robotLoader)
        {
            if (loadedMod == null || !LoadedMods.Remove(loadedMod))
            {
                return;
            }

            if (loadedMod.ModpackSO != null)
            {
                (robotLoader ?? RobotLoader.Instance)?.UnregisterModpack(loadedMod.ModpackSO);
            }

            var bundle = loadedMod.LoadedBundle;
            if (bundle != null)
            {
                if (robotLoader != null)
                {
                    robotLoader.ReleaseModBundle(bundle);
                }
                else
                {
                    bundle.Unload(true);
                }
            }

            loadedMod.LoadedBundle = null;
            loadedMod.ModAssembly = null;
            ModUnloading?.Invoke(loadedMod);
            Debug.Log($"Unloaded mod '{loadedMod.ModManifest?.name ?? loadedMod.ModpackSO?.ModpackName}' to make room.");
        }

        /// <summary>
        /// Two Workshop items can hold the same mod - a test upload beside the real one - and they share a
        /// bundle name, so only the first one opened can be used. Opening the highest version first, then
        /// the most recently downloaded, makes that the same one every time rather than whichever the
        /// folder listing happens to start with.
        /// </summary>
        private static List<string> OrderNewestFirst(IEnumerable<string> directories)
        {
            (Version version, DateTime written) NewestKey(string directory)
            {
                var manifestPath = Path.Combine(directory, PlatformBundleFolder ?? string.Empty, "modpack.json");
                var version = new Version(0, 0, 0);
                var written = DateTime.MinValue;
                try
                {
                    if (File.Exists(manifestPath))
                    {
                        written = File.GetLastWriteTimeUtc(manifestPath);
                        var text = JsonUtility.FromJson<ModpackManifest>(File.ReadAllText(manifestPath))?.version;
                        var core = (text ?? string.Empty).Split('-', '+')[0].Trim().TrimStart('v', 'V');
                        if (Version.TryParse(core, out var parsed))
                        {
                            version = parsed;
                        }
                    }
                }
                catch (Exception)
                {
                    // An unreadable manifest is reported when its mod is loaded.
                }

                return (version, written);
            }

            return directories
                .Select(directory => (directory, key: NewestKey(directory)))
                .OrderByDescending(entry => entry.key.version)
                .ThenByDescending(entry => entry.key.written)
                .Select(entry => entry.directory)
                .ToList();
        }

        /// <summary>
        /// Closes every loaded mod whose files live under <paramref name="installFolder"/> so Steam can delete them.
        /// </summary>
        public void ReleaseModsInFolder(string installFolder, RobotLoader robotLoader)
        {
            if (string.IsNullOrWhiteSpace(installFolder))
            {
                return;
            }

            var folder = Path.GetFullPath(installFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;

            for (var i = LoadedMods.Count - 1; i >= 0; i--)
            {
                var loadedMod = LoadedMods[i];
                if (loadedMod == null || string.IsNullOrEmpty(loadedMod.Directory) ||
                    !Path.GetFullPath(loadedMod.Directory).StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (loadedMod.ModpackSO != null)
                {
                    robotLoader?.UnregisterModpack(loadedMod.ModpackSO);
                }

                if (loadedMod.LoadedBundle != null)
                {
                    if (robotLoader != null)
                    {
                        robotLoader.ReleaseModBundle(loadedMod.LoadedBundle);
                    }
                    else
                    {
                        loadedMod.LoadedBundle.Unload(true);
                    }
                    loadedMod.LoadedBundle = null;
                }

                LoadedMods.RemoveAt(i);
            }

            ModCache.ForgetCopiesUnder(installFolder);
        }

        /// <summary>
        /// The folder holding the bundle of the installed mod with this modpack guid, and its manifest. Reads the
        /// manifests of every installed mod, which is quick next to loading any of them.
        /// </summary>
        public bool TryFindInstalledMod(string modpackGuid, out string bundleFolder, out ModpackManifest manifest)
        {
            bundleFolder = null;
            manifest = null;
            if (string.IsNullOrWhiteSpace(modpackGuid))
            {
                return false;
            }

            var localMods = Directory.Exists(ModsPath) ? Directory.GetDirectories(ModsPath) : Array.Empty<string>();
            var workshopMods = Directory.Exists(SteamWorkshopModsPath)
                ? OrderNewestFirst(Directory.GetDirectories(SteamWorkshopModsPath))
                : new List<string>();
            foreach (var (folder, isWorkshopMod) in localMods.Select(folder => (folder, false))
                         .Concat(workshopMods.Select(folder => (folder, true))))
            {
                if (TryReadManifest(folder, isWorkshopMod, out bundleFolder, out manifest) &&
                    string.Equals(manifest?.modpack?.metadataGuid, modpackGuid, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Loads a mod's assembly, if it has one, before anything is read from its bundle.</summary>
        public Assembly LoadModAssembly(string modDirectory, ModpackManifest modManifest)
        {
            return string.IsNullOrEmpty(modManifest?.modDll) ? null : TryLoadAssembly(modDirectory, modManifest);
        }

        private Assembly TryLoadAssembly(string modDirectory, ModpackManifest modManifest)
        {
            Debug.Log($"Mod directory: {modDirectory}");
            if (string.IsNullOrEmpty(modManifest.modDll))
            {
                Debug.LogError($"Mod manifest for '{modManifest.name}' does not specify a mod DLL.");
                return null;
            }

            var dllPath = Path.Combine(modDirectory, modManifest.modDll);

            var alreadyLoaded = ModBundles.FindLoadedAssembly(modManifest.modDll);
            if (alreadyLoaded != null)
            {
                return alreadyLoaded;
            }

            if (!File.Exists(dllPath))
            {
                Debug.LogError($"Mod DLL not found at path: {dllPath}");
                return null;
            }

            try
            {
                var assemblyBytes = File.ReadAllBytes(dllPath);
                var assembly = Assembly.Load(assemblyBytes);
                Debug.Log($"Successfully loaded mod assembly from DLL at path: {dllPath}");
                return assembly;
            }
            catch (Exception e)
            {
                Debug.LogError($"Failed to load mod assembly from DLL at path: {dllPath}\n{e}");
                return null;
            }
        }

        /// <summary>
        /// Attempts to locate the Steam installation directory based on the current platform.
        /// </summary>
        /// <returns>Path to the Steam directory, or null if not found.</returns>
        private static string GetSteamAppsPath()
        {
            if (!SteamClient.IsValid)
            {
                return null;
            }
            
            return SteamApps.AppInstallDir(SteamClient.AppId);
        }
    }

    public class LoadedMod
    {
        public string Directory;
        public ModpackManifest ModManifest;
        public BaseModpackSO ModpackSO;
        public Assembly ModAssembly;

        public AssetBundle LoadedBundle;
    }
}