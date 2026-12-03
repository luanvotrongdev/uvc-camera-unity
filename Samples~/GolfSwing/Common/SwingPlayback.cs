using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>One video file of the swing being replayed, in its own VideoPlayer.</summary>
    internal sealed class SwingPlaybackTrack
    {
        public VideoPlayer Player;
        public RenderTexture Texture;  // the whole decoded frame
        public bool Prepared;
        public bool Seeking;
        public float SeekStartedAt;
        public double LastSeekTarget = double.NaN;
        public SwingClipCamera Camera;  // the first camera in the file: rate and offsets
        public string Path;
        public readonly List<SwingPlaybackView> Views = new List<SwingPlaybackView>();

        public double Offset => Camera.firstFrameOffsetSeconds;
        public double Length => Player != null && Player.length > 0 ? Player.length : Camera.lastFrameOffsetSeconds - Offset;
    }

    /// <summary>One camera of the swing being replayed.</summary>
    public sealed class SwingPlaybackView
    {
        internal SwingPlaybackTrack Track;

        public SwingClipCamera Camera { get; internal set; }
        /// <summary>The MP4 the camera is in (the stitched video for a stitched swing).</summary>
        public string Path => Track.Path;
        /// <summary>Where the camera's frames go. Black until the first frame is shown.</summary>
        public RenderTexture Texture { get; internal set; }
        public string RoleName => Camera.RoleName;
        public bool Mirror => Camera.mirror;
        public int Rotation => Camera.rotation;
        /// <summary>The file's time 0 on the swing's timeline.</summary>
        public double Offset => Track.Offset;
        public double Length => Track.Length;
        public string Error { get; internal set; }
    }

    /// <summary>
    /// Replays a saved swing from every camera on one timeline (seconds from the swing's start;
    /// the impact is at <see cref="ImpactTime"/>). Each MP4 plays in its own
    /// <see cref="VideoPlayer"/>, placed at its <see cref="SwingClipCamera.firstFrameOffsetSeconds"/>,
    /// so frames captured at the same moment show together. A stitched swing is one MP4 with
    /// every camera in a 2x2 grid: one player decodes it, and each camera's cell is copied
    /// into that camera's own texture every frame.
    /// <para>
    /// The timeline clock leads; players follow it. At ½× and faster they play natively and
    /// are re-seeked when they drift more than two frames. Slower than ½×, and while paused or
    /// stepping, they stay paused and are seeked to each new frame, so slow motion is frame
    /// accurate across cameras. Main thread only.
    /// </para>
    /// </summary>
    public sealed class SwingPlayback : MonoBehaviour
    {
        private const float NativeSpeedThreshold = 0.5f;
        private const float SeekTimeout = 0.5f;

        private readonly List<SwingPlaybackTrack> _tracks = new List<SwingPlaybackTrack>();
        private readonly List<SwingPlaybackView> _views = new List<SwingPlaybackView>();
        private double _time;
        private bool _playing;
        private float _speed = 1f;
        private bool _readyRaised;

        public SwingClipInfo Clip { get; private set; }
        public IReadOnlyList<SwingPlaybackView> Views => _views;

        /// <summary>Every file is prepared (or failed and was dropped).</summary>
        public bool IsReady { get; private set; }

        /// <summary>Raised once the loaded swing can be shown.</summary>
        public event Action Ready;
        public event Action<string> Error;

        public double Time => _time;
        public double Duration { get; private set; }
        public double ImpactTime => Clip?.ImpactSeconds ?? 0;
        public bool IsPlaying => _playing;
        public bool Loop { get; set; } = true;

        /// <summary>One frame at the fastest camera's rate.</summary>
        public double FrameStep { get; private set; } = 1.0 / 30;

        /// <summary>Playback speed; 1 = real time.</summary>
        public float Speed
        {
            get => _speed;
            set => _speed = Mathf.Clamp(value, 0.01f, 4f);
        }

        /// <summary>Loads a swing and shows its first frame (or plays it with <paramref name="autoPlay"/>).</summary>
        public void Load(SwingClipInfo clip, bool autoPlay = false, float speed = 1f)
        {
            Unload();
            if (clip == null) return;
            Clip = clip;
            Speed = speed;
            _playing = autoPlay;
            _time = 0;
            double duration = clip.DurationSeconds;
            int maxFps = 1;
            var byFile = new Dictionary<string, SwingPlaybackTrack>(StringComparer.OrdinalIgnoreCase);
            foreach (var cam in clip.cameras)
            {
                string path = clip.PathOf(cam);
                if (!byFile.TryGetValue(path, out var track))
                {
                    if (!File.Exists(path))
                    {
                        Error?.Invoke($"{cam.RoleName}: {cam.file} is missing");
                        continue;
                    }
                    track = CreateTrack(cam, path);
                    byFile[path] = track;
                    _tracks.Add(track);
                    duration = Math.Max(duration, cam.lastFrameOffsetSeconds + 1.0 / Math.Max(1, cam.fps));
                }
                var view = new SwingPlaybackView { Camera = cam, Track = track, Texture = track.Texture };
                if (cam.stitched)
                {
                    view.Texture = NewTexture(cam.width / 2, cam.height / 2, $"Replay {cam.RoleName}");
                }
                track.Views.Add(view);
                _views.Add(view);
                maxFps = Math.Max(maxFps, cam.fps);
            }
            Duration = duration;
            FrameStep = 1.0 / maxFps;
            foreach (var t in _tracks) t.Player.Prepare();
            if (_views.Count == 0) Error?.Invoke("this swing has no playable camera file");
        }

        private SwingPlaybackTrack CreateTrack(SwingClipCamera cam, string path)
        {
            string name = cam.stitched ? "stitched" : cam.RoleName;
            var go = new GameObject($"Replay {name}") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            var vp = go.AddComponent<VideoPlayer>();
            var track = new SwingPlaybackTrack
            {
                Camera = cam, Path = path, Player = vp, Texture = NewTexture(cam.width, cam.height, $"Replay {name}"),
            };
            vp.playOnAwake = false;
            vp.source = VideoSource.Url;
            vp.url = SwingPlatform.VideoUrl(path);
            vp.renderMode = VideoRenderMode.RenderTexture;
            vp.targetTexture = track.Texture;
            vp.audioOutputMode = VideoAudioOutputMode.None;
            vp.isLooping = false;
            vp.skipOnDrop = true;
            vp.waitForFirstFrame = true;
            vp.prepareCompleted += p => OnPrepared(track);
            vp.seekCompleted += p => track.Seeking = false;
            vp.errorReceived += (p, message) => OnPlayerError(track, message);
            return track;
        }

        private static RenderTexture NewTexture(int width, int height, string name)
        {
            var rt = new RenderTexture(Mathf.Max(2, width), Mathf.Max(2, height), 0, RenderTextureFormat.ARGB32)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        /// <summary>Stops playback and frees the players and textures.</summary>
        public void Unload()
        {
            foreach (var t in _tracks) DestroyTrack(t);
            _tracks.Clear();
            _views.Clear();
            Clip = null;
            IsReady = false;
            _readyRaised = false;
            _playing = false;
        }

        private void DestroyTrack(SwingPlaybackTrack t)
        {
            if (t.Player != null)
            {
                t.Player.Stop();
                Destroy(t.Player.gameObject);
            }
            foreach (var v in t.Views)
            {
                if (v.Texture != t.Texture) Free(v.Texture);
            }
            Free(t.Texture);
        }

        private static void Free(RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
        }

        public void Play()
        {
            if (Clip == null) return;
            if (_time >= Duration - FrameStep / 2) _time = 0;
            _playing = true;
        }

        public void Pause()
        {
            _playing = false;
            Snap();
        }

        public void TogglePlay()
        {
            if (_playing) Pause();
            else Play();
        }

        /// <summary>Moves the timeline to <paramref name="seconds"/> (clamped to the clip).</summary>
        public void Seek(double seconds)
        {
            _time = Math.Max(0, Math.Min(Duration, seconds));
            foreach (var t in _tracks) t.LastSeekTarget = double.NaN;  // seek now, even when playing
        }

        /// <summary>Pauses and moves one frame forward (+1) or back (-1).</summary>
        public void StepFrame(int direction)
        {
            _playing = false;
            Seek(Math.Round(_time / FrameStep + Math.Sign(direction)) * FrameStep);
        }

        public void JumpToImpact()
        {
            _playing = false;
            Seek(ImpactTime);
        }

        private void Snap() => _time = Math.Round(_time / FrameStep) * FrameStep;

        private void OnPrepared(SwingPlaybackTrack track)
        {
            track.Prepared = true;
            CheckReady();
        }

        private void OnPlayerError(SwingPlaybackTrack track, string message)
        {
            foreach (var v in track.Views) v.Error = message;
            string who = track.Camera.stitched ? Path.GetFileName(track.Path) : track.Camera.RoleName;
            Error?.Invoke($"{who}: {message}");
            if (!track.Prepared)
            {
                // Never going to play: drop it so the others can.
                _tracks.Remove(track);
                foreach (var v in track.Views) _views.Remove(v);
                DestroyTrack(track);
                CheckReady();
            }
        }

        private void CheckReady()
        {
            foreach (var t in _tracks)
            {
                if (!t.Prepared) return;
            }
            IsReady = _views.Count > 0;
            if (IsReady && !_readyRaised)
            {
                _readyRaised = true;
                Ready?.Invoke();
            }
        }

        private void Update()
        {
            if (!IsReady) return;
            if (_playing)
            {
                _time += UnityEngine.Time.unscaledDeltaTime * _speed;
                if (_time >= Duration)
                {
                    if (Loop)
                    {
                        _time = 0;
                        foreach (var t in _tracks) t.LastSeekTarget = double.NaN;
                    }
                    else
                    {
                        _time = Duration;
                        _playing = false;
                    }
                }
            }
            bool native = _playing && _speed >= NativeSpeedThreshold;
            float now = UnityEngine.Time.unscaledTime;
            foreach (var t in _tracks)
            {
                Follow(t, native, now);
                CopyCells(t);
            }
        }

        // A stitched file: each camera's cell of the decoded frame into its own texture.
        private static void CopyCells(SwingPlaybackTrack t)
        {
            foreach (var v in t.Views)
            {
                if (v.Texture == t.Texture) continue;
                var cell = UvcGrid.CellUvRect(v.Camera.cell);
                Graphics.Blit(t.Texture, v.Texture, cell.size, cell.position);
            }
        }

        // Moves one player to the timeline: playing natively, or paused and seeked.
        private void Follow(SwingPlaybackTrack t, bool native, float now)
        {
            var vp = t.Player;
            if (t.Seeking && now - t.SeekStartedAt > SeekTimeout) t.Seeking = false;  // no callback came
            double frame = 1.0 / Math.Max(1, t.Camera.fps);
            double local = _time - t.Offset;
            double last = Math.Max(0, t.Length - frame);
            bool outside = local < 0 || local > last;  // before the file's first or after its last frame
            double target = Math.Max(0, Math.Min(last, local));

            if (native && !outside)
            {
                if (Math.Abs(vp.playbackSpeed - _speed) > 0.001f) vp.playbackSpeed = _speed;
                bool forced = double.IsNaN(t.LastSeekTarget);
                if (!vp.isPlaying)
                {
                    SeekTo(t, target, now);
                    vp.Play();
                }
                else if (!t.Seeking && (forced || Math.Abs(vp.time - target) > 2 * frame))
                {
                    SeekTo(t, target, now);
                }
                return;
            }

            if (vp.isPlaying) vp.Pause();
            if (t.Seeking) return;
            if (double.IsNaN(t.LastSeekTarget) || Math.Abs(t.LastSeekTarget - target) >= frame / 2)
            {
                SeekTo(t, target, now);
            }
        }

        private static void SeekTo(SwingPlaybackTrack t, double target, float now)
        {
            t.Player.time = target;
            t.LastSeekTarget = target;
            t.Seeking = true;
            t.SeekStartedAt = now;
        }

        private void OnDestroy() => Unload();
    }
}
