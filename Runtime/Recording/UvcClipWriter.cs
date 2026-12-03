using System;
using System.Threading;
using Lulu.UvcCamera.Native;

namespace Lulu.UvcCamera
{
    /// <summary>Settings for <see cref="UvcClipWriter.Open"/>.</summary>
    public struct UvcClipWriterSettings
    {
        /// <summary>Frame size; both even, 16 to 8192.</summary>
        public int Width;
        public int Height;
        /// <summary>Nominal rate, written to the file header and used as the last frame's
        /// duration. Frame times come from the timestamps of the frames written.</summary>
        public int FpsNumerator;
        public int FpsDenominator;
        /// <summary>0 = default (12000 kbit/s, about 1.5 MB per second at 1080p).</summary>
        public int BitrateKbps;
        /// <summary>Frames between key frames; 0 = default (15). Short intervals keep seeking
        /// and frame stepping in a video player cheap.</summary>
        public int KeyframeInterval;

        public static UvcClipWriterSettings For(UvcFormatInfo format, int fps) => new UvcClipWriterSettings
        {
            Width = format.Width, Height = format.Height, FpsNumerator = fps, FpsDenominator = 1,
        };
    }

    /// <summary>
    /// Encodes NV12 frames into one H.264 MP4 file with the DLL's clip encoder (hardware when
    /// the GPU has one, else the Windows software encoder). The file's first frame is at time
    /// 0; each frame lasts until the next one's timestamp, so dropped frames keep their gap.
    /// <para>
    /// Every member is safe from any thread. <see cref="Write(in UvcFrame)"/> blocks while the
    /// encoder's queue (8 frames) is full, so call it from a worker thread, not the main
    /// thread. Call <see cref="Finish"/> to complete the file; disposing without a successful
    /// Finish deletes the partial file. Dispose is idempotent.
    /// </para>
    /// </summary>
    public sealed unsafe class UvcClipWriter : IDisposable
    {
        private long _handle;  // 0 once disposed

        private UvcClipWriter(string path, ulong handle, in UvcClipWriterSettings settings)
        {
            Path = path;
            _handle = (long)handle;
            Settings = settings;
            FrameBytes = settings.Width * settings.Height * 3 / 2;
        }

        /// <summary>
        /// Creates (or overwrites) the MP4 at <paramref name="path"/>. Throws
        /// <see cref="UvcException"/> on failure (bad settings, a path that cannot be written,
        /// no H.264 encoder, or more than 8 encoders open at once).
        /// </summary>
        public static UvcClipWriter Open(string path, in UvcClipWriterSettings settings)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is empty", nameof(path));
            var p = new UvcEncoderParamsNative
            {
                width = settings.Width,
                height = settings.Height,
                fpsNumerator = settings.FpsNumerator,
                fpsDenominator = settings.FpsDenominator,
                bitrateKbps = settings.BitrateKbps,
                keyframeInterval = settings.KeyframeInterval,
            };
            int hr = UvcNative.UvcCam_EncoderOpen(path, in p, out ulong handle);
            if (UvcResult.Failed(hr)) throw new UvcException("EncoderOpen", hr);
            return new UvcClipWriter(path, handle, settings);
        }

        public string Path { get; }
        public UvcClipWriterSettings Settings { get; }

        /// <summary>Bytes of one NV12 frame: width × height × 3 / 2.</summary>
        public int FrameBytes { get; }

        /// <summary>Frames written so far.</summary>
        public int FramesWritten => Volatile.Read(ref _framesWritten);
        private int _framesWritten;

        public bool IsDisposed => Interlocked.Read(ref _handle) == 0;

        /// <summary>Writes one camera frame (NV12 output of the same size).</summary>
        public void Write(in UvcFrame frame)
        {
            if (frame.PixelFormat != UvcPixelFormat.NV12) throw new ArgumentException("frame is not NV12", nameof(frame));
            Write(frame.DataPointer, frame.ByteCount, frame.QpcTimestamp);
        }

        /// <summary>
        /// Writes one tightly packed NV12 frame (Y plane, then interleaved UV) of at least
        /// <see cref="FrameBytes"/> bytes, captured at <paramref name="qpcTimestamp"/>
        /// (<see cref="UvcClock"/> ticks). The data is copied before this returns. A timestamp
        /// not later than the previous frame's throws and writes nothing.
        /// </summary>
        public void Write(IntPtr data, int byteCount, long qpcTimestamp)
        {
            if (data == IntPtr.Zero) throw new ArgumentNullException(nameof(data));
            int hr = UvcNative.UvcCam_EncoderWriteNv12(Handle, (byte*)data, byteCount, qpcTimestamp);
            if (UvcResult.Failed(hr)) throw new UvcException("EncoderWriteNv12", hr);
            Interlocked.Increment(ref _framesWritten);
        }

        /// <summary>
        /// Encodes everything written and completes the file; blocks until it is on disk.
        /// Throws <see cref="UvcException"/> if no frame was written or encoding failed (the
        /// file is then deleted). Writes after Finish throw.
        /// </summary>
        public void Finish()
        {
            int hr = UvcNative.UvcCam_EncoderFinish(Handle);
            if (UvcResult.Failed(hr)) throw new UvcException("EncoderFinish", hr);
            Finished = true;
        }

        /// <summary>True once <see cref="Finish"/> succeeded: the file is complete.</summary>
        public bool Finished { get; private set; }

        private ulong Handle => (ulong)Interlocked.Read(ref _handle);

        /// <summary>Frees the encoder. Without a successful Finish the partial file is deleted.</summary>
        public void Dispose()
        {
            ulong h = (ulong)Interlocked.Exchange(ref _handle, 0);
            if (h != 0) UvcNative.UvcCam_EncoderClose(h);
        }
    }
}
