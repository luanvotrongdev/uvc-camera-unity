using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>One camera of the swing being replayed.</summary>
    public sealed class SwingPlaybackView
    {
        internal VideoPlayer Player;
        internal bool Prepared;
        internal bool Seeking;
        internal float SeekStartedAt;
        internal double LastSeekTarget = double.NaN;

        public SwingClipCamera Camera { get; internal set; }
        /// <summary>The camera's MP4.</summary>
        public string Path { get; internal set; }
        /// <summary>Where the decoded frames go. Black until the first frame is shown.</summary>
        public RenderTexture Texture { get; internal set; }
        public string RoleName => Camera.RoleName;
        public bool Mirror => Camera.mirror;
        public int Rotation => Camera.rotation;
        /// <summary>The file's time 0 on the swing's timeline.</summary>
        public double Offset => Camera.firstFrameOffsetSeconds;
        public double Length => Player != null && Player.length > 0 ? Player.length : Camera.lastFrameOffsetSeconds - Offset;
        public string Error { get; internal set; }
    }

    /// <summary>
    /// Replays a saved swing from every camera on one timeline (seconds from the swing's start;
    /// the impact is at <see cref="ImpactTime"/>). Each camera's MP4 plays in its own
    /// <see cref="VideoPlayer"/>, placed at its <see cref="SwingClipCamera.firstFrameOffsetSeconds"/>,
    /// so frames captured at the same moment show together.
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

        private readonly List<SwingPlaybackView> _views = new List<SwingPlaybackView>();
        private double _time;
        private bool _playing;
        private float _speed = 1f;
        private bool _readyRaised;

        public SwingClipInfo Clip { get; private set; }
        public IReadOnlyList<SwingPlaybackView> Views => _views;

        /// <summary>Every camera is prepared (or failed and was dropped).</summary>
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
            foreach (var cam in clip.cameras)
            {
                string path = clip.PathOf(cam);
                if (!File.Exists(path))
                {
                    Error?.Invoke($"{cam.RoleName}: {cam.file} is missing");
                    continue;
                }
                var go = new GameObject($"Replay {cam.RoleName}") { hideFlags = HideFlags.DontSave };
                go.transform.SetParent(transform, false);
                var rt = new RenderTexture(Mathf.Max(2, cam.width), Mathf.Max(2, cam.height), 0, RenderTextureFormat.ARGB32)
                {
                    name = $"Replay {cam.RoleName}",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                rt.Create();
                var vp = go.AddComponent<VideoPlayer>();
                vp.playOnAwake = false;
                vp.source = VideoSource.Url;
                vp.url = SwingPlatform.VideoUrl(path);
                vp.renderMode = VideoRenderMode.RenderTexture;
                vp.targetTexture = rt;
                vp.audioOutputMode = VideoAudioOutputMode.None;
                vp.isLooping = false;
                vp.skipOnDrop = true;
                vp.waitForFirstFrame = true;
                var view = new SwingPlaybackView { Camera = cam, Texture = rt, Player = vp, Path = path };
                vp.prepareCompleted += p => OnPrepared(view);
                vp.seekCompleted += p => view.Seeking = false;
                vp.errorReceived += (p, message) => OnPlayerError(view, message);
                _views.Add(view);
                maxFps = Math.Max(maxFps, cam.fps);
                duration = Math.Max(duration, cam.lastFrameOffsetSeconds + 1.0 / Math.Max(1, cam.fps));
                vp.Prepare();
            }
            Duration = duration;
            FrameStep = 1.0 / maxFps;
            if (_views.Count == 0) Error?.Invoke("this swing has no playable camera file");
        }

        /// <summary>Stops playback and frees the players and textures.</summary>
        public void Unload()
        {
            foreach (var v in _views)
            {
                if (v.Player != null)
                {
                    v.Player.Stop();
                    Destroy(v.Player.gameObject);
                }
                if (v.Texture != null)
                {
                    v.Texture.Release();
                    Destroy(v.Texture);
                }
            }
            _views.Clear();
            Clip = null;
            IsReady = false;
            _readyRaised = false;
            _playing = false;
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
            foreach (var v in _views) v.LastSeekTarget = double.NaN;  // seek now, even when playing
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

        private void OnPrepared(SwingPlaybackView view)
        {
            view.Prepared = true;
            CheckReady();
        }

        private void OnPlayerError(SwingPlaybackView view, string message)
        {
            view.Error = message;
            Error?.Invoke($"{view.RoleName}: {message}");
            if (!view.Prepared)
            {
                // Never going to play: drop it so the others can.
                _views.Remove(view);
                if (view.Player != null) Destroy(view.Player.gameObject);
                if (view.Texture != null)
                {
                    view.Texture.Release();
                    Destroy(view.Texture);
                }
                CheckReady();
            }
        }

        private void CheckReady()
        {
            foreach (var v in _views)
            {
                if (!v.Prepared) return;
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
                        foreach (var v in _views) v.LastSeekTarget = double.NaN;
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
            foreach (var v in _views) Follow(v, native, now);
        }

        // Moves one player to the timeline: playing natively, or paused and seeked.
        private void Follow(SwingPlaybackView v, bool native, float now)
        {
            var vp = v.Player;
            if (v.Seeking && now - v.SeekStartedAt > SeekTimeout) v.Seeking = false;  // no callback came
            double frame = 1.0 / Math.Max(1, v.Camera.fps);
            double local = _time - v.Offset;
            double last = Math.Max(0, v.Length - frame);
            bool outside = local < 0 || local > last;  // before this camera's first or after its last frame
            double target = Math.Max(0, Math.Min(last, local));

            if (native && !outside)
            {
                if (Math.Abs(vp.playbackSpeed - _speed) > 0.001f) vp.playbackSpeed = _speed;
                bool forced = double.IsNaN(v.LastSeekTarget);
                if (!vp.isPlaying)
                {
                    SeekTo(v, target, now);
                    vp.Play();
                }
                else if (!v.Seeking && (forced || Math.Abs(vp.time - target) > 2 * frame))
                {
                    SeekTo(v, target, now);
                }
                return;
            }

            if (vp.isPlaying) vp.Pause();
            if (v.Seeking) return;
            if (double.IsNaN(v.LastSeekTarget) || Math.Abs(v.LastSeekTarget - target) >= frame / 2)
            {
                SeekTo(v, target, now);
            }
        }

        private static void SeekTo(SwingPlaybackView v, double target, float now)
        {
            v.Player.time = target;
            v.LastSeekTarget = target;
            v.Seeking = true;
            v.SeekStartedAt = now;
        }

        private void OnDestroy() => Unload();
    }
}
