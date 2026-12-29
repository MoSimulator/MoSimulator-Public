using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GameSystems.Cameras;
using GameSystems.Settings;
using MoSimCore.BaseClasses;
using MoSimCore.BaseClasses.GameManagement;
using MoSimCore.Enums;
using MoSimCore.GameSelection;
using MoSimCore.SceneTransitions;
using MoSimLib;
using RobotFramework;
using UnityEngine;
#if UNITY_EDITOR
using MoSimCore.BaseClasses.GameManagement.AudioManagement;
using MoSimCore.BaseClasses.GameManagement.TimerManagement;
using UnityEngine.InputSystem;
#endif

namespace GameSystems.Management
{
    public class RobotSpawnController : MonoBehaviour
    {
        [SerializeField] private AudioListener listener;

        [SerializeField] private GameObject preloadPrefab;

        [field: SerializeField] public GameObject[] BlueSpawnedRobots { get; private set; }
        [field: SerializeField] public bool[] BlueRobotsModded { get; private set; }
        [field: SerializeField] public GameObject[] RedSpawnedRobots { get; private set; }
        [field: SerializeField] public bool[] RedRobotsModded { get; private set; }

        private readonly List<RobotBase> _spawnedRobots = new();

#if UNITY_EDITOR
        private RobotMetadataSO _editorRobotOverride;
        private int _editorVariantIndex;
        private bool _editorWaitingForInitialSpawn;
        private bool _editorInitialSpawnComplete;
        private BaseTimerManager _editorTimer;

        public bool EditorWaitingForInitialSpawn => _editorWaitingForInitialSpawn;
        public bool EditorInitialSpawnComplete => _editorInitialSpawnComplete;
        public RobotMetadataSO EditorRobotOverride => _editorRobotOverride;
        public int EditorVariantIndex => _editorVariantIndex;

        public bool EditorTrySwitchRobot(RobotMetadataSO robot, int variantIndex, out string error)
        {
            if (!Application.isPlaying)
                error = "Enter Play mode before applying a robot.";
            else if (!isActiveAndEnabled)
                error = "The scene's robot spawn controller is not active.";
            else if (!EditorValidateRobot(robot, variantIndex, gameYear, gameType, out error))
                return false;
            else if (!MatchManager.Instance || MatchManager.Instance.MatchSettings == null ||
                     MatchManager.Instance.MatchSettings.gameMode != GameMode.Singleplayer)
                error = "Robot switching requires a singleplayer match.";
            else if (!RobotLoader.Instance)
                error = "RobotLoader is missing from this scene.";
            else if (!BaseGameManager.Instance || !BaseGameManager.Instance.isActiveAndEnabled)
                error = "An active game manager is required.";
            else if (!BaseGameManager.Instance.GetComponent<BaseTimerManager>() ||
                     !BaseGameManager.Instance.GetComponent<BaseAudioManager>())
                error = "The game manager requires timer and audio components.";
            else if (BaseGameManager.Instance.IsResetting)
                error = "Wait for the current match reset to finish.";
            else if (Time.timeScale <= 0f)
                error = "Resume the match before switching robots.";
            else if (!_editorWaitingForInitialSpawn && !_editorInitialSpawnComplete)
                error = "The initial robot spawn is still initializing.";
            else if (_editorInitialSpawnComplete && !SceneManager.Instance)
                error = "The scene transition manager is required to reset the match.";
            else
            {
                var timer = BaseGameManager.Instance.GetComponent<BaseTimerManager>();
                if (_editorTimer != timer)
                {
                    if (_editorTimer) _editorTimer.OnMatchStart -= EditorMarkMatchCheated;
                    _editorTimer = timer;
                    _editorTimer.OnMatchStart += EditorMarkMatchCheated;
                }

                _editorRobotOverride = robot;
                _editorVariantIndex = variantIndex;
                EditorMarkMatchCheated();
                if (_editorInitialSpawnComplete)
                {
                    foreach (var spawnedRobot in _spawnedRobots)
                        if (spawnedRobot) Destroy(spawnedRobot.gameObject);
                    BaseGameManager.Instance.StartCoroutine(BaseGameManager.Instance.ResetMatch());
                }

                error = null;
                return true;
            }

            return false;
        }

        public static bool EditorValidateRobot(RobotMetadataSO robot, int variantIndex, int year, GameType type,
            out string error)
        {
            if (!robot)
                error = "Select a robot metadata asset.";
            else if (robot.GameYear != year || robot.GameType != type)
                error = $"This robot belongs to {robot.GameType} {robot.GameYear}, not {type} {year}.";
            else if (variantIndex < 0 || variantIndex > (robot.AlternateRobots?.Count ?? 0))
                error = "The selected variant is no longer available.";
            else if (variantIndex == 0 ? !robot.RobotPrefab :
                     robot.GetAlternateVariant(variantIndex) == null ||
                     !robot.GetAlternateVariant(variantIndex).RobotPrefab)
                error = "The selected variant has no robot prefab.";
            else
            {
                var prefab = robot.GetRobotPrefabForVariant(variantIndex);
                var input = prefab.GetComponent<PlayerInput>();
                if (!prefab.GetComponent<Rigidbody>() || !input || !input.actions)
                {
                    error = "The selected robot prefab needs a root Rigidbody and PlayerInput with an action asset.";
                    return false;
                }

                if (!prefab.CompareTag("BlueRobot") && !prefab.CompareTag("RedRobot"))
                {
                    error = "The selected robot prefab must have a BlueRobot or RedRobot root tag for match resets.";
                    return false;
                }

                error = null;
                return true;
            }

            return false;
        }

        public static PlayerSettings EditorCreateSpawnSettings(PlayerSettings settings, RobotMetadataSO robot,
            int variantIndex)
        {
            return new PlayerSettings
            {
                alliance = settings.alliance,
                robotGuid = robot.GetGuid(),
                robotVariantIndex = variantIndex,
                CrescendoSpawnpoints = EditorCopySpawns(settings.CrescendoSpawnpoints),
                ReefscapeSpawnpoints = EditorCopySpawns(settings.ReefscapeSpawnpoints),
                RebuiltSpawnpoints = EditorCopySpawns(settings.RebuiltSpawnpoints)
            };
        }

        private static List<SavedSpawnpoint> EditorCopySpawns(List<SavedSpawnpoint> spawns)
        {
            return spawns == null ? new List<SavedSpawnpoint>() : spawns.Select(saved => new SavedSpawnpoint
            {
                key = saved.key,
                spawn = saved.spawn == null ? null : new Spawn
                {
                    position = saved.spawn.position,
                    rotation = saved.spawn.rotation
                }
            }).ToList();
        }

