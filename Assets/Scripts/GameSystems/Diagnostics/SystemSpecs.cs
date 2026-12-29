using System;
using System.Text;
using GameSystems.Modding;
using UnityEngine;

namespace GameSystems.Diagnostics
{
    /// <summary>
    /// Writes the machine and display a player is running on to the log once at startup, so a bug report's
    /// Player.log answers the usual follow-up questions by itself. Lines are tagged [Specs].
    /// </summary>
    public static class SystemSpecs
    {
        private const double Gigabyte = 1024d * 1024d * 1024d;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Log()
        {
            try
            {
                Debug.Log(Describe());
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Specs] Could not describe this machine: {e.Message}");
            }
        }

        private static string Describe()
        {
            var deck = Environment.GetEnvironmentVariable("SteamDeck") == "1";
            var memory = $"{SystemInfo.systemMemorySize / 1024f:F1} GB";
            if (SystemResources.TryGetAvailableMemoryBytes(out var freeMemory)) memory += $", {freeMemory / Gigabyte:F1} GB free";
            var disk = SystemResources.TryGetFreeDiskBytes(Application.persistentDataPath, out var freeDisk)
                ? $"{freeDisk / Gigabyte:F0} GB free on the save drive"
                : "unknown";
            var monitor = Screen.currentResolution;

            var text = new StringBuilder();
            text.AppendLine($"[Specs] MoSim {Application.version} (Unity {Application.unityVersion}, {Application.platform})");
            text.AppendLine($"  OS: {SystemInfo.operatingSystem}{(deck ? " (Steam Deck)" : "")}, language {Application.systemLanguage}");
            text.AppendLine($"  CPU: {SystemInfo.processorType}, {SystemInfo.processorCount} threads at {SystemInfo.processorFrequency} MHz");
            text.AppendLine($"  Memory: {memory}");
            text.AppendLine($"  GPU: {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceVendor}), " +
                            $"{SystemInfo.graphicsMemorySize} MB, {SystemInfo.graphicsDeviceVersion}");
            text.AppendLine($"  Display: {monitor.width}x{monitor.height} at {monitor.refreshRateRatio.value:F0} Hz, " +
                            $"game {Screen.width}x{Screen.height} {Screen.fullScreenMode}, {Display.displays.Length} display(s)");
            text.AppendLine($"  Quality: {QualitySettings.names[QualitySettings.GetQualityLevel()]}, vsync {QualitySettings.vSyncCount}, " +
                            $"frame cap {Application.targetFrameRate}");
            text.Append($"  Disk: {disk}");
            if (SystemInfo.batteryStatus == BatteryStatus.Discharging)
            {
                text.Append($"\n  Power: on battery ({SystemInfo.batteryLevel:P0})");
            }

            return text.ToString();
        }
    }
}
