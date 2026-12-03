using System;
using Lulu.UvcCamera.Native;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// Disposable view of a frame borrowed from the native pool. No copy is made and no
    /// managed memory is allocated. Use or copy <see cref="Data"/>, then Dispose promptly:
    /// the pool is small, and frames held too long make the camera drop new ones.
    /// <para>
    /// Copies of the struct refer to the same frame. Disposing any copy releases it; a
    /// second Dispose is harmless (the DLL ignores an already-released token). In the
    /// Editor and development builds, reading <see cref="Data"/> after Dispose throws
    /// (per-frame AtomicSafetyHandle); in release players it is undefined, as with any
    /// disposed NativeArray.
    /// </para>
    /// The buffer stays valid until Dispose even if the camera is closed or unplugged first.
    /// </summary>
    public unsafe struct UvcFrame : IDisposable
    {
        private readonly ulong _handle;
        private readonly ulong _token;
        private readonly byte* _data;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
        private AtomicSafetyHandle _safety;
#endif

        public readonly int ByteCount;
        public readonly int Width;
        public readonly int Height;
        public readonly int Stride;
        public readonly int UvOffset;
        public readonly UvcPixelFormat PixelFormat;
        /// <summary>0 for the first frame after warm-up, +1 per captured frame; a gap means drops.</summary>
        public readonly long FrameId;
        /// <summary>Capture time in QPC ticks, shared by all cameras (see <see cref="UvcClock"/>).</summary>
        public readonly long QpcTimestamp;
        public readonly long DeviceTimestamp;

        internal UvcFrame(ulong handle, in UvcFrameNative f)
        {
            _handle = handle;
            _token = f.token;
            _data = f.data;
            ByteCount = f.byteCount;
            Width = f.width;
            Height = f.height;
            Stride = f.stride;
            UvOffset = f.uvOffset;
            PixelFormat = (UvcPixelFormat)f.pixelFormat;
            FrameId = f.frameId;
            QpcTimestamp = f.qpcTimestamp;
            DeviceTimestamp = f.deviceTimestamp;
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            _safety = AtomicSafetyHandle.Create();
#endif
        }

        /// <summary>False for a default (never acquired) frame.</summary>
        public bool IsValid => _data != null;

        /// <summary>Raw pointer to the borrowed buffer; valid until Dispose.</summary>
        public IntPtr DataPointer => (IntPtr)_data;

        /// <summary>A read-only NativeArray view of the borrowed buffer. Invalid after Dispose.</summary>
        public NativeArray<byte>.ReadOnly Data
        {
            get
            {
                if (_data == null) throw new InvalidOperationException("UvcFrame was never acquired.");
                var array = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<byte>(_data, ByteCount, Allocator.None);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                AtomicSafetyHandle.CheckReadAndThrow(_safety);  // throws once disposed
                NativeArrayUnsafeUtility.SetAtomicSafetyHandle(ref array, _safety);
#endif
                return array.AsReadOnly();
            }
        }

        public void Dispose()
        {
            if (_data == null) return;
            using var _ = UvcProfiler.Release.Auto();
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            // Copies share the handle: only the first Dispose releases it.
            if (AtomicSafetyHandle.IsHandleValid(_safety)) AtomicSafetyHandle.Release(_safety);
#endif
            UvcNative.UvcCam_ReleaseFrame(_handle, _token);
        }
    }

    /// <summary>The clock behind <see cref="UvcFrame.QpcTimestamp"/>.</summary>
    public static class UvcClock
    {
        private static readonly long s_frequency = UvcNative.UvcCam_GetQpcFrequency();

        /// <summary>Ticks per second.</summary>
        public static long Frequency => s_frequency;

        public static double ToSeconds(long qpcTicks) => s_frequency > 0 ? (double)qpcTicks / s_frequency : 0;

        /// <summary>Seconds to ticks of this clock.</summary>
        public static long FromSeconds(double seconds) => (long)(seconds * s_frequency);

        /// <summary>
        /// The current time on this clock: QueryPerformanceCounter (mach_absolute_time on iOS),
        /// the clock the native library stamps frames with. Use it to mark an event, such as a sensor trigger, on the same clock as
        /// <see cref="UvcFrame.QpcTimestamp"/>; subtract the sensor's latency if it reports late.
        /// Not <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>: under Unity's Mono that
        /// counts from another origin, days away from the frames' timestamps.
        /// </summary>
        public static long Now
        {
            get
            {
#if UNITY_IOS && !UNITY_EDITOR
                return (long)mach_absolute_time();
#else
                QueryPerformanceCounter(out long ticks);
                return ticks;
#endif
            }
        }

#if UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern ulong mach_absolute_time();
#else
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool QueryPerformanceCounter(out long ticks);
#endif
    }
}
