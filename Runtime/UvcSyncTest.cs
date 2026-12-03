using System;
using System.Collections.Generic;
using Lulu.UvcCamera.Native;

namespace Lulu.UvcCamera
{
    /// <summary>State of the sync test (values match UvcSyncState in uvccam.h).</summary>
    public enum UvcSyncState { Idle = 0, Aiming = 1, Measuring = 2, Done = 3, Failed = 4, Cancelled = 5 }

    public readonly struct UvcSyncStatus
    {
        public readonly UvcSyncState State;
        /// <summary>0..100 while measuring.</summary>
        public readonly int Progress;
        /// <summary>The failure (an HRESULT) when <see cref="State"/> is Failed.</summary>
        public readonly int LastResult;

        internal UvcSyncStatus(UvcSyncState state, int progress, int lastResult)
        {
            State = state;
            Progress = progress;
            LastResult = lastResult;
        }

        public bool IsRunning => State == UvcSyncState.Aiming || State == UvcSyncState.Measuring;
        public bool IsFinished => State == UvcSyncState.Done || State == UvcSyncState.Failed || State == UvcSyncState.Cancelled;
    }

    /// <summary>
    /// One camera's sync-test result. Offsets are the frame time at the 50% brightness
    /// crossing minus the vblank of the display flip. They include the monitor's latency,
    /// half its scanout and half the exposure, which are the same for every camera filming
    /// the same monitor: compare cameras (<see cref="RelativeMs"/>), not against zero.
    /// </summary>
    public readonly struct UvcSyncResult
    {
        public readonly UvcCamera Camera;
        /// <summary>Flips measured; 0 means this camera did not see the flashes.</summary>
        public readonly int Flips;
        public readonly int FlipsSkipped;
        /// <summary>Mean offset of <see cref="UvcFrame.QpcTimestamp"/> (with the camera's current offset applied).</summary>
        public readonly double OffsetMs;
        public readonly double SdMs;
        public readonly double Ci95Ms;
        /// <summary>The same for the Media Foundation sample time (<see cref="UvcFrame.DeviceTimestamp"/>).</summary>
        public readonly double MfOffsetMs;
        public readonly double MfSdMs;
        /// <summary><see cref="OffsetMs"/> minus the first camera's.</summary>
        public readonly double RelativeMs;
        public readonly double Contrast;
        /// <summary>Value for <see cref="UvcCamera.TimestampOffsetTicks"/> that aligns this camera with the first.</summary>
        public readonly long SuggestedTimestampOffset;

        internal UvcSyncResult(UvcCamera camera, in UvcSyncResultNative n)
        {
            Camera = camera;
            Flips = n.flips;
            FlipsSkipped = n.flipsSkipped;
            OffsetMs = n.offsetMs;
            SdMs = n.sdMs;
            Ci95Ms = n.ci95Ms;
            MfOffsetMs = n.mfOffsetMs;
            MfSdMs = n.mfSdMs;
            RelativeMs = n.relativeMs;
            Contrast = n.contrast;
            SuggestedTimestampOffset = n.suggestedTimestampOffset;
        }

        public bool Measured => Flips > 0;

        public override string ToString() =>
            Measured
                ? $"{Flips} flips: offset {OffsetMs:+0.00;-0.00} ms (sd {SdMs:0.00}, ±{Ci95Ms:0.00}), " +
                  $"vs first camera {RelativeMs:+0.00;-0.00} ms, MF time {MfOffsetMs:+0.00;-0.00} ms"
                : $"did not see the flashes (contrast {Contrast:0})";
    }

