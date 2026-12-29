using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Steamworks;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;

namespace Steam
{
    /// <summary>
    /// Lets the game see controllers that go through Steam Input. Steam only turns those into a
    /// device Unity understands on Windows (an emulated XInput pad); on Linux and the Steam Deck
    /// Unity sees a plain joystick, and on macOS nothing. Here each Steam Input controller is read
    /// through the Steam API (actions in StreamingAssets/SteamInput) and mirrored onto an Input
    /// System Gamepad, so gamepad binds, rebinding and the split-screen device list just work.
    ///
    /// Windows keeps Steam's emulated pad, which already works, unless the game is started with
    /// -steaminput. Any failure (Steam not running, a missing manifest, a Facepunch change) leaves
    /// input exactly as it was without the bridge.
    /// </summary>
    public class SteamInputBridge : MonoBehaviour
    {
        private const string ActionSet = "gamepad";
        private const string ManifestFile = "SteamInput/game_actions.vdf";
        private const string ForceArgument = "-steaminput";
        private const string DeviceInterface = "SteamInput";

        private static readonly (string action, GamepadButton button)[] Buttons =
        {
            ("button_south", GamepadButton.South),
            ("button_east", GamepadButton.East),
            ("button_west", GamepadButton.West),
            ("button_north", GamepadButton.North),
            ("left_shoulder", GamepadButton.LeftShoulder),
            ("right_shoulder", GamepadButton.RightShoulder),
            ("left_stick_press", GamepadButton.LeftStick),
            ("right_stick_press", GamepadButton.RightStick),
            ("start", GamepadButton.Start),
            ("select", GamepadButton.Select),
            ("dpad_up", GamepadButton.DpadUp),
            ("dpad_down", GamepadButton.DpadDown),
            ("dpad_left", GamepadButton.DpadLeft),
            ("dpad_right", GamepadButton.DpadRight),
        };

        private static bool _attempted;
        private static SteamInputBridge _instance;

        private readonly Dictionary<ulong, (Gamepad pad, GamepadState last)> _pads = new();
        private readonly HashSet<ulong> _connected = new();

        /// <summary>True while Steam Input controllers are being mirrored as gamepads.</summary>
        public static bool IsActive => _instance != null;

        /// <summary>
        /// Starts the bridge once Steam is up. Safe to call repeatedly; only the first call after
        /// Steam initializes does anything.
        /// </summary>
        public static void TryStart()
        {
            if (_attempted || !SteamClient.IsValid)
            {
                return;
            }

            _attempted = true;
            if (!WantedOnThisPlatform() || !InitializeSteamInput())
            {
                return;
            }

            InputSystem.RegisterLayoutMatcher<Gamepad>(new InputDeviceMatcher().WithInterface(DeviceInterface));
            var host = new GameObject(nameof(SteamInputBridge));
            DontDestroyOnLoad(host);
            _instance = host.AddComponent<SteamInputBridge>();
        }

        private static bool WantedOnThisPlatform() =>
            Application.platform is not (RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor)
            || Environment.GetCommandLineArgs().Contains(ForceArgument, StringComparer.OrdinalIgnoreCase);

        // Facepunch keeps ISteamInput's Init and manifest call internal, so they are reached by reflection.
        private static bool InitializeSteamInput()
        {
            try
            {
                var manifest = Path.Combine(Application.streamingAssetsPath, ManifestFile);
                if (!File.Exists(manifest))
                {
                    Debug.LogWarning($"[SteamInput] No action manifest at {manifest}; leaving controllers to Steam.");
                    return false;
                }

                const BindingFlags anyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                var steamInput = typeof(SteamInput)
                    .GetProperty("Internal", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                var init = steamInput?.GetType().GetMethod("Init", anyInstance);
                var setManifest = steamInput?.GetType().GetMethod("SetInputActionManifestFilePath", anyInstance);
                if (init == null || setManifest == null)
                {
                    Debug.LogWarning("[SteamInput] This Facepunch.Steamworks has no way to start Steam Input.");
                    return false;
                }

                // true: RunFrame is called from Update, on the main thread, rather than by the callback thread.
                if (!(bool)init.Invoke(steamInput, new object[] { true })
                    || !(bool)setManifest.Invoke(steamInput, new object[] { manifest }))
                {
                    Debug.LogWarning("[SteamInput] Steam refused to start Steam Input.");
                    return false;
                }

                Debug.Log("[SteamInput] Reading Steam Input controllers.");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SteamInput] Could not start; leaving controllers to Steam. {e.Message}");
                return false;
            }
        }

        private void Update()
        {
            if (!SteamClient.IsValid)
            {
                Destroy(gameObject);
                return;
            }

            try
            {
                SteamInput.RunFrame();
                _connected.Clear();
                foreach (var connected in SteamInput.Controllers)
                {
                    var controller = connected; // a struct; the action set is set through a copy
                    _connected.Add(controller.Id);
                    controller.ActionSet = ActionSet;

                    var pad = _pads.TryGetValue(controller.Id, out var known) ? known.pad : Add(controller);
                    var state = Read(controller);
                    if (pad != known.pad || !state.Equals(known.last))
                    {
                        InputSystem.QueueStateEvent(pad, state);
                    }

                    _pads[controller.Id] = (pad, state);
                }

                foreach (var id in _pads.Keys.Where(id => !_connected.Contains(id)).ToList())
                {
                    InputSystem.RemoveDevice(_pads[id].pad);
                    _pads.Remove(id);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[SteamInput] Stopped reading Steam Input controllers. {e.Message}");
                Destroy(gameObject);
            }
        }

        private void OnDestroy()
        {
            foreach (var (pad, _) in _pads.Values.Where(entry => entry.pad.added))
            {
                InputSystem.RemoveDevice(pad);
            }

            _pads.Clear();
            if (_instance == this)
            {
                _instance = null;
            }
        }

        private static Gamepad Add(Controller controller)
        {
            var description = new InputDeviceDescription
            {
                interfaceName = DeviceInterface,
                product = DisplayName(controller.InputType),
                serial = controller.Id.ToString(),
            };
            return (Gamepad)InputSystem.AddDevice(description);
        }

        private static GamepadState Read(Controller controller)
        {
            var state = new GamepadState
            {
                leftStick = Stick(controller.GetAnalogState("left_stick")),
                rightStick = Stick(controller.GetAnalogState("right_stick")),
                leftTrigger = controller.GetAnalogState("left_trigger").X,
                rightTrigger = controller.GetAnalogState("right_trigger").X,
            };

            foreach (var (action, button) in Buttons)
            {
                if (controller.GetDigitalState(action).Pressed)
                {
                    state = state.WithButton(button);
                }
            }

            return state;
        }

        private static Vector2 Stick(AnalogState analog) => new(analog.X, analog.Y);

        private static string DisplayName(InputType type) => type switch
        {
            InputType.SteamDeckController => "Steam Deck",
            InputType.SteamController => "Steam Controller",
            InputType.XBox360Controller => "Xbox 360 Controller",
            InputType.XBoxOneController => "Xbox Controller",
            InputType.PS3Controller => "PS3 Controller",
            InputType.PS4Controller => "PS4 Controller",
            InputType.PS5Controller => "PS5 Controller",
            InputType.SwitchProController => "Switch Pro Controller",
            InputType.SwitchJoyConPair => "Joy-Con Pair",
            InputType.SwitchJoyConSingle => "Joy-Con",
            _ => "Steam Input Controller",
        };
    }
}
