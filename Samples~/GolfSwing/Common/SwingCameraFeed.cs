using System;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// One live camera of the rig: the open camera, its live texture and its frame history.
    /// Every frame the texture receives is also copied into <see cref="Ring"/>, so a swing can
    /// be cut from it after the impact. Main thread only (it is driven by
    /// <see cref="SwingCameraRig"/>).
    /// </summary>
    public sealed class SwingCameraFeed : IDisposable
    {
        private UvcFrameRing _ring;

        internal SwingCameraFeed(SwingCameraSlot slot, UvcDeviceInfo device, ICameraSource camera, float ringSeconds)
        {
            Slot = slot;
            Device = device;
            Camera = camera;
            Texture = new UvcCameraTexture(camera);
            Texture.FrameReceived += OnFrame;
            _ring = NewRing(ringSeconds);
        }

        /// <summary>The settings this camera was opened with (mirror, rotation and offset may change).</summary>
        public SwingCameraSlot Slot { get; internal set; }
        public UvcDeviceInfo Device { get; }
        public ICameraSource Camera { get; }
        public UvcCameraTexture Texture { get; }

        /// <summary>The newest frame as RGB, top row at the top.</summary>
        public RenderTexture LiveTexture => Texture.Texture;

        public UvcFrameRing Ring => _ring;
        public float RingSeconds { get; private set; }

        public string Symlink => Camera.Symlink;
        public UvcFormatInfo Format => Camera.Format;

        /// <summary>A one-line status for the UI, e.g. "Running · 30.0 fps".</summary>
        public string StatusText
        {
            get
            {
                var state = Camera.State;
                if (state != UvcCameraState.Running) return state.ToString();
                return $"{Camera.Stats.MeasuredFps:0.0} fps" + (Texture.FramesMissed > 0 ? $" · {Texture.FramesMissed} missed" : "");
            }
        }

        public bool IsHealthy
        {
            get
            {
                var s = Camera.State;
                return s == UvcCameraState.Running || s == UvcCameraState.Warming || s == UvcCameraState.Opening;
            }
        }

        internal void Update() => Texture.Update();

        /// <summary>
        /// Replaces the history with one sized for <paramref name="seconds"/>. The old ring is
        /// freed once a recorder still reading it lets go.
        /// </summary>
        internal void ResizeRing(float seconds)
        {
            if (Mathf.Approximately(seconds, RingSeconds)) return;
            var old = _ring;
            _ring = NewRing(seconds);
            old.Dispose();
        }

        private UvcFrameRing NewRing(float seconds)
        {
            RingSeconds = seconds;
            int bytes = Math.Max(Format.MaxByteCount, Format.Width * Format.Height * 3 / 2);
            return new UvcFrameRing(UvcFrameRing.CapacityFor(seconds, Math.Max(1, Slot.fps)), bytes);
        }

        private void OnFrame(in UvcFrame frame) => _ring.Write(frame);

        public void Dispose()
        {
            Texture.FrameReceived -= OnFrame;
            Texture.Dispose();
            Camera.Dispose();
            _ring.Dispose();  // deferred while a recorder still reads it
        }
    }
}
