using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Lulu.UvcCamera.BuildFilter
{
    /// <summary>
    /// Keeps the native libraries out of a player built without UVCCAM_ENABLED; the asmdef
    /// constraints keep the C# out. (Plugin Define Constraints apply to managed plugins only.)
    /// This assembly has no constraint, so it also compiles when the rest of the package does not.
    /// </summary>
    internal sealed class UvcBuildFilter : IPreprocessBuildWithReport
    {
        private const string PluginDir = "Packages/com.lulu.uvccamera/Runtime/Plugins/";

        public int callbackOrder => int.MinValue;

        public void OnPreprocessBuild(BuildReport report)
        {
#if !UVCCAM_ENABLED
            Exclude(PluginDir + "iOS/UvcCamera.xcframework");
            Exclude(PluginDir + "x86_64/UvcCamera.dll");
#endif
        }

#if !UVCCAM_ENABLED
        private static void Exclude(string path)
        {
            var importer = AssetImporter.GetAtPath(path) as PluginImporter;
            if (importer == null) return;  // not built, or not in this package
            importer.SetIncludeInBuildDelegate(_ => false);
            Debug.Log($"[UvcCamera] UVCCAM_ENABLED is not defined: {path} is left out of the build.");
        }
#endif
    }
}
