using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>Text and small helpers shared by the UI Toolkit and uGUI front-ends.</summary>
    public static class SwingUiText
    {
        /// <summary>Labels of the role dropdown; index 0 is "Not used".</summary>
        public static readonly List<string> RoleChoices = new List<string>
        {
            "Not used", "Face-On", "Down-the-Line", "Rear", "Overhead",
        };

        public static readonly List<string> RotationChoices = new List<string> { "0°", "90°", "180°", "270°" };

        public static int RoleIndex(SwingCameraSlot slot) => slot == null ? 0 : (int)slot.role + 1;
        public static SwingCameraRole? RoleFromIndex(int index) => index <= 0 ? (SwingCameraRole?)null : (SwingCameraRole)(index - 1);

        public static string SpeedLabel(float speed) =>
            speed >= 1f ? $"{speed:0.#}x" : speed >= 0.5f ? "1/2x" : speed >= 0.25f ? "1/4x" : "1/8x";

        public static List<string> SpeedChoices()
        {
            var list = new List<string>();
            foreach (float s in SwingSettings.ReplaySpeeds) list.Add(SpeedLabel(s));
            return list;
        }

        /// <summary>"Ready", "Recording 0.6 s", "Saving 45%", ...</summary>
        public static string RecorderBanner(SwingRecorder recorder)
        {
            switch (recorder.State)
            {
                case SwingRecorderState.Idle: return "No camera";
                case SwingRecorderState.Armed: return "Ready - press Impact (Space) when you hit the ball";
                case SwingRecorderState.Capturing: return $"Recording... {recorder.SecondsUntilDone:0.0} s";
                case SwingRecorderState.Saving: return $"Saving {recorder.Progress * 100:0}%";
                default: return recorder.State.ToString();
            }
        }

        /// <summary>"-1.23 s" relative to the impact.</summary>
        public static string TimelineText(SwingPlayback playback)
        {
            if (playback.Clip == null) return "";
            double t = playback.Time - playback.ImpactTime;
            return $"{(t >= 0 ? "+" : "")}{t:0.000} s";
        }

        public static string SerialText(UvcDeviceInfo device) =>
            string.IsNullOrEmpty(device.Serial) ? "no serial: matched by USB port"
            : device.SerialIsUnique ? $"serial {device.Serial}"
            : $"serial {device.Serial} (not unique: matched by USB port)";

        public static string MemoryText(long bytes, bool warning) =>
            $"Memory for recording: {SwingSettings.FormatBytes(bytes)}" + (warning ? " - more than half of this PC's RAM" : "");

        /// <summary>Loads PNG thumbnails once and frees them together.</summary>
        public sealed class ThumbnailCache : IDisposable
        {
            private readonly Dictionary<string, Texture2D> _cache = new Dictionary<string, Texture2D>();

            public Texture2D Get(SwingClipInfo swing)
            {
                string path = swing?.ThumbnailPath;
                if (path == null) return null;
                if (_cache.TryGetValue(path, out var tex)) return tex;
                tex = null;
                try
                {
                    if (File.Exists(path))
                    {
                        tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                        if (!tex.LoadImage(File.ReadAllBytes(path)))
                        {
                            UnityEngine.Object.Destroy(tex);
                            tex = null;
                        }
                    }
                }
                catch (IOException) { tex = null; }
                if (tex != null) _cache[path] = tex;  // a missing one is retried (it may still be written)
                return tex;
            }

            public void Dispose()
            {
                foreach (var t in _cache.Values)
                {
                    if (t != null) UnityEngine.Object.Destroy(t);
                }
                _cache.Clear();
            }
        }
    }
}
