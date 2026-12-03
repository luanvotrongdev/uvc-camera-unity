#if UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.iOS.Xcode;

namespace Lulu.UvcCamera.Samples.GolfSwing.Editor
{
    /// <summary>
    /// iOS builds of a project with this sample: saved swings show up in the Files app ("Show
    /// file" opens it there), and the camera text is filled in if the project has none. Delete
    /// this file if your app should not share its Documents folder.
    /// </summary>
    internal sealed class GolfSwingIosPostBuild : IPostprocessBuildWithReport
    {
        public int callbackOrder => 100;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS) return;
            string path = Path.Combine(report.summary.outputPath, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromFile(path);
            plist.root.SetBoolean("UIFileSharingEnabled", true);
            plist.root.SetBoolean("LSSupportsOpeningDocumentsInPlace", true);
            const string cameraText = "NSCameraUsageDescription";
            if (!plist.root.values.ContainsKey(cameraText)) plist.root.SetString(cameraText, "Shows and records your golf swing.");
            plist.WriteToFile(path);
        }
    }
}
#endif
