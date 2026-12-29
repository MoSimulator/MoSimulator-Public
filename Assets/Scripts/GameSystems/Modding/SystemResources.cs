using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace GameSystems.Modding
{
    /// <summary>
    /// Free disk space and free memory, where the platform will say. Each returns false when it cannot
    /// tell, and callers then carry on as if there were plenty.
    /// </summary>
    public static class SystemResources
    {
        /// <summary>Space free to this user on the disk holding <paramref name="path"/>.</summary>
        public static bool TryGetFreeDiskBytes(string path, out long bytes)
        {
            bytes = 0;
            try
            {
                var full = Path.GetFullPath(path);
                var comparison = Application.platform is RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsEditor
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                // The drive (or, off Windows, the mount point) with the longest root containing the path.
                DriveInfo holder = null;
                foreach (var drive in DriveInfo.GetDrives())
                {
                    var root = drive.RootDirectory.FullName;
                    if (full.StartsWith(root, comparison) &&
                        (holder == null || root.Length > holder.RootDirectory.FullName.Length) && drive.IsReady)
                    {
                        holder = drive;
                    }
                }

                if (holder == null)
                {
                    return false;
                }

                bytes = holder.AvailableFreeSpace;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Memory the system could hand out now without paging, roughly.</summary>
        public static bool TryGetAvailableMemoryBytes(out long bytes)
        {
            bytes = 0;
            try
            {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                var status = new MemoryStatusEx { length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
                if (!GlobalMemoryStatusEx(ref status))
                {
                    return false;
                }

                bytes = (long)status.availPhys;
                return true;
#elif UNITY_STANDALONE_LINUX || UNITY_EDITOR_LINUX
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    {
                        var kilobytes = long.Parse(line.Substring("MemAvailable:".Length).Trim().Split(' ')[0]);
                        bytes = kilobytes * 1024;
                        return true;
                    }
                }

                return false;
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
                // The share of memory macOS counts as available, which its memory pressure is built on.
                var level = 0;
                var size = (UIntPtr)sizeof(int);
                if (sysctlbyname("kern.memorystatus_level", ref level, ref size, IntPtr.Zero, UIntPtr.Zero) != 0 ||
                    level <= 0 || level > 100)
                {
                    return false;
                }

                bytes = SystemInfo.systemMemorySize * 1024L * 1024L * level / 100;
                return true;
#else
                return false;
#endif
            }
            catch (Exception)
            {
                return false;
            }
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryStatusEx
        {
            public uint length;
            public uint memoryLoad;
            public ulong totalPhys;
            public ulong availPhys;
            public ulong totalPageFile;
            public ulong availPageFile;
            public ulong totalVirtual;
            public ulong availVirtual;
            public ulong availExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        [DllImport("/usr/lib/libSystem.dylib")]
        private static extern int sysctlbyname(string name, ref int value, ref UIntPtr size, IntPtr newValue,
            UIntPtr newSize);
#endif
    }
}
