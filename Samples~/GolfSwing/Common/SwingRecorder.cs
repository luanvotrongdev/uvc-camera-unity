using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    public enum SwingRecorderState
    {
        /// <summary>No camera is open.</summary>
        Idle,
        /// <summary>Cameras are running; an impact starts a recording.</summary>
        Armed,
        /// <summary>Waiting for the seconds after the impact.</summary>
        Capturing,
        /// <summary>Finishing the files.</summary>
        Saving,
    }

    /// <summary>
    /// Cuts a swing from the cameras' histories when the ball is hit. Call
    /// <see cref="MarkImpact()"/> when it happens (the sample's button), or
    /// <see cref="MarkImpact(long)"/> with the sensor's time on the <see cref="UvcClock"/>
    /// (a launch monitor such as GTRAK). The swing is saved to
    /// <c>saveFolder/yyyyMMdd-HHmmss/</c>: swing.mp4 with every camera in a 2x2 grid (one
    /// encoder; see <see cref="SwingSettings.separateFilesPerCamera"/>), a thumbnail and
    /// swing.json.
    /// Main thread only.
    /// </summary>
    public sealed class SwingRecorder : MonoBehaviour
    {
        private const int ThumbnailWidth = 320;

        [SerializeField] private SwingCameraRig _rig;

        private UvcClipRecorder _recording;
        private SwingClipInfo _pending;
        private long _endQpc;
        private SwingRecorderState _state = SwingRecorderState.Idle;

        public SwingCameraRig Rig
        {
            get => _rig;
            set => _rig = value;
        }

        private void Awake()
        {
            if (_rig == null) _rig = GetComponent<SwingCameraRig>();
        }

        public SwingRecorderState State => _state;
        public event Action<SwingRecorderState> StateChanged;

        /// <summary>Raised on the main thread when a swing has been written.</summary>
        public event Action<SwingClipInfo> SwingSaved;

        /// <summary>Raised when a recording failed; the argument says why.</summary>
        public event Action<string> SwingFailed;

        public SwingClipInfo LastSwing { get; private set; }
        public string LastError { get; private set; }

        /// <summary>0..1 while Capturing or Saving.</summary>
        public float Progress => _recording?.Progress ?? 0f;

        /// <summary>Seconds of post-roll still to come while Capturing.</summary>
        public double SecondsUntilDone =>
            _state == SwingRecorderState.Capturing ? Math.Max(0, UvcClock.ToSeconds(_endQpc - UvcClock.Now)) : 0;

        public bool IsBusy => _state == SwingRecorderState.Capturing || _state == SwingRecorderState.Saving;

        /// <summary>Marks the impact now.</summary>
        public bool MarkImpact() => MarkImpact(UvcClock.Now);

        /// <summary>
        /// Marks an impact at <paramref name="impactQpc"/> (<see cref="UvcClock"/> ticks) and
        /// starts saving the swing around it. Ignored (returns false) while a swing is still
        /// being recorded or saved, or when no camera is open.
        /// </summary>
        public bool MarkImpact(long impactQpc)
        {
            if (IsBusy)
            {
                Debug.Log("[GolfSwing] impact ignored: the previous swing is still being saved");
                return false;
            }
            if (_rig == null)
            {
                Fail("no SwingCameraRig assigned");
                return false;
            }
            var settings = _rig.Settings;
            var feeds = _rig.Feeds;
            if (feeds.Count == 0)
            {
                Fail("no camera is open");
                return false;
            }

            string folder;
            var info = new SwingClipInfo
            {
                recordedAt = DateTime.Now.ToString("o", CultureInfo.InvariantCulture),
                preSeconds = settings.preImpactSeconds,
                postSeconds = settings.postImpactSeconds,
            };
            var sources = new List<UvcClipSource>();
            bool stitch = false;
            if (!settings.separateFilesPerCamera)
            {
                stitch = CanStitch(feeds, out string whyNot);
                if (!stitch) Debug.LogWarning($"[GolfSwing] saving one video per camera: {whyNot}");
            }
            try
            {
                var library = new SwingLibrary(settings.SaveFolderOrDefault);
                folder = library.NewSwingFolder(DateTime.Now);
                Directory.CreateDirectory(folder);
                info.folder = folder;
                for (int i = 0; i < feeds.Count; i++)
                {
                    var feed = feeds[i];
                    var slot = feed.Slot;
                    var writer = UvcClipWriterSettings.For(feed.Format, slot.fps);
                    writer.BitrateKbps = settings.bitrateMbps * 1000;
                    string file = stitch ? SwingClipInfo.StitchedFileName : slot.FileName;
                    sources.Add(new UvcClipSource
                    {
                        Ring = feed.Ring, Path = Path.Combine(folder, file), Settings = writer, Name = slot.RoleName,
                    });
                    info.cameras.Add(new SwingClipCamera
                    {
                        role = slot.role, file = file, deviceName = feed.Device?.Name ?? slot.deviceName,
                        width = feed.Format.Width, height = feed.Format.Height, fps = slot.fps,
                        mirror = slot.mirror, rotation = slot.rotation, stitched = stitch, cell = stitch ? i : 0,
                    });
                }
                // Stitched: camera 0 sets the clip's frames and its rate; one encoder for all.
                _recording = stitch
                    ? UvcClipRecorder.StartGrid(sources, sources[0].Path, sources[0].Settings, impactQpc,
                                                settings.preImpactSeconds, settings.postImpactSeconds)
                    : UvcClipRecorder.Start(sources, impactQpc, settings.preImpactSeconds, settings.postImpactSeconds);
            }
            catch (Exception e)
            {
                Fail($"could not start recording: {e.Message}");
                return false;
            }

            _rig.Locked = true;
            _pending = info;
            _endQpc = impactQpc + UvcClock.FromSeconds(settings.postImpactSeconds);
            SaveThumbnail(feeds, info);
            SetState(SwingRecorderState.Capturing);
            return true;
        }

        // The grid needs at most four cameras, all of one size that splits into whole NV12 cells.
        private static bool CanStitch(IReadOnlyList<SwingCameraFeed> feeds, out string whyNot)
        {
            whyNot = null;
            if (feeds.Count > UvcGrid.MaxCells)
            {
                whyNot = $"{feeds.Count} cameras; the grid holds {UvcGrid.MaxCells}";
                return false;
            }
            var first = feeds[0].Format;
            foreach (var feed in feeds)
            {
                if (feed.Format.Width != first.Width || feed.Format.Height != first.Height)
                {
                    whyNot = $"the cameras run at different sizes ({first.Width}x{first.Height} and " +
                             $"{feed.Format.Width}x{feed.Format.Height})";
                    return false;
                }
            }
            if (!UvcGrid.SizeOk(first.Width, first.Height))
            {
                whyNot = $"{first.Width}x{first.Height} is not a multiple of 4";
                return false;
            }
            return true;
        }

        private void Update()
        {
            if (_recording == null)
            {
                var idle = _rig != null && _rig.Feeds.Count > 0 ? SwingRecorderState.Armed : SwingRecorderState.Idle;
                if (_state != idle) SetState(idle);
                return;
            }
            if (_state == SwingRecorderState.Capturing && UvcClock.Now >= _endQpc) SetState(SwingRecorderState.Saving);
            if (!_recording.IsDone) return;

            var result = _recording.Result;
            _recording.Dispose();
            _recording = null;
            _rig.Locked = false;
            var info = _pending;
            _pending = null;
            Complete(info, result);
        }

        private void Complete(SwingClipInfo info, UvcClipResult result)
        {
            for (int i = 0; i < info.cameras.Count; i++)
            {
                var cam = info.cameras[i];
                var f = cam.stitched ? result.Files[0] : result.Files[i];
                if (cam.stitched)
                {
                    // One file; the grid's per-camera report says what each cell holds.
                    var grid = f.GridCameras != null && i < f.GridCameras.Count ? f.GridCameras[i] : null;
                    cam.frames = grid == null || !f.Succeeded ? 0 : grid.Frames + grid.Repeated;
                    cam.frameIdGaps = grid?.FrameIdGaps ?? 0;
                    if (grid != null && grid.Black > 0)
                    {
                        Debug.LogWarning($"[GolfSwing] {cam.RoleName}: black in {grid.Black} of {f.Frames} frames " +
                                         "(no frame near camera 0's)");
                    }
                }
                else
                {
                    cam.frames = f.Frames;
                    cam.frameIdGaps = f.FrameIdGaps;
                }
                cam.firstFrameOffsetSeconds = f.FirstFrameOffsetSeconds;
                cam.lastFrameOffsetSeconds = f.LastFrameOffsetSeconds;
                cam.truncated = f.Truncated;
                if (!f.Succeeded && (!cam.stitched || i == 0)) Debug.LogWarning($"[GolfSwing] {f.Name}: {f.Error}");
            }
            if (result.Files.Count > 0 && result.Files[0].Encoder.Name != null)
            {
                Debug.Log($"[GolfSwing] encoder: {result.Files[0].Encoder}");
            }
            info.cameras.RemoveAll(c => c.frames == 0 || !File.Exists(info.PathOf(c)));

            if (!result.Succeeded || info.cameras.Count == 0)
            {
                TryDeleteFolder(info.folder);
                SetState(SwingRecorderState.Armed);
                Fail(result.Cancelled ? "recording cancelled (the app was left or stopped)" : "no camera produced a file");
                return;
            }
            try
            {
                SwingLibrary.Save(info);
                var settings = _rig.Settings;
                new SwingLibrary(settings.SaveFolderOrDefault).Prune(settings.keepLastSwings);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[GolfSwing] could not write {SwingClipInfo.FileName}: {e.Message}");
            }
            LastSwing = info;
            LastError = null;
            SetState(SwingRecorderState.Armed);
            SwingSaved?.Invoke(info);
        }

        // A small PNG of the face-on camera (else the first) at the moment of the impact.
        private static void SaveThumbnail(IReadOnlyList<SwingCameraFeed> feeds, SwingClipInfo info)
        {
            SwingCameraFeed feed = feeds[0];
            foreach (var f in feeds)
            {
                if (f.Slot.role == SwingCameraRole.FaceOn)
                {
                    feed = f;
                    break;
                }
            }
            var source = feed.LiveTexture;
            if (source == null || !SystemInfo.supportsAsyncGPUReadback) return;
            int w = ThumbnailWidth;
            int h = Mathf.Max(2, Mathf.RoundToInt(w * (float)source.height / source.width));
            var small = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(source, small);
            string path = Path.Combine(info.folder, "thumb.png");
            bool mirror = feed.Slot.mirror;
            int rotation = feed.Slot.rotation;
            info.thumbnail = "thumb.png";
            AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, request =>
            {
                RenderTexture.ReleaseTemporary(small);
                if (request.hasError) return;
                try
                {
                    var pixels = Oriented(request.GetData<Color32>().ToArray(), w, h, mirror, rotation, out int outW, out int outH);
                    var png = ImageConversion.EncodeArrayToPNG(pixels, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB, (uint)outW, (uint)outH);
                    if (Directory.Exists(Path.GetDirectoryName(path))) File.WriteAllBytes(path, png);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[GolfSwing] thumbnail not saved: {e.Message}");
                }
            });
        }

        /// <summary>
        /// The picture as the camera tile shows it: mirrored first, then turned clockwise by
        /// <paramref name="rotation"/> degrees (0, 90, 180, 270). Rows are bottom-up, in and out.
        /// </summary>
        public static Color32[] Oriented(Color32[] source, int w, int h, bool mirror, int rotation, out int outW, out int outH)
        {
            bool sideways = rotation == 90 || rotation == 270;
            outW = sideways ? h : w;
            outH = sideways ? w : h;
            var result = new Color32[source.Length];
            for (int y = 0; y < outH; y++)  // from the top
            {
                for (int x = 0; x < outW; x++)
                {
                    int sx, sy;  // where this pixel comes from, before the turn, from the top left
                    switch (rotation)
                    {
                        case 90: sx = y; sy = h - 1 - x; break;
                        case 180: sx = w - 1 - x; sy = h - 1 - y; break;
                        case 270: sx = w - 1 - y; sy = x; break;
                        default: sx = x; sy = y; break;
                    }
                    if (mirror) sx = w - 1 - sx;
                    result[(outH - 1 - y) * outW + x] = source[(h - 1 - sy) * w + sx];
                }
            }
            return result;
        }

        // iOS stops the camera and takes the hardware encoder away in the background: end the
        // recording cleanly instead of waiting for frames that never come.
        private void OnApplicationPause(bool paused)
        {
            if (paused && SwingPlatform.IsMobile) _recording?.Cancel();
        }

        private static void TryDeleteFolder(string folder)
        {
            try
            {
                if (folder != null && Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        private void Fail(string reason)
        {
            LastError = reason;
            Debug.LogWarning($"[GolfSwing] swing not saved: {reason}");
            SwingFailed?.Invoke(reason);
        }

        private void SetState(SwingRecorderState state)
        {
            if (_state == state) return;
            _state = state;
            StateChanged?.Invoke(state);
        }

        private void OnDestroy()
        {
            if (_recording == null) return;
            _recording.Dispose();  // cancels: the unfinished files are deleted
            _recording = null;
            if (_rig != null) _rig.Locked = false;
            TryDeleteFolder(_pending?.folder);
        }
    }
}
