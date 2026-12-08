using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Toaba
{
    internal static class Disk
    {
        /// <summary>The bytes free where <paramref name="folder"/> is, or null when the platform doesn't say.</summary>
        public static long? FreeSpace(string folder)
        {
            try
            {
#if !UNITY_EDITOR && UNITY_ANDROID
                using var stat = new AndroidJavaObject("android.os.StatFs", folder);
                return stat.Call<long>("getAvailableBytes");
#elif !UNITY_EDITOR && UNITY_IOS
                var free = ToabaFreeSpace(folder);
                return free < 0 ? (long?)null : free;
#elif UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
                return GetDiskFreeSpaceEx(folder, out var free, out _, out _) ? (long?)free : null;
#else
                // IL2CPP doesn't support DriveInfo, so there the answer is null.
                return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace;
#endif
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Whether a write failed because the disk is full.</summary>
        public static bool IsFull(Exception error)
        {
            const int DiskFull = 112, HandleDiskFull = 39; // Windows error codes, which Mono reports too
            var code = error.HResult & 0xFFFF;
            return error is IOException && (code == DiskFull || code == HandleDiskFull);
        }

#if !UNITY_EDITOR && UNITY_IOS
        [DllImport("__Internal")]
        static extern long ToabaFreeSpace(string path);
#elif UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GetDiskFreeSpaceEx(string folder, out long free, out long total, out long totalFree);
#endif
    }
}
