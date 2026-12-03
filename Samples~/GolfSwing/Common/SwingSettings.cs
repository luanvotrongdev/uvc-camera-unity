using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>Where a camera stands relative to the golfer.</summary>
    public enum SwingCameraRole { FaceOn = 0, DownTheLine = 1, Rear = 2, Overhead = 3 }

    /// <summary>One camera of the rig: which device plays which role, in which mode.</summary>
    [Serializable]
    public sealed class SwingCameraSlot
    {
        public SwingCameraRole role;
        public bool enabled = true;

        // Device identity, matched in this order: serial (only when Windows reports it as
        // unique), USB location, symlink. Location survives a re-plug into the same port;
        // the serial survives a move to another port.
        public string deviceName = "";
        public string serial = "";
        public string location = "";
        public string symlink = "";

        public int width = 1920;
        public int height = 1080;
        public int fps = 30;

        /// <summary>Show this camera mirrored (natural for a face-on view of yourself).</summary>
        public bool mirror;
        /// <summary>Display rotation in degrees: 0, 90, 180 or 270.</summary>
        public int rotation;
        /// <summary>From the sync calibration (<see cref="UvcSyncTest"/>); QPC ticks, at most one second.</summary>
        public long timestampOffsetTicks;

        public string RoleName => SwingSettings.RoleName(role);

        /// <summary>The file name of this camera's clip, e.g. "face-on.mp4".</summary>
        public string FileName => SwingSettings.RoleFileName(role) + ".mp4";

        public void AssignDevice(UvcDeviceInfo device)
        {
            deviceName = device.Name ?? "";
            serial = device.SerialIsUnique ? device.Serial ?? "" : "";
            location = device.Location ?? "";
            symlink = device.Symlink ?? "";
        }

        /// <summary>How well <paramref name="device"/> matches: 3 serial, 2 location, 1 symlink, 0 not at all.</summary>
        public int MatchScore(UvcDeviceInfo device)
        {
            if (device == null) return 0;
            if (!string.IsNullOrEmpty(serial) && device.SerialIsUnique && device.Serial == serial) return 3;
            if (!string.IsNullOrEmpty(location) && device.Location == location) return 2;
            if (!string.IsNullOrEmpty(symlink) && string.Equals(device.Symlink, symlink, StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }
            return 0;
        }

        public SwingCameraSlot Clone() => (SwingCameraSlot)MemberwiseClone();
    }

    /// <summary>Everything the user can set up. Saved as JSON by <see cref="SwingSettingsStore"/>.</summary>
    [Serializable]
    public sealed class SwingSettings
    {
        public const float MinPreSeconds = 0.5f, MaxPreSeconds = 10f;
        public const float MinPostSeconds = 0.2f, MaxPostSeconds = 5f;
        public const int MinBitrateMbps = 2, MaxBitrateMbps = 50;
        public static readonly float[] ReplaySpeeds = { 1f, 0.5f, 0.25f, 0.125f };

        /// <summary>Seconds recorded before the impact.</summary>
        public float preImpactSeconds = 5f;
        /// <summary>Seconds recorded after the impact.</summary>
        public float postImpactSeconds = 1f;
        public int bitrateMbps = 12;
        /// <summary>
        /// False (the default): every camera goes into one video, each at half size in a 2x2
        /// grid, so one encoder records the swing (<see cref="UvcClipRecorder.StartGrid"/>).
        /// True: one full-size video per camera, one encoder each. The grid needs every camera
        /// at the same size (a multiple of 4); otherwise the swing is saved per camera anyway.
        /// </summary>
        public bool separateFilesPerCamera;
        /// <summary>Open the replay of a swing as soon as it is saved.</summary>
        public bool autoReplay = true;
        public float defaultReplaySpeed = 0.5f;
        public bool loopReplay = true;
        /// <summary>Folder for saved swings; empty = <c>persistentDataPath/Swings</c>.</summary>
        public string saveFolder = "";
        /// <summary>Older swings beyond this many are deleted after each save; 0 keeps all.</summary>
        public int keepLastSwings = 50;
        public List<SwingCameraSlot> cameras = new List<SwingCameraSlot>();

        public string SaveFolderOrDefault =>
            string.IsNullOrEmpty(saveFolder) ? Path.Combine(Application.persistentDataPath, "Swings") : saveFolder;

        /// <summary>Seconds of history each camera keeps in memory: the whole clip window.</summary>
        public float RingSeconds => preImpactSeconds + postImpactSeconds;

        public SwingSettings Clone() => JsonUtility.FromJson<SwingSettings>(JsonUtility.ToJson(this));

        /// <summary>Brings every value into its allowed range.</summary>
        public void Clamp()
        {
            preImpactSeconds = Mathf.Clamp(preImpactSeconds, MinPreSeconds, MaxPreSeconds);
            postImpactSeconds = Mathf.Clamp(postImpactSeconds, MinPostSeconds, MaxPostSeconds);
            bitrateMbps = Mathf.Clamp(bitrateMbps, MinBitrateMbps, MaxBitrateMbps);
            if (Array.IndexOf(ReplaySpeeds, defaultReplaySpeed) < 0) defaultReplaySpeed = 0.5f;
            keepLastSwings = Mathf.Max(0, keepLastSwings);
            cameras ??= new List<SwingCameraSlot>();
            cameras.RemoveAll(c => c == null);
            foreach (var c in cameras)
            {
                c.rotation = ((c.rotation % 360 + 360) % 360) / 90 * 90;
                c.fps = Mathf.Clamp(c.fps, 1, 240);
                if (c.width <= 0 || c.height <= 0)
                {
                    c.width = 1920;
                    c.height = 1080;
                }
                c.deviceName ??= "";
                c.serial ??= "";
                c.location ??= "";
                c.symlink ??= "";
            }
        }

        /// <summary>
        /// Memory the frame histories of the enabled cameras take (NV12, the whole clip window).
        /// </summary>
        public long EstimatedRingBytes()
        {
            long total = 0;
            foreach (var c in cameras)
            {
                if (!c.enabled) continue;
                total += UvcFrameRing.EstimateBytes(c.width * c.height * 3 / 2, RingSeconds, c.fps);
            }
            return total;
        }

        /// <summary>True if the frame histories fit into <paramref name="maxBytes"/>.</summary>
        public bool FitsMemory(long maxBytes) => EstimatedRingBytes() <= maxBytes;

        public static string RoleName(SwingCameraRole role)
        {
            switch (role)
            {
                case SwingCameraRole.FaceOn: return "Face-On";
                case SwingCameraRole.DownTheLine: return "Down-the-Line";
                case SwingCameraRole.Rear: return "Rear";
                case SwingCameraRole.Overhead: return "Overhead";
                default: return role.ToString();
            }
        }

        public static string RoleFileName(SwingCameraRole role)
        {
            switch (role)
            {
                case SwingCameraRole.FaceOn: return "face-on";
                case SwingCameraRole.DownTheLine: return "down-the-line";
                case SwingCameraRole.Rear: return "rear";
                case SwingCameraRole.Overhead: return "overhead";
                default: return role.ToString().ToLowerInvariant();
            }
        }

        public static string FormatBytes(long bytes) =>
            bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes / (double)(1L << 20):0} MB";
    }

    /// <summary>A mode the setup screen offers for one camera.</summary>
    public readonly struct SwingModeOption
    {
        public readonly int Width, Height, Fps;

        public SwingModeOption(int width, int height, int fps)
        {
            Width = width;
            Height = height;
            Fps = fps;
        }

        public string Label => $"{Width}x{Height} @ {Fps}";

        /// <summary>
        /// Distinct sizes and rates the camera lists, plus 30 fps for any size it offers faster
        /// (the DLL thins the faster mode down). Largest first.
        /// </summary>
        public static List<SwingModeOption> For(UvcDeviceInfo device)
        {
            var list = new List<SwingModeOption>();
            void Add(int w, int h, int fps)
            {
                foreach (var o in list)
                {
                    if (o.Width == w && o.Height == h && o.Fps == fps) return;
                }
                list.Add(new SwingModeOption(w, h, fps));
            }
            if (device != null)
            {
                foreach (var m in device.Modes)
                {
                    int fps = (int)Math.Round(m.Fps);
                    if (fps <= 0) continue;
                    Add(m.Width, m.Height, fps);
                    if (fps > 30) Add(m.Width, m.Height, 30);
                }
            }
            list.Sort((a, b) =>
            {
                int area = (b.Width * b.Height).CompareTo(a.Width * a.Height);
                return area != 0 ? area : b.Fps.CompareTo(a.Fps);
            });
            return list;
        }

        /// <summary>The option to start with: 1080p at 30 fps when offered, else the largest at 30 or less.</summary>
        public static SwingModeOption Preferred(UvcDeviceInfo device) => Preferred(device, 1, long.MaxValue);

        /// <summary>
        /// The same among the options whose history of <paramref name="ringSeconds"/> fits into
        /// <paramref name="maxBytes"/> (then 720p at 30 fps comes second); if none fits, the
        /// smallest one.
        /// </summary>
        public static SwingModeOption Preferred(UvcDeviceInfo device, float ringSeconds, long maxBytes)
        {
            var options = For(device);
            if (options.Count == 0) return new SwingModeOption(1920, 1080, 30);
            var fitting = options.FindAll(o =>
                UvcFrameRing.EstimateBytes(o.Width * o.Height * 3 / 2, ringSeconds, o.Fps) <= maxBytes);
            if (fitting.Count == 0)
            {
                var smallest = options[0];
                foreach (var o in options)
                {
                    if ((long)o.Width * o.Height * o.Fps < (long)smallest.Width * smallest.Height * smallest.Fps) smallest = o;
                }
                return smallest;
            }
            foreach (var o in fitting)
            {
                if (o.Width == 1920 && o.Height == 1080 && o.Fps == 30) return o;
            }
            if (fitting.Count < options.Count)  // memory is short: the usual next step down
            {
                foreach (var o in fitting)
                {
                    if (o.Width == 1280 && o.Height == 720 && o.Fps == 30) return o;
                }
            }
            foreach (var o in fitting)
            {
                if (o.Fps <= 30) return o;
            }
            return fitting[0];
        }
    }

    /// <summary>Loads and saves <see cref="SwingSettings"/> as JSON.</summary>
    public static class SwingSettingsStore
    {
        public static string DefaultPath => Path.Combine(Application.persistentDataPath, "GolfSwing", "settings.json");

        /// <summary>The saved settings, or defaults if there are none or they cannot be read.</summary>
        public static SwingSettings Load(string path = null)
        {
            path ??= DefaultPath;
            var settings = new SwingSettings();
            try
            {
                if (File.Exists(path)) settings = JsonUtility.FromJson<SwingSettings>(File.ReadAllText(path)) ?? new SwingSettings();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[GolfSwing] could not read {path}, using defaults: {e.Message}");
                settings = new SwingSettings();
            }
            settings.Clamp();
            return settings;
        }

        /// <summary>Writes to a temporary file first, so a crash never leaves half a file.</summary>
        public static void Save(SwingSettings settings, string path = null)
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(settings, true));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }
}