        private void EditorMarkMatchCheated()
        {
            if (BaseGameManager.Instance) BaseGameManager.Instance.wasCheated = true;
        }

        private void OnDestroy()
        {
            if (_editorTimer) _editorTimer.OnMatchStart -= EditorMarkMatchCheated;
        }
#endif

        [Header("Blue Cameras")] [SerializeField]
        private MainCameraScript blueMainCamera;

        [SerializeField] private ThirdPersonVCam blueThirdPersonCam;
        [SerializeField] private FirstPersonVCam blueFirstPersonCam;
        [SerializeField] private DriverStationVCam blueDriverStationCam;
        [SerializeField] private DriverStationVCam multiplayerBlueDriverStationCam;

        [Header("Red Cameras")] [SerializeField]
        private MainCameraScript redMainCamera;

        [SerializeField] private ThirdPersonVCam redThirdPersonCam;
        [SerializeField] private FirstPersonVCam redFirstPersonCam;
        [SerializeField] private DriverStationVCam redDriverStationCam;
        [SerializeField] private DriverStationVCam multiplayerRedDriverStationCam;

        [Header("Focus Points")] [SerializeField]
        private Transform blueFocusPoint;

        [SerializeField] private Transform redFocusPoint;

        [Header("Spawn Points")] [SerializeField]
        private Transform[] blueSpawnPoints;

        [SerializeField] private Transform[] redSpawnPoints;

        [SerializeField] private RobotMetadataSO robotOverride;
        [Tooltip("Used only with Robot Override. 0 selects the default robot; 1 and up select alternates. Clamped to the available versions.")]
        [SerializeField, Min(0)] private int robotVersionId;

        [SerializeField] private int gameYear;

        [Tooltip("The game type this spawn controller belongs to. Robots from a different game type are flagged as cheating.")]
        [SerializeField] private GameType gameType = GameType.FRC;

        [Header("Starting Line Bounds (same-alliance collision resolution)")]
        [Tooltip(
            "The Blue ROBOT STARTING LINE zone. Per FRC G303, a robot only needs to overlap this box (not fit inside it) - same-alliance collision resolution only pulls a spawn back if it's pushed completely clear of this box.")]
        [SerializeField]
        private BoxCollider blueStartingLine;

        [Tooltip("The Red ROBOT STARTING LINE zone. Same overlap-only rule as blueStartingLine.")] [SerializeField]
        private BoxCollider redStartingLine;

        private void Awake()
        {
            StartCoroutine(StartMatch());
        }

        public IEnumerator StartMatch()
        {
            yield return null;

            Utils.ClearCache();

            _spawnedRobots.Clear();

            MatchSettings matchSettings = new MatchSettings
            {
                gameMode = GameMode.Singleplayer
            };
            PlayerSettings p1Settings = new PlayerSettings()
            {
                alliance = Alliance.Blue,
                cameraMode = CameraMode.ThirdPerson,
                moveSpeed = 1f,
                moveExponent = 2f,
                brakeTime = 0f,
                rotationSpeed = 0.6f,
                perspectiveAutoAlign = true,
                robotVariantIndex = 0,
                useVanity = false,
                controllerRumble = 1f,
                modpackGuid = "",
            };
            PlayerSettings p2Settings = null;

            if (MatchManager.Instance != null)
            {
                matchSettings = MatchManager.Instance.MatchSettings;
                p1Settings = MatchManager.Instance.GetOrCreatePlayerSettings(0);
                p2Settings = MatchManager.Instance.GetOrCreatePlayerSettings(1);
            }

            RobotBase.RobotCount = matchSettings == null ? 1 : matchSettings.gameMode == GameMode.Singleplayer ? 1 : 2;
            RobotBase.SpawnedCount = 0;
            listener.enabled = true;
#if UNITY_EDITOR
            if (!_editorInitialSpawnComplete) _editorWaitingForInitialSpawn = true;
#endif
            yield return new WaitUntil(() => RobotLoader.Instance && RobotLoader.Instance.AllRobotsLoaded);
#if UNITY_EDITOR
            _editorWaitingForInitialSpawn = false;
#endif

            var sameAlliance = matchSettings == null || matchSettings.gameMode == GameMode.LocalMultiplayer &&
                p1Settings.alliance == p2Settings.alliance;
            var perAllianceCount = sameAlliance ? 2 : 1;

            BlueSpawnedRobots = new GameObject[perAllianceCount];
            RedSpawnedRobots = new GameObject[perAllianceCount];
            BlueRobotsModded = new bool[BlueSpawnedRobots.Length];
            RedRobotsModded = new bool[RedSpawnedRobots.Length];

            switch (matchSettings.gameMode)
            {
                case GameMode.Singleplayer:
                {
                    var alliance = p1Settings.alliance;
                    var cameraMode = p1Settings.cameraMode;
#if UNITY_EDITOR
                    var selectedRobot = _editorRobotOverride ? _editorRobotOverride : ResolveRobotForSettings(p1Settings, alliance);
#else
                    var selectedRobot = ResolveRobotForSettings(p1Settings, alliance);
#endif

                    if ((!selectedRobot || !selectedRobot.RobotPrefab) && !robotOverride
#if UNITY_EDITOR
                        && !_editorRobotOverride
#endif
                       )
                    {
                        Debug.LogError("[SpawnSelect] No robot selected or robot prefab is null.");
                        yield break;
                    }

                    int? variantOverride = robotOverride
                        ? Mathf.Clamp(robotVersionId, 0, robotOverride.AlternateRobots?.Count ?? 0)
                        : (int?)null;
#if UNITY_EDITOR
                    var spawnRobot = _editorRobotOverride ? _editorRobotOverride : robotOverride ?? selectedRobot;
                    if (_editorRobotOverride) variantOverride = _editorVariantIndex;
#else
                    var spawnRobot = robotOverride ?? selectedRobot;
#endif
                    SpawnRobot(0, spawnRobot, alliance, cameraMode, p1Settings, variantOverride);
                    ConfigureSingleplayerCameras(cameraMode, alliance);
                    break;
                }
                case GameMode.LocalMultiplayer:
                {
                    var p1Alliance = p1Settings.alliance;
                    var p2Alliance = p2Settings.alliance;
                    var blueCameraMode = p1Alliance == Alliance.Blue ? p1Settings.cameraMode : p2Settings.cameraMode;
                    var redCameraMode = p1Alliance == Alliance.Red ? p1Settings.cameraMode : p2Settings.cameraMode;

                    var p1Robot = ResolveRobotForSettings(p1Settings, p1Alliance);
                    var p2Robot = ResolveRobotForSettings(p2Settings, p2Alliance);

                    if (SpawnDebugLog.Enabled)
                        print($"[SpawnDebug] LocalMultiplayer start. sameAlliance={sameAlliance} " +
                              $"p1: guid='{p1Settings.robotGuid}' robot='{p1Robot?.TeamName}' alliance={p1Alliance} variant={p1Settings.robotVariantIndex} | " +
                              $"p2: guid='{p2Settings.robotGuid}' robot='{p2Robot?.TeamName}' alliance={p2Alliance} variant={p2Settings.robotVariantIndex}");

                    if (!p1Robot || !p1Robot.RobotPrefab || !p2Robot || !p2Robot.RobotPrefab)
                    {
                        Debug.LogError("[SpawnSelect] One or both robots are not selected or their prefabs are null.");
                        yield break;
                    }

                    if (!sameAlliance)
                    {
                        SpawnRobot(0, p1Robot, p1Alliance, blueCameraMode, p1Settings);
                        SpawnRobot(0, p2Robot, p2Alliance, redCameraMode, p2Settings);
                        ConfigureMultiplayer1V1Cameras(blueCameraMode, redCameraMode);
                    }
                    else
                    {
                        SpawnRobot(0, p1Robot, p1Alliance, blueCameraMode, p1Settings);
                        SpawnRobot(1, p2Robot, p2Alliance, redCameraMode, p2Settings);

                        var p1Go = p1Alliance == Alliance.Blue ? BlueSpawnedRobots[0] : RedSpawnedRobots[0];
                        var p2Go = p2Alliance == Alliance.Blue ? BlueSpawnedRobots[1] : RedSpawnedRobots[1];

                        // If p2 needs to move, destroy this instance and re-instantiate at the
                        // corrected spot instead of teleporting the live one - see SaveResolvedSpawn
                        // for why.
                        var corrected = ResolveSameAllianceCollision(p1Go, p2Go, p2Settings, p2Alliance,
                            p2Go.transform.eulerAngles.y);
                        if (corrected)
                        {
                            Destroy(p2Go);
                            SpawnRobot(1, p2Robot, p2Alliance, redCameraMode, p2Settings);
                        }

                        ConfigureMultiplayer2V0Cameras(blueCameraMode, redCameraMode, p1Alliance);
                    }

                    break;
                }
                default:
                    Debug.LogError("Invalid game mode selected.");
                    break;
            }


            ApplyCameraPreferences();
            RunPostSpawnProcessors();
            EnforceSingleListener();
#if UNITY_EDITOR
            _editorInitialSpawnComplete = true;
#endif
        }

