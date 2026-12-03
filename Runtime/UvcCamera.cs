using System;
using System.Threading;
using Lulu.UvcCamera.Native;
using Unity.Profiling;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// One open camera session. Create through <see cref="UvcCameraManager.Open"/>.
    /// Every member is safe from any thread. Dispose may race an acquire on another thread:
    /// the DLL rejects a closed handle, and a frame acquired just before Dispose stays valid
    /// and releasable (the DLL keeps its buffer until it is released).
    /// </summary>
    public sealed unsafe class UvcCamera : ICameraSource
    {
        // 0 once disposed. Read without a lock: a stale value only means one more call
        // with a closed handle, which the DLL answers with E_INVALID_HANDLE.
        private long _handle;
        private readonly Action<UvcCamera> _onDisposed;

        internal UvcCamera(string symlink, ulong handle, Action<UvcCamera> onDisposed)
        {
            Symlink = symlink;
            _handle = (long)handle;
            _onDisposed = onDisposed;
            if (UvcNative.UvcCam_GetFormat(handle, out var f) >= 0)
            {
                Format = new UvcFormatInfo(f.width, f.height, f.stride, f.uvOffset, (UvcPixelFormat)f.pixelFormat,
                                           f.maxByteCount);
            }
        }

        public string Symlink { get; }

        /// <summary>Geometry of every frame of this session.</summary>
        public UvcFormatInfo Format { get; }

        internal ulong Handle => (ulong)Interlocked.Read(ref _handle);
        public bool IsDisposed => Handle == 0;

        public UvcCameraState State
        {
            get
            {
                ulong h = Handle;
                if (h == 0 || UvcNative.UvcCam_GetState(h, out int state, out _) < 0) return UvcCameraState.Closed;
                return (UvcCameraState)state;
            }
        }

        /// <summary>The error behind Lost / Busy / Blocked (an HRESULT; 0 while healthy).</summary>
        public int LastResult
        {
            get
            {
                ulong h = Handle;
                if (h == 0 || UvcNative.UvcCam_GetState(h, out _, out int lastHr) < 0) return UvcResult.E_INVALID_HANDLE;
                return lastHr;
            }
        }

        public UvcCameraStats Stats
        {
            get
            {
                ulong h = Handle;
                if (h == 0 || UvcNative.UvcCam_GetStats(h, out var s) < 0) return default;
                return new UvcCameraStats
                {
                    Captured = s.captured, Delivered = s.delivered, Dropped = s.dropped, MeasuredFps = s.measuredFps,
                };
            }
        }

        /// <summary>
        /// Added to the <see cref="UvcFrame.QpcTimestamp"/> of every later frame (QPC ticks,
        /// at most one second either way), to align this camera with others. Set it from a
        /// <see cref="UvcSyncTest"/> result (<see cref="UvcSyncResult.SuggestedTimestampOffset"/>).
        /// Not persisted: store it (e.g. by camera serial) and set it again after each Open.
        /// Throws <see cref="UvcException"/> if the camera is closed or the value is out of range.
        /// </summary>
        public long TimestampOffsetTicks
        {
            get
            {
                int hr = UvcNative.UvcCam_GetTimestampOffset(Handle, out long ticks);
                return UvcResult.Failed(hr) ? 0 : ticks;
            }
            set
            {
                int hr = UvcNative.UvcCam_SetTimestampOffset(Handle, value);
                if (UvcResult.Failed(hr)) throw new UvcException("SetTimestampOffset", hr);
            }
        }

        public bool TryAcquireNext(out UvcFrame frame) => Acquire(latest: false, out frame);

        public bool TryAcquireLatest(out UvcFrame frame) => Acquire(latest: true, out frame);

        private bool Acquire(bool latest, out UvcFrame frame)
        {
            using var _ = UvcProfiler.Acquire.Auto();
            ulong h = Handle;
            UvcFrameNative f;
            if (h != 0)
            {
                int hr = latest ? UvcNative.UvcCam_AcquireLatestFrame(h, &f) : UvcNative.UvcCam_AcquireNextFrame(h, &f);
                if (hr == UvcResult.S_OK)
                {
                    frame = new UvcFrame(h, f);
                    return true;
                }
            }
            frame = default;
            return false;
        }

        /// <summary>Closes the camera. Idempotent; frames still held stay valid until disposed.</summary>
        public void Dispose()
        {
            ulong h = (ulong)Interlocked.Exchange(ref _handle, 0);
            if (h == 0) return;
            UvcNative.UvcCam_Close(h);
            _onDisposed?.Invoke(this);
        }
    }

    /// <summary>
    /// Profiler markers for the per-frame calls, so their cost shows in the Unity Profiler:
    /// UvcCam.Acquire (TryAcquireNext / TryAcquireLatest) and UvcCam.Release (UvcFrame.Dispose).
    /// </summary>
    internal static class UvcProfiler
    {
        public static readonly ProfilerMarker Acquire = new ProfilerMarker("UvcCam.Acquire");
        public static readonly ProfilerMarker Release = new ProfilerMarker("UvcCam.Release");
    }
}
