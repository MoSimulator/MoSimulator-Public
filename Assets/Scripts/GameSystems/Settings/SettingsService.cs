using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameSystems.Modding;
using MoSimCore.GameSelection;
using MoSimCore.Settings;
using UnityEngine;
using UnityEngine.Audio;

namespace GameSystems.Settings
{
    public class SettingsService : MonoBehaviour, BindingProfiles.IStore
    {
        private const int CurrentSettingsVersion = 4;
        private const string AppSettingsFileName = "AppSettings.json";
        private const string LegacySettingsFileName = "GameSettings.json";
        private const float MinVolume = 0.0001f;

        private static readonly int[] FpsTargets = { 30, 60, 90, 144, 200, -1 };

        public static SettingsService Instance { get; private set; }

        public AppSettings AppSettings { get; private set; }

        private AudioMixer _audioMixer;
        private bool _deleteMigratedPlayerPrefsAfterSave;

        private static string AppSettingsPath => Path.Combine(Application.persistentDataPath, AppSettingsFileName);
        private static string LegacySettingsPath => Path.Combine(Application.persistentDataPath, LegacySettingsFileName);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnsureInstanceExists()
        {
            if (Instance != null || FindFirstObjectByType<SettingsService>() != null)
            {
                return;
            }
            
            new GameObject("SettingsService").AddComponent<SettingsService>();
        }

        private void Awake()
        {
            if (Instance != null)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);
            RegisterSettingsAccess();
            Load();
        }

