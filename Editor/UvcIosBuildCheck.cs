#if UNITY_IOS
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Lulu.UvcCamera.Editor
{
    /// <summary>
    /// iOS kills an app that touches the camera without NSCameraUsageDescription; the native
    /// library refuses to open the camera instead. Say so at build time.
    /// </summary>
    internal sealed class UvcIosBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS) return;
            if (!string.IsNullOrWhiteSpace(PlayerSettings.iOS.cameraUsageDescription)) return;
            Debug.LogWarning("[UvcCamera] Player Settings > iOS > Camera Usage Description is empty. Unless another " +
                             "build step adds NSCameraUsageDescription to Info.plist, the camera cannot be opened.");
        }
    }
}
#endif
