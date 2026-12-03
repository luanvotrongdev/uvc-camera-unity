using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>One camera's file of a saved swing (in swing.json).</summary>
    [Serializable]
    public sealed class SwingClipCamera
    {
        public SwingCameraRole role;
        public string file = "";
        public string deviceName = "";
        public int width;
        public int height;
        public int fps;
        public int frames;
        public long frameIdGaps;
        /// <summary>The file's time 0 on the swing's timeline (seconds from its start).</summary>
        public double firstFrameOffsetSeconds;
        public double lastFrameOffsetSeconds;
        public bool truncated;
        public bool mirror;
        public int rotation;
        /// <summary>True if <see cref="file"/> is the swing's stitched video (shared by every
        /// camera) and this camera is its cell <see cref="cell"/> (<see cref="UvcGrid.CellUvRect"/>).
        /// <see cref="width"/> and <see cref="height"/> are then the video's size; the camera's
        /// picture is half of each.</summary>
        public bool stitched;
        public int cell;

        public string RoleName => SwingSettings.RoleName(role);
    }

    /// <summary>
    /// A saved swing: a folder with one stitched MP4 of every camera (or, version 1 and
    /// <see cref="SwingSettings.separateFilesPerCamera"/>, one MP4 per camera), a thumbnail,
    /// and this record as swing.json. The timeline starts <see cref="preSeconds"/> before the
    /// impact.
    /// </summary>
    [Serializable]
    public sealed class SwingClipInfo
    {
        public const string FileName = "swing.json";
        /// <summary>The stitched video's file name.</summary>
        public const string StitchedFileName = "swing.mp4";

        public int version = 2;
        /// <summary>Local time of the impact, ISO 8601.</summary>
        public string recordedAt = "";
        public double preSeconds;
        public double postSeconds;
        public string thumbnail = "";
        public List<SwingClipCamera> cameras = new List<SwingClipCamera>();

        /// <summary>The swing's folder; set when loaded or saved, not stored.</summary>
        [NonSerialized] public string folder;

        public string Id => Path.GetFileName(folder ?? "");
        public double DurationSeconds => preSeconds + postSeconds;
        /// <summary>Where the impact is on the timeline.</summary>
        public double ImpactSeconds => preSeconds;

        public DateTime RecordedAt =>
            DateTime.TryParse(recordedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)
                ? t
                : DateTime.MinValue;

        public string Title => RecordedAt == DateTime.MinValue ? Id : RecordedAt.ToString("ddd d MMM, HH:mm:ss");

        public string ThumbnailPath =>
            string.IsNullOrEmpty(thumbnail) || folder == null ? null : Path.Combine(folder, thumbnail);

        public string PathOf(SwingClipCamera camera) => Path.Combine(folder ?? "", camera.file);
    }

    /// <summary>The saved swings in one folder: list, load, delete and prune. Main thread or any one thread.</summary>
    public sealed class SwingLibrary
    {
        public SwingLibrary(string folder)
        {
            Folder = Path.GetFullPath(folder);
        }

        public string Folder { get; }

        /// <summary>Every readable swing, newest first.</summary>
        public List<SwingClipInfo> Scan()
        {
            var list = new List<SwingClipInfo>();
            if (!Directory.Exists(Folder)) return list;
            foreach (var dir in Directory.GetDirectories(Folder))
            {
                var info = Load(dir);
                if (info != null) list.Add(info);
            }
            list.Sort((a, b) => string.CompareOrdinal(b.Id, a.Id));  // folder names sort by time
            return list;
        }

        /// <summary>A new, unused folder for a swing recorded at <paramref name="time"/> (not created).</summary>
        public string NewSwingFolder(DateTime time)
        {
            string name = time.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string path = Path.Combine(Folder, name);
            for (int i = 2; Directory.Exists(path); i++) path = Path.Combine(Folder, $"{name}-{i}");
            return path;
        }

        /// <summary>The swing in <paramref name="folder"/>, or null if it has no readable swing.json.</summary>
        public static SwingClipInfo Load(string folder)
        {
            string file = Path.Combine(folder, SwingClipInfo.FileName);
            if (!File.Exists(file)) return null;
            try
            {
                var info = JsonUtility.FromJson<SwingClipInfo>(File.ReadAllText(file));
                if (info == null || info.cameras == null) return null;
                info.folder = folder;
                return info;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[GolfSwing] skipping {file}: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Opens Windows Explorer at <paramref name="path"/> with the file selected, or at its
        /// folder if the file is gone; on iOS, the Files app (the app's Info.plist must share its
        /// documents: Editor/GolfSwingIosPostBuild.cs). Returns false if neither exists or
        /// Explorer cannot start.
        /// </summary>
        public static bool RevealInExplorer(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                if (Application.platform == RuntimePlatform.IPhonePlayer)
                {
                    if (!File.Exists(path)) return false;
                    Application.OpenURL("shareddocuments://" + Uri.EscapeUriString(path));
                    return true;
                }
                string full = Path.GetFullPath(path);  // backslashes: Explorer's /select needs them
                string args;
                if (File.Exists(full)) args = $"/select,\"{full}\"";
                else if (Directory.Exists(Path.GetDirectoryName(full))) args = $"\"{Path.GetDirectoryName(full)}\"";
                else return false;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[GolfSwing] could not open Explorer at {path}: {e.Message}");
                return false;
            }
        }

        public static void Save(SwingClipInfo info)
        {
            if (string.IsNullOrEmpty(info.folder)) throw new ArgumentException("swing has no folder");
            File.WriteAllText(Path.Combine(info.folder, SwingClipInfo.FileName), JsonUtility.ToJson(info, true));
        }

        /// <summary>
        /// Deletes a swing's folder. Only folders inside <see cref="Folder"/> that hold a
        /// swing.json are deleted, so a bad record can never remove anything else.
        /// </summary>
        public bool Delete(SwingClipInfo info)
        {
            if (info?.folder == null) return false;
            string dir = Path.GetFullPath(info.folder);
            string parent = Path.GetDirectoryName(dir);
            if (!string.Equals(parent, Folder, StringComparison.OrdinalIgnoreCase)) return false;
            if (!File.Exists(Path.Combine(dir, SwingClipInfo.FileName))) return false;
            try
            {
                Directory.Delete(dir, true);
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[GolfSwing] could not delete {dir}: {e.Message}");
                return false;
            }
        }

        /// <summary>Deletes the oldest swings beyond <paramref name="keepLast"/> (0 keeps all). Returns how many.</summary>
        public int Prune(int keepLast)
        {
            if (keepLast <= 0) return 0;
            var swings = Scan();
            int deleted = 0;
            for (int i = keepLast; i < swings.Count; i++)
            {
                if (Delete(swings[i])) deleted++;
            }
            return deleted;
        }
    }
}