        private void OnApplicationQuit()
        {
            Save();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) Save();
        }

        /// <summary>
        /// Saves when the window loses focus. Run In Background is enabled, so OnApplicationPause no
        /// longer fires on desktop when the player alt-tabs away; this keeps that safety save.
        /// </summary>
        private void OnApplicationFocus(bool hasFocus)
        {
            if (!hasFocus) Save();
        }

        /// <summary>
        /// Writes the settings via a temporary file, so the real one is only replaced once a complete copy exists.
        /// Steam Cloud syncs this file, so a truncated one left by a crash would reset the settings on every machine
        /// the player uses, not just this one.
        /// </summary>
        public void Save() => TrySave();

        private bool TrySave()
        {
            // Focus can go before the settings have loaded, and there is nothing to save yet.
            if (AppSettings == null)
            {
                return false;
            }

            Validate(AppSettings);

            var tempPath = AppSettingsPath + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonUtility.ToJson(AppSettings, true));
                if (File.Exists(AppSettingsPath))
                {
                    File.Replace(tempPath, AppSettingsPath, null);
                }
                else
                {
                    File.Move(tempPath, AppSettingsPath);
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[SettingsService]: Failed to save settings: {e.Message}");
                return false;
            }

            if (_deleteMigratedPlayerPrefsAfterSave)
            {
                DeleteMigratedPlayerPrefs();
                _deleteMigratedPlayerPrefsAfterSave = false;
            }

            return true;
        }

        public void SaveSettings() => Save();

        public void ApplyAndSave()
        {
            Validate(AppSettings);
            Apply(AppSettings);
            Save();
        }

        public bool TrySetQualityLevel(string qualityLevelName)
        {
            var qualityLevel = Array.FindIndex(QualitySettings.names,
                name => string.Equals(name, qualityLevelName, StringComparison.OrdinalIgnoreCase));
            if (qualityLevel < 0)
            {
                Debug.LogWarning($"Quality level '{qualityLevelName}' is not configured.");
                return false;
            }

            if (AppSettings.QualityLevel != qualityLevel)
            {
                AppSettings.QualityLevel = qualityLevel;
                ApplyAndSave();
            }

            return true;
        }

        public void ResetAll()
        {
            AppSettings = new AppSettings();
            ApplySelectedGameDefault(AppSettings);
            Apply(AppSettings);
            Save();
        }

        public void ClearBindingOverrides(string gameGuid)
        {
            var entry = AppSettings.GetOrCreateGameRebinds(gameGuid);
            entry.Keyboard = "";
            entry.Controller = "";
            Save();
        }

        public string GetBindingOverrides(string gameGuid, bool isOtherControlsAsset)
        {
            var entry = AppSettings.GetOrCreateGameRebinds(gameGuid);
            return isOtherControlsAsset ? entry.Controller : entry.Keyboard;
        }

        public void SetBindingOverrides(string gameGuid, bool isOtherControlsAsset, string rebinds)
        {
            var entry = AppSettings.GetOrCreateGameRebinds(gameGuid);
            if (isOtherControlsAsset)
            {
                entry.Controller = rebinds ?? "";
            }
            else
            {
                entry.Keyboard = rebinds ?? "";
            }

            Save();
        }

        private void Load()
        {
            _audioMixer = Resources.Load<AudioMixer>("MainAudioMixer");
            AppSettings = LoadAppSettings();

            Migrate(AppSettings);
            Validate(AppSettings);
            Verify(AppSettings);
            Apply(AppSettings);
            ApplySelectedGameSelection(AppSettings);
            Save();
        }

        private void RegisterSettingsAccess()
        {
            SettingsAccess.GetBindingOverrides = GetBindingOverrides;
            SettingsAccess.SetBindingOverrides = SetBindingOverrides;
            SettingsAccess.ClearBindingOverrides = ClearBindingOverrides;
            SettingsAccess.GetSelectedControllerRebinding = () => AppSettings?.SelectedControllerRebinding ?? 0;
            BindingProfiles.Store = this;
        }

        IReadOnlyList<string> BindingProfiles.IStore.CustomProfiles => AppSettings.BindingProfiles;

        string BindingProfiles.IStore.EditingProfile
        {
            get => AppSettings.EditingBindingProfile;
            set
            {
                AppSettings.EditingBindingProfile = value ?? "";
                Save();
            }
        }

        /// <summary>
        /// The default profile's binds are the ones kept before profiles existed, in both of the fields used
        /// then, so an older build reading the same file still finds them.
        /// </summary>
        string BindingProfiles.IStore.ReadOverrides(string gameGuid, string profile)
        {
            var entry = AppSettings.GetOrCreateGameRebinds(gameGuid);
            if (string.IsNullOrEmpty(profile))
            {
                return string.IsNullOrEmpty(entry.Keyboard) ? entry.Controller : entry.Keyboard;
            }

            return entry.Profiles.Find(saved => saved.Name == profile)?.Overrides ?? "";
        }

        void BindingProfiles.IStore.WriteOverrides(string gameGuid, string profile, string json)
        {
            var entry = AppSettings.GetOrCreateGameRebinds(gameGuid);
            if (string.IsNullOrEmpty(profile))
            {
                entry.Keyboard = entry.Controller = json;
            }
            else
            {
                var saved = entry.Profiles.Find(candidate => candidate.Name == profile);
                if (saved == null)
                {
                    saved = new ProfileRebinds { Name = profile };
                    entry.Profiles.Add(saved);
                }

                saved.Overrides = json;
            }

            Save();
        }

        void BindingProfiles.IStore.Create(string profile)
        {
            AppSettings.BindingProfiles.Add(profile);
            if (TrySave()) return;

            AppSettings.BindingProfiles.Remove(profile);
            throw new IOException("Could not save the new binding profile.");
        }

        DriveTuning BindingProfiles.IStore.ReadTuning(string profile, bool controller)
        {
            var saved = AppSettings.GetOrCreateDriveTuning(profile);
            return controller ? saved.Controller : saved.Keyboard;
        }

        void BindingProfiles.IStore.WriteTuning(string profile, bool controller, DriveTuning tuning)
        {
            var saved = AppSettings.GetOrCreateDriveTuning(profile);
            if (controller) saved.Controller = tuning;
            else saved.Keyboard = tuning;
            Save();
        }

        void BindingProfiles.IStore.Delete(string profile)
        {
            var profiles = AppSettings.BindingProfiles;
            var tunings = AppSettings.DriveTunings;
            var editing = AppSettings.EditingBindingProfile;
            var overrides = AppSettings.GameRebinds
                .Where(game => game.Profiles.Exists(saved => saved.Name == profile))
                .Select(game => (Game: game, Profiles: game.Profiles))
                .ToList();

            AppSettings.BindingProfiles = profiles.FindAll(name => name != profile);
            AppSettings.DriveTunings = tunings.FindAll(saved => saved.Profile != profile);
            foreach (var (game, savedProfiles) in overrides)
            {
                game.Profiles = savedProfiles.FindAll(saved => saved.Name != profile);
            }

            if (editing == profile)
            {
                AppSettings.EditingBindingProfile = "";
            }

            if (TrySave()) return;

            AppSettings.BindingProfiles = profiles;
            AppSettings.DriveTunings = tunings;
            AppSettings.EditingBindingProfile = editing;
            foreach (var (game, savedProfiles) in overrides)
            {
                game.Profiles = savedProfiles;
            }
            throw new IOException("Could not save the binding profile deletion.");
        }

        private AppSettings LoadAppSettings()
        {
            if (File.Exists(AppSettingsPath))
            {
                try
                {
                    return JsonUtility.FromJson<AppSettings>(File.ReadAllText(AppSettingsPath)) ?? new AppSettings();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    return new AppSettings();
                }
            }

            var settings = LoadLegacySettings();
            _deleteMigratedPlayerPrefsAfterSave = true;
            return settings;
        }

        private static AppSettings LoadLegacySettings()
        {
            if (!File.Exists(LegacySettingsPath))
            {
                return new AppSettings();
            }

            try
            {
                var legacy = JsonUtility.FromJson<LegacyGameSettings>(File.ReadAllText(LegacySettingsPath));
                if (legacy == null)
                {
                    return new AppSettings();
                }

                return new AppSettings
                {
                    WindowMode = legacy.windowMode,
                    ResolutionWidth = legacy.resolutionWidth,
                    ResolutionHeight = legacy.resolutionHeight,
                    FpsLimitIndex = legacy.fpsLimitIndex,
                    QualityLevel = legacy.qualityLevel,
                    MasterVolume = legacy.masterVolume,
                    SwerveVolume = legacy.robotVolume,
                    ScoringVolume = legacy.fieldVolume,
                    RobotVolume = legacy.robotVolume,
                    FieldVolume = legacy.fieldVolume,
                    SelectedGameGuid = legacy.selectedGameGuid,
                };
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return new AppSettings();
            }
        }

        private static void DeleteMigratedPlayerPrefs()
        {
            PlayerPrefs.DeleteKey("SelectedControllerRebinding");
            PlayerPrefs.DeleteKey("rebinds");
            PlayerPrefs.DeleteKey("rebinds2");
            PlayerPrefs.DeleteKey("ModdingEULAAccepted");
            PlayerPrefs.DeleteKey("QualityIndex");
            PlayerPrefs.DeleteKey("FpsLimitIndex");
            PlayerPrefs.Save();
        }

        private void Apply(AppSettings appSettings)
        {
            ApplyGraphics(appSettings);
            ApplyAudio(appSettings);
            ModCache.SetEnabled(appSettings.QuickLoadMods);
        }

        private static void ApplyGraphics(AppSettings appSettings)
        {
            FullScreenMode targetMode = appSettings.WindowMode switch
            {
                0 => FullScreenMode.ExclusiveFullScreen,
                1 => FullScreenMode.FullScreenWindow,
                2 => FullScreenMode.Windowed,
                _ => Screen.fullScreenMode
            };

            var (width, height) = FitToDisplay(appSettings.ResolutionWidth, appSettings.ResolutionHeight);
            Screen.SetResolution(width, height, targetMode);
            ApplyFpsLimit(appSettings.FpsLimitIndex);
            QualitySettings.SetQualityLevel(appSettings.QualityLevel);
        }

        /// <summary>
        /// The resolution to use on this display: the saved one, or the display's largest when the saved one is bigger.
        /// Steam Cloud syncs the settings, so they can come from a machine with a bigger screen. The saved choice is
        /// left as it is, for when the player is back on that machine. The editor and batch mode don't report the
        /// real display, so there the saved one is used as is.
        /// </summary>
        private static (int Width, int Height) FitToDisplay(int width, int height)
        {
            var modes = Screen.resolutions;
            if (Application.isEditor || Application.isBatchMode || modes.Length == 0)
            {
                return (width, height);
            }

            var largest = modes[0];
            foreach (var mode in modes)
            {
                if (mode.width * mode.height > largest.width * largest.height) largest = mode;
            }

            return width > largest.width || height > largest.height ? (largest.width, largest.height) : (width, height);
        }

        private static void ApplyFpsLimit(int index)
        {
            var target = FpsTargets[index];
            if (target == -1)
            {
                QualitySettings.vSyncCount = Screen.mainWindowDisplayInfo.refreshRate.value > 200 ? 0 : 1;
                Application.targetFrameRate = Screen.mainWindowDisplayInfo.refreshRate.value > 200
                    ? 200
                    : (int)Screen.mainWindowDisplayInfo.refreshRate.value;
                return;
            }

            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = target;
        }

        private void ApplyAudio(AppSettings appSettings)
        {
            AudioListener.volume = appSettings.MasterVolume;

            if (_audioMixer == null)
            {
                Debug.LogWarning("Audio mixer was not found at Resources/MainAudioMixer.");
                return;
            }

            _audioMixer.SetFloat("SwerveVolume", ToDb(appSettings.SwerveVolume));
            _audioMixer.SetFloat("ScoringVolume", ToDb(appSettings.ScoringVolume));
            _audioMixer.SetFloat("RobotVolume", ToDb(appSettings.RobotVolume));
            _audioMixer.SetFloat("FieldVolume", ToDb(appSettings.FieldVolume));
        }

        private static float ToDb(float linear) => Mathf.Log10(Mathf.Clamp(linear, MinVolume, 1f)) * 20f;

        private void ApplySelectedGameSelection(AppSettings settings)
        {
            if (string.IsNullOrEmpty(settings.SelectedGameGuid))
            {
                if (SelectedGameManager.Instance != null && SelectedGameManager.Instance.GameOptions.Count > 0)
                {
                    settings.SelectedGameGuid = SelectedGameManager.Instance.GameOptions[0].GetGuid();
                    Debug.LogWarning(
                        $"No selected game guid found in settings. Defaulting to first available game: {SelectedGameManager.Instance.GameOptions[0].name}");
                }
            }

            if (SelectedGameManager.Instance != null)
            {
                SelectedGameManager.Instance.SetSelectedGameFromGuid(settings.SelectedGameGuid);
            }
            else
            {
                SelectedGameManager.PendingSelectedGameGuid = settings.SelectedGameGuid;
            }
        }

        private static void Verify(AppSettings settings)
        {
            if (string.IsNullOrEmpty(settings.SelectedGameGuid))
            {
                if (SelectedGameManager.Instance == null)
                {
                    Debug.LogWarning("SelectedGameManager not initialized.");
                }
                else
                {
                    settings.SelectedGameGuid = SelectedGameManager.Instance.SelectedGame != null
                        ? SelectedGameManager.Instance.SelectedGame.GetGuid()
                        : "";
                }
            }
        }

        private static void ApplySelectedGameDefault(AppSettings settings)
        {
            if (SelectedGameManager.Instance != null && SelectedGameManager.Instance.SelectedGame != null)
            {
                settings.SelectedGameGuid = SelectedGameManager.Instance.SelectedGame.GetGuid();
            }
            else if (SelectedGameManager.Instance != null && SelectedGameManager.Instance.GameOptions.Count > 0)
            {
                settings.SelectedGameGuid = SelectedGameManager.Instance.GameOptions[0].GetGuid();
            }
        }

        private static void Validate(AppSettings settings)
        {
            settings.BindingProfiles ??= new List<string>();
            settings.BindingProfiles.RemoveAll(string.IsNullOrWhiteSpace);
            settings.EditingBindingProfile ??= "";
            settings.GameRebinds ??= new List<GameRebinds>();
            foreach (var rebinds in settings.GameRebinds)
            {
                rebinds.Profiles ??= new List<ProfileRebinds>();
            }

            settings.WindowMode = Mathf.Clamp(settings.WindowMode, 0, 2);
            settings.ResolutionWidth = Mathf.Max(1, settings.ResolutionWidth);
            settings.ResolutionHeight = Mathf.Max(1, settings.ResolutionHeight);
            settings.FpsLimitIndex = Mathf.Clamp(settings.FpsLimitIndex, 0, FpsTargets.Length - 1);
            settings.QualityLevel =
                Mathf.Clamp(settings.QualityLevel, 0, Mathf.Max(0, QualitySettings.names.Length - 1));
            settings.FieldOfView = Mathf.Clamp(settings.FieldOfView, AppSettings.MinFieldOfView, AppSettings.MaxFieldOfView);
            settings.MasterVolume = Mathf.Clamp01(settings.MasterVolume);
            settings.SwerveVolume = Mathf.Clamp01(settings.SwerveVolume);
            settings.ScoringVolume = Mathf.Clamp01(settings.ScoringVolume);
            settings.RobotVolume = Mathf.Clamp01(settings.RobotVolume);
            settings.FieldVolume = Mathf.Clamp01(settings.FieldVolume);
            settings.SelectedControllerRebinding = Mathf.Clamp(settings.SelectedControllerRebinding, 0, 1);

            settings.DriveTunings ??= new List<ProfileDriveTuning>();
            if (settings.DriveTunings.Count == 0)
            {
                MoveDriveTuningIntoProfiles(settings);
            }

            foreach (var saved in settings.DriveTunings)
            {
                saved.Keyboard ??= new DriveTuning();
                saved.Controller ??= new DriveTuning();
                saved.Keyboard.Clamp();
                saved.Controller.Clamp();
            }

            settings.ThirdPersonDistance = Mathf.Clamp(settings.ThirdPersonDistance, -AppSettings.ThirdPersonReach, AppSettings.ThirdPersonReach);
            settings.ThirdPersonHeight = Mathf.Clamp(settings.ThirdPersonHeight, -AppSettings.ThirdPersonReach, AppSettings.ThirdPersonReach);
            settings.FirstPersonDistance = Mathf.Clamp(settings.FirstPersonDistance, 0f, AppSettings.FirstPersonReach);
            settings.FirstPersonHeight = Mathf.Clamp(settings.FirstPersonHeight, 0f, AppSettings.FirstPersonReach);
        }

        /// <summary>
        /// Drive tuning used to be one set per player in the match settings, with the slow modes kept per
        /// game. It belongs to keybind profiles now, the keyboard and controllers apart; every profile starts
        /// from what player 1 had, and the slow modes from the game last picked.
        /// </summary>
        private static void MoveDriveTuningIntoProfiles(AppSettings settings)
        {
            MatchManager.EnsureInstanceExists();
            var player = MatchManager.Instance != null ? MatchManager.Instance.GetOrCreatePlayerSettings(0) : new PlayerSettings();
            var game = settings.GameRebinds.Find(entry => entry.GameGuid == settings.SelectedGameGuid) ?? new GameRebinds();
            var tuning = new DriveTuning
            {
                MoveSpeed = player.moveSpeed,
                TurnSpeed = player.rotationSpeed,
                MoveExponent = player.moveExponent,
                BrakeTime = player.brakeTime,
                SlowMode1 = game.DriveActionKey1Percent,
                SlowMode2 = game.DriveActionKey2Percent,
                SlowMode3 = game.DriveActionKey3Percent,
                ActionKeyMode = game.ActionKeyMode,
            };

            foreach (var profile in new[] { BindingProfiles.Default }.Concat(settings.BindingProfiles))
            {
                settings.DriveTunings.Add(new ProfileDriveTuning { Profile = profile, Keyboard = tuning.Copy(), Controller = tuning.Copy() });
            }
        }

        private static void Migrate(AppSettings settings)
        {
            if (settings.SettingsVersion < 2 && !MigrateFlatRebindsToPerGame(settings))
            {
                return;
            }

            if (settings.SettingsVersion < 4 && settings.ModdingEulaAccepted)
            {
                Debug.LogWarning("Modding EULA accepted in settings.json. This is no longer supported. Please remove the setting.");
                settings.ModdingEulaAccepted = false;
            }

            settings.SettingsVersion = CurrentSettingsVersion;
        }

        private static bool MigrateFlatRebindsToPerGame(AppSettings settings)
        {
            if (string.IsNullOrEmpty(settings.Rebinds) && string.IsNullOrEmpty(settings.Rebinds2))
            {
                return true;
            }

            var migrationGuid = settings.SelectedGameGuid;
            if (string.IsNullOrEmpty(migrationGuid))
            {
                migrationGuid = SelectedGameManager.PendingSelectedGameGuid;
            }

            if (string.IsNullOrEmpty(migrationGuid)
                && SelectedGameManager.Instance != null
                && SelectedGameManager.Instance.GameOptions.Count > 0)
            {
                migrationGuid = SelectedGameManager.Instance.GameOptions[0].GetGuid();
            }

            if (string.IsNullOrEmpty(migrationGuid))
            {
                return false;
            }

            var entry = settings.GetOrCreateGameRebinds(migrationGuid);
            if (string.IsNullOrEmpty(entry.Keyboard))
            {
                entry.Keyboard = settings.Rebinds ?? "";
            }

            if (string.IsNullOrEmpty(entry.Controller))
            {
                entry.Controller = settings.Rebinds2 ?? "";
            }

            settings.Rebinds = "";
            settings.Rebinds2 = "";
            return true;
        }
    }

    [Serializable]
    public class AppSettings
    {
        public int WindowMode = 0;
        public int ResolutionWidth = 1920;
        public int ResolutionHeight = 1080;
        public int FpsLimitIndex = 5;
        public int QualityLevel = 0;

        /// <summary>
        /// Vertical field of view for the in-game cameras, in degrees. The default is the 75 every
        /// first person, third person and driver station camera in both games was built at, and the
        /// range either side of it is the one that suited these views.
        /// </summary>
        public const float MinFieldOfView = 50f;
        public const float MaxFieldOfView = 100f;
        public const float DefaultFieldOfView = 75f;

        public float FieldOfView = DefaultFieldOfView;

        /// <summary>
        /// How far the cameras sit from where they were built to, in metres. The third person camera moves
        /// further (positive) or closer and higher or lower, still looking at the robot; the first person
        /// one only further back and higher, since closer or lower puts it inside the robot.
        /// </summary>
        public const float ThirdPersonReach = 1f;
        public const float FirstPersonReach = 2f;

        public float ThirdPersonDistance;
        public float ThirdPersonHeight;
        public float FirstPersonDistance;
        public float FirstPersonHeight;

        public float MasterVolume = 1f;
        public float SwerveVolume = 1f;
        public float ScoringVolume = 1f;
        public float RobotVolume = 1f;
        public float FieldVolume = 1f;
        public int SelectedControllerRebinding = 0;

        public string Rebinds = "";
        public string Rebinds2 = "";
        public List<GameRebinds> GameRebinds = new();

        /// <summary>Names of the keybind profiles the player made. The default profile isn't listed.</summary>
        public List<string> BindingProfiles = new();

        /// <summary>The profile the keybind settings show, blank for the default.</summary>
        public string EditingBindingProfile = "";

        /// <summary>How each profile drives, the default's included. Shared by every game.</summary>
        public List<ProfileDriveTuning> DriveTunings = new();

        public string SelectedGameGuid = "";
        public bool ModdingEulaAccepted = false;

        /// <summary>Keep faster-loading copies of compressed mods, at about twice their disk space (see ModCache).</summary>
        public bool QuickLoadMods = true;
        public int SettingsVersion = 1;

        public GameRebinds GetOrCreateGameRebinds(string gameGuid)
        {
            if (string.IsNullOrEmpty(gameGuid))
            {
                gameGuid = "";
            }

            var entry = GameRebinds.Find(r => r.GameGuid == gameGuid);
            if (entry == null)
            {
                entry = new GameRebinds { GameGuid = gameGuid };
                GameRebinds.Add(entry);
            }

            return entry;
        }

        public ProfileDriveTuning GetOrCreateDriveTuning(string profile)
        {
            profile ??= "";
            var saved = DriveTunings.Find(candidate => candidate.Profile == profile);
            if (saved == null)
            {
                saved = new ProfileDriveTuning { Profile = profile };
                DriveTunings.Add(saved);
            }

            return saved;
        }
    }

    [Serializable]
    public class GameRebinds
    {
        public string GameGuid = "";
        public string Keyboard = "";
        public string Controller = "";

        /// <summary>Slow modes from before they moved into each profile's <see cref="DriveTuning"/>; read once, to move them.</summary>
        public float DriveActionKey1Percent = 0.3f;
        public float DriveActionKey2Percent = 0.65f;
        public float DriveActionKey3Percent = 1f;
        public int ActionKeyMode = (int)MoSimCore.Enums.ActionKeyMode.Hold;

        /// <summary>This game's binds in each profile the player made. The default profile's are above.</summary>
        public List<ProfileRebinds> Profiles = new();
    }

    [Serializable]
    public class ProfileDriveTuning
    {
        public string Profile = "";
        public DriveTuning Keyboard = new();
        public DriveTuning Controller = new();
    }

    [Serializable]
    public class ProfileRebinds
    {
        public string Name = "";
        public string Overrides = "";
    }

    [Serializable]
    internal class LegacyGameSettings
    {
        public int windowMode = 0;
        public int resolutionWidth = 1920;
        public int resolutionHeight = 1080;
        public int fpsLimitIndex = 5;
        public int qualityLevel = 0;
        public float masterVolume = 1f;
        public float musicVolume = 1f;
        public float fieldVolume = 1f;
        public float robotVolume = 1f;
        public string selectedGameGuid = "";
        public string selectedRobotGuid = "";
        public bool moddingEulaAccepted = false;
        public int settingsVersion = 1;
    }
}
