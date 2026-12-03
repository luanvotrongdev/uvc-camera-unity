using System;
using System.Runtime.InteropServices;
using Lulu.UvcCamera.Native;
using UnityEngine;

namespace Lulu.UvcCamera
{
    public enum UvcLogLevel { Debug = 0, Info = 1, Warning = 2, Error = 3 }

    /// <summary>
    /// Routes the DLL's log lines to the Unity console. Installed by the first
    /// <see cref="UvcCameraManager"/>; removed before a domain reload and on quit.
    /// The DLL calls back on its own and Media Foundation threads, never while it holds a
    /// lock; Debug.Log is safe from any thread.
    /// </summary>
    public static class UvcLog
    {
        /// <summary>Lines below this level are ignored. Device refreshes are Debug.</summary>
        public static UvcLogLevel MinimumLevel { get; set; } = UvcLogLevel.Info;

        // Kept in a static field for the life of the domain: the DLL holds a raw function
        // pointer to it, so it must never be collected while installed.
        private static readonly UvcLogFn s_callback = OnNativeLog;
        private static bool s_installed;

        public static bool IsInstalled => s_installed;

        public static void Install()
        {
            if (s_installed) return;
            UvcNative.UvcCam_SetLogCallback(s_callback);
            s_installed = true;
            Application.quitting += Uninstall;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Uninstall;
#endif
        }

        /// <summary>
        /// Clears the native callback. Returns only once no native thread is still inside
        /// it (guaranteed by UvcCam_SetLogCallback), so the domain may then unload.
        /// </summary>
        public static void Uninstall()
        {
            if (!s_installed) return;
            UvcNative.UvcCam_SetLogCallback(null);
            s_installed = false;
            Application.quitting -= Uninstall;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Uninstall;
#endif
        }

        [AOT.MonoPInvokeCallback(typeof(UvcLogFn))]
        private static void OnNativeLog(int level, ulong handle, IntPtr utf8Message)
        {
            // An exception must never unwind into the native caller.
            try
            {
                if (level < (int)MinimumLevel) return;
                string message = utf8Message == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(utf8Message);
                string line = handle == 0 ? $"[UvcCamera] {message}" : $"[UvcCamera h={handle:x}] {message}";
                switch ((UvcLogLevel)level)
                {
                    case UvcLogLevel.Error: Debug.LogError(line); break;
                    case UvcLogLevel.Warning: Debug.LogWarning(line); break;
                    default: Debug.Log(line); break;
                }
            }
            catch
            {
                // Nothing safe to do here: logging the failure could fail the same way.
            }
        }
    }
}
