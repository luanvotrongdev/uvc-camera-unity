using System;
using System.Threading;
using Lulu.UvcCamera.Native;

namespace Lulu.UvcCamera
{
    /// <summary>Encoder options (<see cref="UvcClipWriterSettings.Flags"/>).</summary>
    [Flags]
    public enum UvcEncoderFlags
    {
        /// <summary>Hardware encoder when the PC has one, else the Windows software encoder.</summary>
        None = 0,
        /// <summary>Always the Windows software H.264 encoder: no GPU or display driver path,
        /// more CPU. iOS ignores it.</summary>
        SoftwareOnly = UvcNative.EncoderFlagSoftwareOnly,
        /// <summary>Creating and tearing down the encoder is serialised with every other writer
        /// that has this flag, so several cameras do not start GPU encoder sessions at the
        /// same instant.</summary>
        SerialOpen = UvcNative.EncoderFlagSerialOpen,
    }

    /// <summary>The encoder a <see cref="UvcClipWriter"/> uses (<see cref="UvcClipWriter.Encoder"/>).</summary>
    public readonly struct UvcEncoderInfo
    {
        internal unsafe UvcEncoderInfo(UvcEncoderInfoNative n)  // a copy: its buffer is fixed
        {
            IsHardware = n.isHardware != 0;
            VendorId = n.vendorId;
            AdapterLuid = n.adapterLuid;
            Name = UvcText.FromFixed(n.name, 128);
        }

        /// <summary>True for a GPU encoder (NVENC, Quick Sync, AMF), false for software.</summary>
        public bool IsHardware { get; }
        /// <summary>PCI vendor id of a hardware encoder (0x10DE NVIDIA, 0x8086 Intel, 0x1002
        /// AMD); 0 if unknown or software.</summary>
        public int VendorId { get; }
        /// <summary>LUID of the GPU adapter it runs on (LowPart in the low 32 bits); 0 if
        /// unknown or software.</summary>
        public long AdapterLuid { get; }
        /// <summary>The encoder's name, e.g. "NVIDIA H.264 Encoder MFT".</summary>
        public string Name { get; }

        public override string ToString() => IsHardware
            ? $"{Name} (hardware, vendor 0x{VendorId:X4}, adapter 0x{AdapterLuid:X})"
            : $"{Name} (software)";
    }

    /// <summary>
    /// One camera's frame for <see cref="UvcClipWriter.WriteGrid"/>: tightly packed NV12 of the
    /// writer's size. A default tile (no data) is a black cell.
    /// </summary>
    public readonly struct UvcGridTile
    {
        public UvcGridTile(IntPtr data, int byteCount)
        {
            Data = data;
            ByteCount = byteCount;
        }

        public IntPtr Data { get; }
        public int ByteCount { get; }
    }

    /// <summary>The 2x2 layout of <see cref="UvcClipWriter.WriteGrid"/>.</summary>
    public static class UvcGrid
    {
        /// <summary>Cells in the grid: tile i goes to cell i (0 top-left, 1 top-right,
        /// 2 bottom-left, 3 bottom-right).</summary>
        public const int MaxCells = UvcNative.GridMaxTiles;

        /// <summary>
        /// Where cell <paramref name="cell"/> lies in a texture of the grid video, in UV
        /// coordinates with v up (Unity's convention): for example as a RawImage.uvRect to show
        /// one camera of a stitched clip.
        /// </summary>
        public static UnityEngine.Rect CellUvRect(int cell)
        {
            if (cell < 0 || cell >= MaxCells) throw new ArgumentOutOfRangeException(nameof(cell));
            return new UnityEngine.Rect((cell % 2) * 0.5f, cell / 2 == 0 ? 0.5f : 0f, 0.5f, 0.5f);
        }

        /// <summary>A grid of width × height needs both to be multiples of 4 (whole NV12
        /// chroma pairs in every half-size cell).</summary>
        public static bool SizeOk(int width, int height) =>
            width > 0 && height > 0 && width % 4 == 0 && height % 4 == 0;
    }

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
        /// <summary>Encoder options; None = hardware when present.</summary>
        public UvcEncoderFlags Flags;
        /// <summary>
        /// Feeds frames to the encoder at most this many percent of real time, measured from the
        /// file's first frame: 150 = 1.5x. 0 = as fast as the encoder takes them; else 100 to
        /// 10000. Spreads the load of encoding a pre-roll from memory over time; a clip of
        /// pre + post seconds then takes about (pre + post) × 100 / MaxSpeedPercent seconds to
        /// finish instead of about post seconds. <see cref="UvcClipWriter.Write(in UvcFrame)"/>
        /// blocks longer while it waits.
        /// </summary>
        public int MaxSpeedPercent;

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

        private UvcClipWriter(string path, ulong handle, in UvcClipWriterSettings settings, in UvcEncoderInfo encoder)
        {
            Path = path;
            _handle = (long)handle;
            Settings = settings;
            Encoder = encoder;
            FrameBytes = settings.Width * settings.Height * 3 / 2;
        }

        /// <summary>
        /// Creates (or overwrites) the MP4 at <paramref name="path"/>. Throws
        /// <see cref="UvcException"/> on failure (bad settings such as a MaxSpeedPercent
        /// below 100, a path that cannot be written, no H.264 encoder, or more than 8
        /// encoders open at once).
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
                flags = (int)settings.Flags,
                maxSpeedPercent = settings.MaxSpeedPercent,
            };
            int hr = UvcNative.UvcCam_EncoderOpen(path, in p, out ulong handle);
            if (UvcResult.Failed(hr)) throw new UvcException("EncoderOpen", hr);
            var info = default(UvcEncoderInfo);
            if (!UvcResult.Failed(UvcNative.UvcCam_EncoderGetInfo(handle, out var n))) info = new UvcEncoderInfo(n);
            return new UvcClipWriter(path, handle, settings, info);
        }

        public string Path { get; }
        public UvcClipWriterSettings Settings { get; }

        /// <summary>The encoder chosen when the file was opened. Log it with each clip: it
        /// tells which GPU (or the CPU) did the work.</summary>
        public UvcEncoderInfo Encoder { get; }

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
        /// Writes one stitched frame: up to four camera frames, each scaled to half size into
        /// a 2x2 grid of the writer's size (tile i in cell i, see <see cref="UvcGrid"/>), and
        /// a missing or empty tile black. Each tile is a tightly packed NV12 frame of the
        /// writer's own width and height, so one encoder records every camera at the cost of
        /// one. Width and height must be multiples of 4. The data is copied before this
        /// returns; the timestamp rules are those of <see cref="Write(IntPtr, int, long)"/>.
        /// </summary>
        public void WriteGrid(ReadOnlySpan<UvcGridTile> tiles, long qpcTimestamp)
        {
            if (tiles.Length < 1 || tiles.Length > UvcGrid.MaxCells)
            {
                throw new ArgumentOutOfRangeException(nameof(tiles), "1 to 4 tiles");
            }
            var native = stackalloc UvcGridTileNative[UvcGrid.MaxCells];
            for (int i = 0; i < tiles.Length; i++)
            {
                native[i].data = (byte*)tiles[i].Data;
                native[i].byteCount = tiles[i].Data == IntPtr.Zero ? 0 : tiles[i].ByteCount;
                native[i].reserved = 0;
            }
            int hr = UvcNative.UvcCam_EncoderWriteNv12Grid(Handle, native, tiles.Length, qpcTimestamp);
            if (UvcResult.Failed(hr)) throw new UvcException("EncoderWriteNv12Grid", hr);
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