        /// <summary>
        /// The main-camera prefabs carry their own (enabled) AudioListeners, so activating
        /// them leaves two live listeners. Keep the scene-default listener as the only one.
        /// </summary>
        private void EnforceSingleListener()
        {
            foreach (var audioListener in FindObjectsByType<AudioListener>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                audioListener.enabled = audioListener == listener;
            }
        }

        private Spawn GetSpawn(PlayerSettings playerSettings, int playerIndex, GameObject robotPrefab,
            bool saveDefault = true)
        {
            Transform defPos = blueSpawnPoints[playerIndex];
            Vector3 defaultPos = defPos.position;
            Quaternion defaultRot = defPos.rotation;

            var robotBase = robotPrefab != null ? robotPrefab.GetComponent<RobotBase>() : null;

            if (robotPrefab != null && robotBase != null && robotBase.useCustomDefaultSpawn)
            {
                defaultPos = new Vector3(robotBase.defaultSpawn.position.x, defPos.position.y,
                    robotBase.defaultSpawn.position.y);
                defaultRot = Quaternion.Euler(0f, robotBase.defaultSpawn.rotation, 0f);
            }

            var spawn = playerSettings.GetSpawnpoint(gameYear);
            if (spawn == null)
            {
                Spawn newSpawn = new Spawn();
                newSpawn.position = defaultPos;
                newSpawn.rotation = defaultRot;
                if (saveDefault) playerSettings.SaveSpawnpoint(gameYear, newSpawn);
                spawn = newSpawn;
                if (SpawnDebugLog.Enabled)
                    print(
                        $"[SpawnDebug] GetSpawn: no saved spawn for guid='{playerSettings.robotGuid}' playerIndex={playerIndex} alliance={playerSettings.alliance}, using default {defaultPos}");
            }
            else
            {
                if (SpawnDebugLog.Enabled)
                    print(
                        $"[SpawnDebug] GetSpawn: loaded saved spawn for guid='{playerSettings.robotGuid}' playerIndex={playerIndex} alliance={playerSettings.alliance} pos={spawn.position}");
            }

            if (playerSettings.alliance == Alliance.Red)
            {
                return FlipSpawn(spawn);
            }

            return spawn;
        }

        /// <summary>
        /// Blue/Red world-space conversion. Saved spawnpoints are always stored blue-relative;
        /// this flips to/from the Red-alliance world position. Self-inverse, so calling it twice
        /// returns the original value.
        /// </summary>
        private static Spawn FlipSpawn(Spawn spawn)
        {
            return new Spawn
            {
                position = new Vector3(-spawn.position.x, spawn.position.y, -spawn.position.z),
                rotation = spawn.rotation * Quaternion.Euler(0f, 180f, 0f)
            };
        }

