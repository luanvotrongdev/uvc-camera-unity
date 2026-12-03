using Lulu.UvcCamera.Native;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// What UvcCamera.dll holds right now, across the whole process. With every camera closed
    /// and every frame disposed, all counts are 0: anything else after a test, a scene change
    /// or a domain reload is a leak.
    /// </summary>
    public readonly struct UvcResourceCounts
    {
        /// <summary>Cameras opened and not yet closed.</summary>
        public readonly int OpenHandles;
        /// <summary>Session objects alive (an open camera, or one being closed).</summary>
        public readonly int Sessions;
        /// <summary>Capture threads running (one per open camera).</summary>
        public readonly int CaptureThreads;
        /// <summary>Frame pools alive, including those of closed cameras with frames still borrowed.</summary>
        public readonly int FramePools;
        /// <summary>Frames acquired and not yet disposed, in all pools.</summary>
        public readonly int BorrowedFrames;
        /// <summary>Memory held by the frame pools, in bytes.</summary>
        public readonly long PoolBytes;
        /// <summary>Clip encoders alive (<see cref="UvcClipWriter"/>s not yet disposed).</summary>
        public readonly int Encoders;

        internal UvcResourceCounts(in UvcResourceCountsNative c)
        {
            OpenHandles = c.openHandles;
            Sessions = c.sessions;
            CaptureThreads = c.captureThreads;
            FramePools = c.framePools;
            BorrowedFrames = c.borrowedFrames;
            PoolBytes = c.poolBytes;
            Encoders = c.encoders;
        }

        /// <summary>True when the DLL holds no camera, thread, pool, frame or encoder.</summary>
        public bool IsEmpty =>
            OpenHandles == 0 && Sessions == 0 && CaptureThreads == 0 && FramePools == 0 && BorrowedFrames == 0 &&
            Encoders == 0;

        public override string ToString() =>
            $"handles {OpenHandles}, sessions {Sessions}, threads {CaptureThreads}, pools {FramePools}, " +
            $"borrowed {BorrowedFrames}, pool memory {PoolBytes / (1024.0 * 1024.0):0.0} MB, encoders {Encoders}";
    }

    /// <summary>Leak checks for soak and reload tests. Safe from any thread.</summary>
    public static class UvcDiagnostics
    {
        /// <summary>
        /// The DLL's current resource counts. The counts are read one after another, so while
        /// a camera opens or closes on another thread they may disagree for a moment.
        /// Throws <see cref="UvcException"/> if the DLL refuses (it does not in practice).
        /// </summary>
        public static UvcResourceCounts GetResourceCounts()
        {
            int hr = UvcNative.UvcCam_GetResourceCounts(out var c);
            if (UvcResult.Failed(hr)) throw new UvcException("GetResourceCounts", hr);
            return new UvcResourceCounts(c);
        }
    }
}
