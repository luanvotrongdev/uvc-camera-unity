using UnityEditor;
using UnityEngine;

namespace Lulu.UvcCamera.Editor
{
    // Device list (name, serial, VID/PID, open state, modes, controls) and per-camera
    // state, format and stats. TODO(M3): mode dropdown to open a camera from here.
    [CustomEditor(typeof(UvcCameraManager))]
    internal sealed class UvcCameraManagerEditor : UnityEditor.Editor
    {
        private bool _showModes;
        private bool _showControls;

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var manager = (UvcCameraManager)target;

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("Devices", manager.Devices.Count.ToString());
                using (new EditorGUI.DisabledScope(!EditorApplication.isPlaying))
                {
                    if (GUILayout.Button("Refresh", GUILayout.Width(70))) manager.RefreshDevices();
                }
            }
            _showModes = EditorGUILayout.Toggle("Show modes", _showModes);
            _showControls = EditorGUILayout.Toggle("Show controls", _showControls);

            foreach (var d in manager.Devices)
            {
                string serial = string.IsNullOrEmpty(d.Serial) ? "no serial" : $"#{d.Serial}";
                EditorGUILayout.LabelField(d.Name, $"{d.Vid:x4}:{d.Pid:x4}  {serial}{(d.IsOpen ? "  (open)" : "")}");
                using (new EditorGUI.IndentLevelScope())
                {
                    if (_showModes)
                        foreach (var m in d.Modes) EditorGUILayout.LabelField(m.ToString());
                    if (_showControls)
                        foreach (var c in d.Controls) EditorGUILayout.LabelField(c.ToString());
                }
            }

            var cameras = manager.OpenCameras;
            if (cameras.Count > 0)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Open cameras", EditorStyles.boldLabel);
            }
            foreach (var cam in cameras)
            {
                var s = cam.Stats;
                var f = cam.Format;
                var state = cam.State;
                string error = state == UvcCameraState.Running || state == UvcCameraState.Warming
                    ? "" : $"  0x{cam.LastResult:X8}";
                EditorGUILayout.LabelField($"{state}{error}",
                    $"{f.PixelFormat} {f.Width}x{f.Height}  {s.MeasuredFps:0.0} fps  dropped {s.Dropped}");
            }
            if (EditorApplication.isPlaying) Repaint();
        }
    }
}