        /// <summary>
        /// Computes a corrected spawn for player 2 (if needed) and saves it via SaveResolvedSpawn -
        /// does NOT touch player 2's live transform; the caller re-instantiates instead (see
        /// SaveResolvedSpawn for why). Returns whether a correction was needed. Y is never touched
        /// anywhere in this - only X and Z are searched/adjusted.
        /// Phase 0 (cheap-fix X-phase): at the original Z, sweeps X checking EVERYTHING at once -
        /// clear of player 1, clear of all field geometry (wall/HUB/BUMP), and overlapping the
        /// starting line. If this finds a spot, it's used as-is and the two phases below are skipped
        /// entirely - most collisions are just "P2 needs to slide a bit along the line", and this
        /// avoids moving Z at all for that common case.
        /// Otherwise, falls through to the old two-phase resolution:
        /// Z-phase: searches Z outward from player 1 for a spot clear of BOTH player 1 and the field
        /// perimeter wall ONLY (not trench, not HUB, not BUMP - those are the X-phase's job) at the
        /// current X, preferring whichever direction ends up closer to the field centerline (away
        /// from the side walls). X is not touched here.
        /// X-phase: runs after Z is settled, and only handles two things - (1) per FRC G303 the robot
        /// only needs to overlap the starting line, not sit fully inside it, so this restores overlap
        /// if the robot isn't touching the line at all; (2) if the (line-overlapping) position still
        /// overlaps field geometry - i.e. the HUB/BUMP sitting in front of the line - sweeps X within
        /// the line's overlap range (toward the wall first, then away) to dodge it. This phase does
        /// not re-check against player 1.
        /// Falls back to the minimum separation from player 1 if the Z-phase finds nothing at all,
        /// rather than leaving the robots stacked or hanging. Uses each robot's real collider bounds
        /// instead of a guessed size - robots vary a lot, so a fixed clearance can't fit all of them.
        /// Every search is bounded (fixed step counts), so it can't hang.
        /// </summary>
        private bool ResolveSameAllianceCollision(GameObject p1Go, GameObject p2Go, PlayerSettings p2Settings,
            Alliance p2Alliance, float p2SpawnYaw)
        {
            var p1Bounds = ComputeWorldBounds(p1Go);
            var p2Bounds = ComputeWorldBounds(p2Go);

            var originalPos = p2Go.transform.position;

            var expandedP1 = p1Bounds;
            expandedP1.Expand(0.3f);
            var initiallyOverlapping = expandedP1.Intersects(p2Bounds) || PhysicsOverlap.AnyBox(
                p2Bounds.center, p2Bounds.extents, Quaternion.identity, LayerMask.GetMask("Field"),
                QueryTriggerInteraction.Collide);

            if (SpawnDebugLog.Enabled)
                print(
                    $"[SpawnDebug] Resolve check: p1Bounds center={p1Bounds.center} extents={p1Bounds.extents} | p2Bounds center={p2Bounds.center} extents={p2Bounds.extents} | needsResolution={initiallyOverlapping}");

            if (!initiallyOverlapping)
            {
                return false;
            }

            var lineCollider = p2Alliance == Alliance.Blue ? blueStartingLine : redStartingLine;
            var resolvedCenter = p2Bounds.center;

            // Phase 0: X-only sweep at the original Z, checking against everything at once.
            if (lineCollider && TryFindClearX(p1Bounds, p2Bounds, lineCollider.bounds, out var quickX))
            {
                resolvedCenter.x = quickX;
            }
            else
            {
                // Z-phase: wall/robot avoidance only.
                if (TryFindClearZ(p1Bounds, p2Bounds, out var clearZ))
                {
                    resolvedCenter.z = clearZ;
                }
                else
                {
                    var requiredZOffset = p1Bounds.extents.z + p2Bounds.extents.z + 0.15f;
                    var sign = p1Bounds.center.z >= 0f ? -1f : 1f;
                    resolvedCenter.z = p1Bounds.center.z + sign * requiredZOffset;
                    Debug.LogWarning(
                        $"[SpawnSelect] {p1Go.name}/{p2Go.name}: no Z clear of both the other robot and field geometry was found. Used the minimum separation from player 1 as a best effort - this spot may still overlap field geometry.");
                }

                // X-phase: line-overlap and HUB/BUMP avoidance only (no re-check against player 1).
                if (lineCollider)
                {
                    var lineBounds = lineCollider.bounds;
                    var testFootprint = p2Bounds;
                    testFootprint.center = resolvedCenter;

                    var onLine = testFootprint.Intersects(lineBounds);
                    var blockedByField = PhysicsOverlap.AnyBox(resolvedCenter, p2Bounds.extents, Quaternion.identity,
                        LayerMask.GetMask("Field"), QueryTriggerInteraction.Collide);

                    if (!onLine || blockedByField)
                    {
                        resolvedCenter.x = ResolveX(resolvedCenter, p2Bounds, lineBounds, onLine, blockedByField);
                    }
                }
                else
                {
                    Debug.LogWarning(
                        $"[SpawnSelect] No starting line BoxCollider assigned for {p2Alliance} on {name}; skipping line-overlap/HUB/BUMP correction.");
                }
            }

            // resolvedCenter is where p2Bounds' center should end up; apply the same X/Z delta to the
            // actual transform rather than assigning resolvedCenter directly, since the collider
            // bounds' center isn't necessarily the same point as the transform's origin (this keeps Y
            // exactly as spawned instead of snapping it to the bounds' center height).
            var finalPos = originalPos + new Vector3(resolvedCenter.x - p2Bounds.center.x, 0f,
                resolvedCenter.z - p2Bounds.center.z);

            if (finalPos == originalPos)
            {
                return false;
            }

            Debug.LogWarning(
                $"[SpawnSelect] Same-alliance spawn correction: {p2Go.name} needs to move from {originalPos} to {finalPos}.");
            SaveResolvedSpawn(finalPos, p2SpawnYaw, p2Settings, p2Alliance);
            return true;
        }

        /// <summary>
        /// Phase 0 search: at the current (unchanged) Z, sweeps X - starting at the original X, then
        /// toward the wall, then away from it - within the starting line's overlap range, looking for
        /// a spot clear of player 1 AND all field geometry (wall/HUB/BUMP, unfiltered - unlike the
        /// Z-phase's wall-only check) that still overlaps the starting line. This is the "everything
        /// at once" cheap fix: most same-alliance collisions are two robots too close together along
        /// the line, and this resolves those without ever touching Z.
        /// </summary>
        private static bool TryFindClearX(Bounds p1Bounds, Bounds p2Bounds, Bounds lineBounds, out float resultX)
        {
            const float margin = 0.15f;
            const float step = 0.05f;
            var fieldLayerMask = LayerMask.GetMask("Field");

            var expandedP1 = p1Bounds;
            expandedP1.Expand(margin * 2f);

            var minX = lineBounds.min.x - p2Bounds.extents.x;
            var maxX = lineBounds.max.x + p2Bounds.extents.x;
            var startX = Mathf.Clamp(p2Bounds.center.x, minX, maxX);

            bool Clear(float x)
            {
                var center = new Vector3(x, p2Bounds.center.y, p2Bounds.center.z);
                var testBounds = new Bounds(center, p2Bounds.size);

                if (expandedP1.Intersects(testBounds))
                {
                    return false;
                }

                if (PhysicsOverlap.AnyBox(center, p2Bounds.extents, Quaternion.identity, fieldLayerMask,
                        QueryTriggerInteraction.Collide))
                {
                    return false;
                }

                return testBounds.Intersects(lineBounds);
            }

            if (Clear(startX))
            {
                resultX = startX;
                return true;
            }

            for (var x = startX; x >= minX; x -= step)
            {
                if (Clear(x))
                {
                    resultX = x;
                    return true;
                }
            }

            for (var x = startX; x <= maxX; x += step)
            {
                if (Clear(x))
                {
                    resultX = x;
                    return true;
                }
            }

            resultX = 0f;
            return false;
        }