    /// <summary>
    /// Measures each camera's timestamp offset against a visual reference and aligns
    /// cameras. <see cref="Start"/> opens a top-most full-screen window (run by the DLL) on
    /// the primary monitor that flips between black and white; point every camera at it.
    /// Poll <see cref="Status"/> (e.g. each frame) until it is finished, read
    /// <see cref="GetResults"/>, then <see cref="ApplySuggestedOffsets"/> to align the
    /// cameras with the first one. Run it again to check what is left.
    /// <para>
    /// Cameras must be open with NV12 or BGRA32 output. They keep delivering frames during
    /// the test. One test at a time; <see cref="UvcCameraManager.CloseAll"/> cancels it.
    /// Safe from any thread.
    /// </para>
    /// </summary>
    public static class UvcSyncTest
    {
        private static readonly object s_lock = new object();
        private static UvcCamera[] s_cameras = Array.Empty<UvcCamera>();

        /// <param name="cameras">1-3 open cameras; results come back in this order.</param>
        /// <param name="measureMs">Recording time once every camera sees the flashes (5000..600000).</param>
        /// <param name="aimTimeoutMs">How long to wait for every camera to see the flashes (1000..600000).</param>
        /// <param name="minContrast">Brightness levels between dark and bright that count as seeing the flashes; 0 = default (40).</param>
        public static unsafe void Start(IReadOnlyList<UvcCamera> cameras, int measureMs = 30000, int aimTimeoutMs = 60000,
                                        int minContrast = 0)
        {
            if (cameras == null || cameras.Count == 0 || cameras.Count > UvcCameraManager.MaxCameras)
            {
                throw new ArgumentException($"1 to {UvcCameraManager.MaxCameras} cameras", nameof(cameras));
            }
            var handles = stackalloc ulong[cameras.Count];
            var copy = new UvcCamera[cameras.Count];
            for (int i = 0; i < cameras.Count; i++)
            {
                if (cameras[i] == null || cameras[i].IsDisposed) throw new ArgumentException("closed camera", nameof(cameras));
                handles[i] = cameras[i].Handle;
                copy[i] = cameras[i];
            }
            var p = new UvcSyncParamsNative { measureMs = measureMs, aimTimeoutMs = aimTimeoutMs, minContrast = minContrast };
            lock (s_lock)
            {
                int hr = UvcNative.UvcCam_SyncTestStart(handles, cameras.Count, in p);
                if (UvcResult.Failed(hr)) throw new UvcException("SyncTestStart", hr);
                s_cameras = copy;
            }
        }

        public static UvcSyncStatus Status
        {
            get
            {
                UvcNative.UvcCam_SyncTestGetStatus(out int state, out int progress, out int lastHr);
                return new UvcSyncStatus((UvcSyncState)state, progress, lastHr);
            }
        }

        /// <summary>Results of the last test, in the order the cameras were passed; empty unless it is Done.</summary>
        public static UvcSyncResult[] GetResults()
        {
            lock (s_lock)
            {
                var results = new List<UvcSyncResult>(s_cameras.Length);
                for (int i = 0; i < s_cameras.Length; i++)
                {
                    if (UvcNative.UvcCam_SyncTestGetResult(i, out var n) != UvcResult.S_OK) return Array.Empty<UvcSyncResult>();
                    results.Add(new UvcSyncResult(s_cameras[i], n));
                }
                return results.ToArray();
            }
        }

        /// <summary>Stops a running test and closes its window. False if none was running.</summary>
        public static bool Cancel() => UvcNative.UvcCam_SyncTestCancel() == UvcResult.S_OK;

        /// <summary>
        /// Sets each measured camera's <see cref="UvcCamera.TimestampOffsetTicks"/> to its
        /// suggested value, aligning it with the first camera. Returns how many were set.
        /// </summary>
        public static int ApplySuggestedOffsets(IReadOnlyList<UvcSyncResult> results)
        {
            int applied = 0;
            foreach (var r in results)
            {
                if (!r.Measured || r.Camera == null || r.Camera.IsDisposed) continue;
                r.Camera.TimestampOffsetTicks = r.SuggestedTimestampOffset;
                applied++;
            }
            return applied;
        }
    }
}