        /// <summary>
        /// Z-phase search: at the current X, searches Z outward from player 1 for a spot clear of
        /// both player 1 and the field perimeter wall ONLY (not trench, not HUB, not BUMP - those are
        /// the X-phase's job). Tries the direction that ends up closer to the field centerline (z=0)
        /// first, i.e. away from the side walls.
        /// </summary>
        private static bool TryFindClearZ(Bounds p1Bounds, Bounds p2Bounds, out float resultZ)
        {
            const float margin = 0.15f;
            const float zStep = 0.1f;
            const float maxZSearchDistance = 8f;
            var fieldLayerMask = LayerMask.GetMask("Field");

            var startZOffset = p1Bounds.extents.z + p2Bounds.extents.z + margin;
            var preferredZSign = p1Bounds.center.z >= 0f ? -1f : 1f;

            bool Clear(float z)
            {
                var center = new Vector3(p2Bounds.center.x, p2Bounds.center.y, z);
                var expandedP1 = p1Bounds;
                expandedP1.Expand(margin * 2f);
                var testBounds = new Bounds(center, p2Bounds.size);
                if (expandedP1.Intersects(testBounds))
                {
                    return false;
                }

                return !HitsWall(center, p2Bounds.extents, fieldLayerMask);
            }

            foreach (var sign in new[] { preferredZSign, -preferredZSign })
            {
                for (var offset = startZOffset; offset <= maxZSearchDistance; offset += zStep)
                {
                    var z = p1Bounds.center.z + sign * offset;
                    if (Clear(z))
                    {
                        resultZ = z;
                        return true;
                    }
                }
            }

            resultZ = 0f;
            return false;
        }

        /// <summary>
        /// Checks the "Field" layer, but ignores anything that isn't the field perimeter wall itself
        /// (trench/HUB/BUMP colliders all share the same "Field" layer with no way to tell them apart
        /// by layer alone, so this walks each hit's ancestors looking for a "FieldPerimeter" object).
        /// </summary>
        private static bool HitsWall(Vector3 center, Vector3 halfExtents, int fieldLayerMask)
        {
            var hits = PhysicsOverlap.Box(center, halfExtents, Quaternion.identity, fieldLayerMask,
                QueryTriggerInteraction.Collide);
            foreach (var hit in hits)
            {
                for (var t = hit.transform; t != null; t = t.parent)
                {
                    if (t.name.IndexOf("FieldPerimeter", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// X-phase search: at the resolved Z, finds an X that overlaps the starting line and is clear
        /// of field geometry (HUB/BUMP), starting at the current X, then toward the wall, then away
        /// from it, within the line's overlap range. Does not check against player 1.
        /// </summary>
        private static float ResolveX(Vector3 center, Bounds p2Bounds, Bounds lineBounds, bool onLine,
            bool blockedByField)
        {
            const float step = 0.05f;
            var fieldLayerMask = LayerMask.GetMask("Field");

            var minX = lineBounds.min.x - p2Bounds.extents.x;
            var maxX = lineBounds.max.x + p2Bounds.extents.x;

            bool Ok(float x)
            {
                var testCenter = new Vector3(x, center.y, center.z);
                if (PhysicsOverlap.AnyBox(testCenter, p2Bounds.extents, Quaternion.identity, fieldLayerMask,
                        QueryTriggerInteraction.Collide))
                {
                    return false;
                }

                var testFootprint = p2Bounds;
                testFootprint.center = testCenter;
                return testFootprint.Intersects(lineBounds);
            }

            if (onLine && !blockedByField)
            {
                return center.x;
            }

            var startX = onLine ? center.x : Mathf.Clamp(center.x, minX, maxX);

            for (var x = startX; x >= minX; x -= step)
            {
                if (Ok(x)) return x;
            }

            for (var x = startX; x <= maxX; x += step)
            {
                if (Ok(x)) return x;
            }

            Debug.LogWarning(
                "[SpawnSelect] Could not find an X clear of the HUB/BUMP while still overlapping the starting line; leaving X as-is.");
            return center.x;
        }

        /// <summary>
        /// Saves the resolved spawn to disk only - does NOT touch any live transform. The caller is
        /// expected to destroy and re-instantiate the robot so it's created directly at this position
        /// (see the sameAlliance branch in StartMatch): teleporting an already-instantiated robot via
        /// transform.position leaves articulated sub-assemblies (intake/hopper/climber - each with
        /// their own independently-simulated Rigidbody+ConfigurableJoint) behind at the old position,
        /// which then violently snaps back next physics step. Instantiate() doesn't have this problem
        /// since it places the whole hierarchy correctly at creation, before anything has simulated.
        /// </summary>
        private void SaveResolvedSpawn(Vector3 pos, float yaw, PlayerSettings settings, Alliance alliance)
        {
            var rotation = Quaternion.Euler(0f, yaw, 0f);
            var worldSpawn = new Spawn { position = pos, rotation = rotation };
            // Saved spawnpoints are stored blue-relative; undo the flip before persisting for Red.
            var toSave = alliance == Alliance.Red ? FlipSpawn(worldSpawn) : worldSpawn;
            settings.SaveSpawnpoint(gameYear, toSave);
        }

        /// <summary>
        /// World-space AABB covering the robot's fixed chassis footprint (bumpers/frame/wheels) -
        /// deliberately excludes colliders belonging to articulated sub-assemblies (intakes,
        /// hoppers, climbers etc., each with their own Rigidbody+joint), since those can be
        /// extended/drooping at spawn and would balloon the bounds far past the real footprint.
        /// A collider's attachedRigidbody is the nearest Rigidbody up its parent chain, so
        /// filtering to attachedRigidbody == the robot's own root Rigidbody keeps only colliders
        /// that move rigidly with the chassis.
        /// </summary>
        private static Bounds ComputeWorldBounds(GameObject go)
        {
            var rootBody = go.GetComponent<Rigidbody>();
            var allColliders = go.GetComponentsInChildren<Collider>();
            var colliders = allColliders
                .Where(c => !c.isTrigger && (rootBody == null || c.attachedRigidbody == rootBody)).ToArray();

            if (colliders.Length == 0)
            {
                colliders = allColliders.Where(c => !c.isTrigger).ToArray();
            }

            if (colliders.Length == 0)
            {
                colliders = allColliders;
            }

            if (colliders.Length == 0)
            {
                return new Bounds(go.transform.position, Vector3.one);
            }

            var bounds = colliders[0].bounds;
            for (var i = 1; i < colliders.Length; i++)
            {
                bounds.Encapsulate(colliders[i].bounds);
            }

            return bounds;
        }

        private RobotMetadataSO ResolveRobotForSettings(PlayerSettings settings, Alliance alliance)
        {
            if (!string.IsNullOrEmpty(settings.robotGuid))
            {
                var robot = RobotLoader.Instance.LoadedRobots.FirstOrDefault(candidate =>
                    candidate.GetGuid() == settings.robotGuid);
                if (robot)
                {
                    return robot;
                }
            }

            if (MatchRuntimeService.Instance && MatchRuntimeService.Instance.CurrentMatchData != null)
            {
                var runtimeRobot = MatchRuntimeService.Instance.CurrentMatchData.GetSelectedRobot(alliance);
                if (runtimeRobot)
                {
                    return runtimeRobot;
                }
            }

            return RobotLoader.Instance.LoadedRobots.FirstOrDefault();
        }

        /// <summary>
        /// Applies the camera settings to the rigs in this scene, once the match has set them up. Done
        /// from one place after the spawn rather than inside each camera mode branch, so it covers every
        /// rig whichever mode the players picked - and so the rigs that were not turned on carry the
        /// same values if a reset brings them in later.
        /// </summary>
        private void ApplyCameraPreferences()
        {
            var settings = SettingsService.Instance != null ? SettingsService.Instance.AppSettings : new AppSettings();
            var fieldOfView = settings.FieldOfView;

            foreach (var rig in new BaseVCamScript[]
                     {
                         blueThirdPersonCam, blueFirstPersonCam, blueDriverStationCam, multiplayerBlueDriverStationCam,
                         redThirdPersonCam, redFirstPersonCam, redDriverStationCam, multiplayerRedDriverStationCam,
                     })
            {
                if (rig != null)
                {
                    rig.SetFieldOfView(fieldOfView);
                }
            }

            foreach (var rig in new[] { blueThirdPersonCam, redThirdPersonCam })
            {
                if (rig != null)
                {
                    rig.SetOffset(settings.ThirdPersonDistance, settings.ThirdPersonHeight);
                }
            }

            foreach (var rig in new[] { blueFirstPersonCam, redFirstPersonCam })
            {
                if (rig != null)
                {
                    rig.SetOffset(settings.FirstPersonDistance, settings.FirstPersonHeight);
                }
            }

            // One driver, one height: the settings page has a single slider for it, so every station the
            // match might look through gets the same one rather than half of them keeping the old height.
            var driverHeight = MatchManager.Instance != null
                ? MatchManager.Instance.GetOrCreatePlayerSettings(0).driverHeightInches
                : PlayerSettings.DefaultDriverHeightInches;

            // Each station starts its driver where they last stood in this game. The main stations of the
            // two alliances share a spot, measured from each station so it mirrors; the second ones share another.
            foreach (var (station, slot) in new[]
                     {
                         (blueDriverStationCam, 0), (multiplayerBlueDriverStationCam, 1),
                         (redDriverStationCam, 0), (multiplayerRedDriverStationCam, 1),
                     })
            {
                if (station != null)
                {
                    station.SetDriverHeight(driverHeight);
                    station.PlaceDriver($"{gameYear}/{slot}");
                }
            }

            // Which robot each station leans in to look at. The station's own, which in the static view
            // is not what the camera is pointed at, so it cannot be read off the camera's target.
            SetLeanSubject(blueDriverStationCam, BlueSpawnedRobots, 0);
            SetLeanSubject(multiplayerBlueDriverStationCam, BlueSpawnedRobots, 1);
            SetLeanSubject(redDriverStationCam, RedSpawnedRobots, 0);
            SetLeanSubject(multiplayerRedDriverStationCam, RedSpawnedRobots, 1);
        }

        /// <summary>
        /// Points a driver station at the robot it belongs to. The second station on an alliance is the
        /// one a two player match on a single alliance uses, and falls back to the first robot when the
        /// match only has one.
        /// </summary>
        private static void SetLeanSubject(DriverStationVCam station, GameObject[] robots, int index)
        {
            if (station == null || robots == null || robots.Length == 0)
            {
                return;
            }

            var robot = robots[Mathf.Min(index, robots.Length - 1)];
            if (robot != null)
            {
                station.SetLeanSubject(robot.transform);
            }
        }

        private void RunPostSpawnProcessors()
        {
            var processors = FindObjectsByType<MonoBehaviour>(FindObjectsSortMode.None).OfType<IRobotSpawnHandler>();

            foreach (IRobotSpawnHandler processor in processors)
            {
                processor.HandleSpawnedRobots(_spawnedRobots);
            }
        }

        private void SpawnRobot(int i, RobotMetadataSO robot, Alliance alliance,
            CameraMode cameraMode, PlayerSettings playerSettings, int? variantOverride = null)
        {
            var variantIndex = variantOverride ?? playerSettings?.robotVariantIndex ?? 0;
            if (SpawnDebugLog.Enabled)
                print(
                    $"[SpawnDebug] SpawnRobot: index={i} alliance={alliance} robot='{robot?.TeamName}' guid='{playerSettings?.robotGuid}' variant={variantIndex}");

            if (robot.GameYear != gameYear || robot.GameType != gameType)
            {
                Debug.LogWarning("[SpawnSelect] Robot selected from wrong game.");
                BaseGameManager.Instance.wasCheated = true;
                return;
            }

            var robotPrefab = robot.GetRobotPrefabForVariant(variantIndex);
            var preloadGamePiece = robot.GetPreloadGamePieceForVariant(variantIndex);

            int playerIndex = (playerSettings != null && MatchManager.Instance?.MatchSettings?.playerSettings != null)
                ? MatchManager.Instance.MatchSettings.playerSettings.IndexOf(playerSettings)
                : -1;

#if UNITY_EDITOR
            var spawnSettings = playerSettings;
            if (_editorRobotOverride && robot == _editorRobotOverride)
                spawnSettings = EditorCreateSpawnSettings(playerSettings, robot, variantIndex);
            Spawn spawn = GetSpawn(spawnSettings, i, robotPrefab, spawnSettings == playerSettings);
#else
            Spawn spawn = GetSpawn(playerSettings, i, robotPrefab);
#endif

            if (alliance == Alliance.Blue)
            {
                BlueSpawnedRobots[i] =
                    Instantiate(robotPrefab, spawn.position, spawn.rotation);
                BlueSpawnedRobots[i].transform.parent = transform;

                BlueRobotsModded[i] = robot.IsModded;

                var robotBase = BlueSpawnedRobots[i].GetComponent<RobotBase>();

                if (!robotBase)
                {
                    BlueSpawnedRobots[i].AddComponent<EmptyRobotBase>();
                    robotBase = BlueSpawnedRobots[i].GetComponent<RobotBase>();
                }

                robotBase.TeamNumber = robot.TeamNumber;
                robotBase.PlayerIndex = playerIndex;
                robotBase.SetAlliance(alliance);
                robotBase.PreloadGamePiece = preloadGamePiece;

                if (playerSettings != null)
                {
                    robotBase.ControllerRumbleStrength = playerSettings.controllerRumble;
                    robotBase.ControllerRumbleEnabled = !Mathf.Approximately(playerSettings.controllerRumble, 0f);
                    robotBase.PerspectiveAutoAlign = playerSettings.perspectiveAutoAlign;
                    robotBase.SetCoopDevice(playerSettings.device);
                    robotBase.SetBindingProfile(playerSettings.bindingProfile);
                }

                robotBase.IsFieldCentric = cameraMode != CameraMode.FirstPerson;

                robotBase.ThirdPersonCam = cameraMode == CameraMode.ThirdPerson
                    ? i == 0 ? blueThirdPersonCam : redThirdPersonCam
                    : null;
                robotBase.FirstPersonCam = cameraMode == CameraMode.FirstPerson
                    ? i == 0 ? blueFirstPersonCam : redFirstPersonCam
                    : null;
                robotBase.DriverStationCam =
                    cameraMode is CameraMode.DriverStationDynamic or CameraMode.DriverStationStatic
                        ? i == 0 ? blueDriverStationCam : multiplayerBlueDriverStationCam
                        : null;

                // TODO: Reimplement this
                // Use ?. to safely check gameMode even if MatchSettings is null
                if (MatchManager.Instance?.MatchSettings?.gameMode != GameMode.Singleplayer)
                {
                    robotBase.useVanity = false;
                }
                else
                {
                    // Ensure playerSettings isn't null before accessing useVanity
                    robotBase.useVanity = playerSettings != null && playerSettings.useVanity;
                }

                _spawnedRobots.Add(robotBase);
            }
            else
            {
                RedSpawnedRobots[i] =
                    Instantiate(robotPrefab, spawn.position, spawn.rotation);
                RedSpawnedRobots[i].transform.parent = transform;

                RedRobotsModded[i] = robot.IsModded;

                var robotBase = RedSpawnedRobots[i].GetComponent<RobotBase>();

                if (!robotBase)
                {
                    RedSpawnedRobots[i].AddComponent<EmptyRobotBase>();
                    robotBase = RedSpawnedRobots[i].GetComponent<RobotBase>();
                }

                robotBase.TeamNumber = robot.TeamNumber;
                robotBase.PlayerIndex = playerIndex;
                robotBase.SetAlliance(alliance);
                robotBase.PreloadGamePiece = preloadGamePiece;

                if (playerSettings != null)
                {
                    robotBase.ControllerRumbleStrength = playerSettings.controllerRumble;
                    robotBase.ControllerRumbleEnabled = !Mathf.Approximately(playerSettings.controllerRumble, 0f);
                    robotBase.PerspectiveAutoAlign = playerSettings.perspectiveAutoAlign;
                    robotBase.SetCoopDevice(playerSettings.device);
                    robotBase.SetBindingProfile(playerSettings.bindingProfile);
                }

                robotBase.IsFieldCentric = cameraMode != CameraMode.FirstPerson;

                robotBase.ThirdPersonCam = cameraMode == CameraMode.ThirdPerson
                    ? i == 0 ? redThirdPersonCam : blueThirdPersonCam
                    : null;
                robotBase.FirstPersonCam = cameraMode == CameraMode.FirstPerson
                    ? i == 0
                        ? redFirstPersonCam
                        : blueFirstPersonCam
                    : null;
                robotBase.DriverStationCam =
                    cameraMode is CameraMode.DriverStationStatic or CameraMode.DriverStationDynamic
                        ? i == 0 ? redDriverStationCam : multiplayerRedDriverStationCam
                        : null;

                // TODO: Reimplement this
                if (MatchManager.Instance.MatchSettings.gameMode != GameMode.Singleplayer)
                {
                    robotBase.useVanity = false;
                }
                else
                {
                    robotBase.useVanity = playerSettings.useVanity;
                }

                _spawnedRobots.Add(robotBase);
            }

            // listener managed by scene default - stays enabled
        }

        private void ConfigureSingleplayerCameras(CameraMode cameraMode, Alliance alliance)
        {
            blueMainCamera.gameObject.SetActive(alliance == Alliance.Blue);
            redMainCamera.gameObject.SetActive(alliance == Alliance.Red);

            switch (cameraMode)
            {
                case CameraMode.ThirdPerson: // Third Person Camera
                    blueThirdPersonCam.gameObject.SetActive(alliance == Alliance.Blue);
                    redThirdPersonCam.gameObject.SetActive(alliance == Alliance.Red);
                    if (alliance == Alliance.Blue)
                    {
                        blueThirdPersonCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    }
                    else
                    {
                        redThirdPersonCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    }

                    break;
                case CameraMode.FirstPerson: // First Person Camera
                    blueFirstPersonCam.gameObject.SetActive(alliance == Alliance.Blue);
                    redFirstPersonCam.gameObject.SetActive(alliance == Alliance.Red);
                    if (alliance == Alliance.Blue)
                    {
                        blueFirstPersonCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    }
                    else
                    {
                        redFirstPersonCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    }

                    break;
                case CameraMode.DriverStationStatic: // Driver Station Camera
                    blueDriverStationCam.gameObject.SetActive(alliance == Alliance.Blue);
                    redDriverStationCam.gameObject.SetActive(alliance == Alliance.Red);
                    if (alliance == Alliance.Blue)
                    {
                        blueDriverStationCam.SetCameraTarget(blueFocusPoint);
                    }
                    else
                    {
                        redDriverStationCam.SetCameraTarget(redFocusPoint);
                    }

                    break;
                case CameraMode.DriverStationDynamic: // Driver Station Dynamic Camera
                    blueDriverStationCam.gameObject.SetActive(alliance == Alliance.Blue);
                    redDriverStationCam.gameObject.SetActive(alliance == Alliance.Red);
                    if (alliance == Alliance.Blue)
                    {
                        blueDriverStationCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    }
                    else
                    {
                        redDriverStationCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    }

                    break;
                default:
                    Debug.LogError("Invalid camera mode selected.");
                    break;
            }
        }

        private void ConfigureMultiplayer1V1Cameras(CameraMode blueCameraMode, CameraMode redCameraMode)
        {
            blueMainCamera.gameObject.SetActive(true);
            redMainCamera.gameObject.SetActive(true);

            blueMainCamera.SetSplitScreen(Alliance.Blue);
            redMainCamera.SetSplitScreen(Alliance.Red);

            switch (blueCameraMode)
            {
                case CameraMode.ThirdPerson: // Third Person Camera
                    blueThirdPersonCam.gameObject.SetActive(true);
                    blueThirdPersonCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    break;
                case CameraMode.FirstPerson: // First Person Camera
                    blueFirstPersonCam.gameObject.SetActive(true);
                    blueFirstPersonCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    break;
                case CameraMode.DriverStationDynamic: // Driver Station Camera
                    blueDriverStationCam.gameObject.SetActive(true);
                    blueDriverStationCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    break;
                case CameraMode.DriverStationStatic: // Driver Station Camera
                    blueDriverStationCam.gameObject.SetActive(true);
                    blueDriverStationCam.SetCameraTarget(blueFocusPoint);
                    break;
                default:
                    Debug.LogError("Invalid camera mode selected.");
                    break;
            }

            switch (redCameraMode)
            {
                case CameraMode.ThirdPerson: // Third Person Camera
                    redThirdPersonCam.gameObject.SetActive(true);
                    redThirdPersonCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    break;
                case CameraMode.FirstPerson: // First Person Camera
                    redFirstPersonCam.gameObject.SetActive(true);
                    redFirstPersonCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    break;
                case CameraMode.DriverStationDynamic: // Driver Station Camera
                    redDriverStationCam.gameObject.SetActive(true);
                    redDriverStationCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    break;
                case CameraMode.DriverStationStatic:
                    redDriverStationCam.gameObject.SetActive(true);
                    redDriverStationCam.SetCameraTarget(redFocusPoint);
                    break;
                default:
                    Debug.LogError("Invalid camera mode selected.");
                    break;
            }
        }

        private void ConfigureMultiplayer2V0Cameras(CameraMode blueCameraMode, CameraMode redCameraMode,
            Alliance alliance)
        {
            blueMainCamera.gameObject.SetActive(true);
            redMainCamera.gameObject.SetActive(true);

            blueMainCamera.SetSplitScreen(Alliance.Blue);
            redMainCamera.SetSplitScreen(Alliance.Red);

            switch (blueCameraMode)
            {
                case CameraMode.ThirdPerson:
                    blueThirdPersonCam.gameObject.SetActive(true);
                    blueThirdPersonCam.SetCameraTarget(alliance == Alliance.Blue
                        ? BlueSpawnedRobots[0].transform
                        : RedSpawnedRobots[1].transform);
                    if (alliance == Alliance.Red)
                    {
                        // preserve any runtime 180deg flip when setting base yaw
                        if (blueThirdPersonCam)
                        {
                            const float desiredYaw = 90f;
                            var currentYaw = blueThirdPersonCam.transform.eulerAngles.y;
                            var delta = Mathf.DeltaAngle(currentYaw, desiredYaw);
                            var applyYaw = Mathf.Abs(delta) > 90f ? desiredYaw + 180f : desiredYaw;
                            blueThirdPersonCam.transform.eulerAngles = new Vector3(
                                blueThirdPersonCam.transform.eulerAngles.x, applyYaw, 0);
                        }
                    }

                    break;
                case CameraMode.FirstPerson:
                    blueFirstPersonCam.gameObject.SetActive(true);
                    blueFirstPersonCam.SetCameraTarget(alliance == Alliance.Blue
                        ? BlueSpawnedRobots[0].transform
                        : RedSpawnedRobots[1].transform);
                    break;
                case CameraMode.DriverStationDynamic:
                    if (alliance == Alliance.Blue)
                    {
                        blueDriverStationCam.gameObject.SetActive(true);
                        blueDriverStationCam.SetCameraTarget(BlueSpawnedRobots[0].transform);
                    }
                    else
                    {
                        multiplayerRedDriverStationCam.gameObject.SetActive(true);
                        multiplayerRedDriverStationCam.SetCameraTarget(RedSpawnedRobots[1].transform);
                    }

                    break;
                case CameraMode.DriverStationStatic:
                    if (alliance == Alliance.Blue)
                    {
                        blueDriverStationCam.gameObject.SetActive(true);
                        blueDriverStationCam.SetCameraTarget(blueFocusPoint);
                    }
                    else
                    {
                        multiplayerRedDriverStationCam.gameObject.SetActive(true);
                        multiplayerRedDriverStationCam.SetCameraTarget(redFocusPoint);
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(blueCameraMode), blueCameraMode, null);
            }

            switch (redCameraMode)
            {
                case CameraMode.ThirdPerson:
                    redThirdPersonCam.gameObject.SetActive(true);
                    redThirdPersonCam.SetCameraTarget(alliance == Alliance.Red
                        ? RedSpawnedRobots[0].transform
                        : BlueSpawnedRobots[1].transform);
                    if (alliance == Alliance.Blue)
                    {
                        // preserve any runtime 180deg flip when setting base yaw
                        if (redThirdPersonCam)
                        {
                            const float desiredYaw = -90f;
                            var currentYaw = redThirdPersonCam.transform.eulerAngles.y;
                            var delta = Mathf.DeltaAngle(currentYaw, desiredYaw);
                            var applyYaw = Mathf.Abs(delta) > 90f ? desiredYaw + 180f : desiredYaw;
                            redThirdPersonCam.transform.eulerAngles = new Vector3(
                                redThirdPersonCam.transform.eulerAngles.x, applyYaw, 0);
                        }
                    }

                    break;
                case CameraMode.FirstPerson:
                    redFirstPersonCam.gameObject.SetActive(true);
                    redFirstPersonCam.SetCameraTarget(alliance == Alliance.Red
                        ? RedSpawnedRobots[0].transform
                        : BlueSpawnedRobots[1].transform);
                    break;
                case CameraMode.DriverStationDynamic:
                    if (alliance == Alliance.Red)
                    {
                        redDriverStationCam.gameObject.SetActive(true);
                        redDriverStationCam.SetCameraTarget(RedSpawnedRobots[0].transform);
                    }
                    else
                    {
                        multiplayerBlueDriverStationCam.gameObject.SetActive(true);
                        multiplayerBlueDriverStationCam.SetCameraTarget(BlueSpawnedRobots[1].transform);
                    }

                    break;
                case CameraMode.DriverStationStatic:
                    if (alliance == Alliance.Red)
                    {
                        redDriverStationCam.gameObject.SetActive(true);
                        redDriverStationCam.SetCameraTarget(redFocusPoint);
                    }
                    else
                    {
                        multiplayerBlueDriverStationCam.gameObject.SetActive(true);
                        multiplayerBlueDriverStationCam.SetCameraTarget(blueFocusPoint);
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(redCameraMode), redCameraMode, null);
            }
        }
    }
}
