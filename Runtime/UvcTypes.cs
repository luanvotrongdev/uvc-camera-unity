using System;
using System.Collections.Generic;

namespace Lulu.UvcCamera
{
    public enum UvcPixelFormat { Unknown = 0, NV12 = 1, BGRA32 = 2, MJPG = 3 }

    public enum UvcCameraState { Opening = 0, Running = 1, Lost = 2, Busy = 3, Blocked = 4, Closed = 5, Warming = 6 }

    /// <summary>Standard UVC controls (values match UvcControl in uvccam.h).</summary>
    public enum UvcControl
    {
        Brightness = 1, Contrast = 2, Hue = 3, Saturation = 4, Sharpness = 5, Gamma = 6,
        WhiteBalance = 7,          // kelvin
        BacklightCompensation = 8, Gain = 9,
        PowerLineFrequency = 10,   // 0 off, 1 = 50 Hz, 2 = 60 Hz, 3 auto
        Exposure = 101,            // log2 seconds: -6 = 1/64 s
        Focus = 102, Zoom = 103, Pan = 104, Tilt = 105, Iris = 106,
    }

    public static class UvcFourcc
    {
        public static uint Make(char a, char b, char c, char d) =>
            (uint)(byte)a | ((uint)(byte)b << 8) | ((uint)(byte)c << 16) | ((uint)(byte)d << 24);

        public static readonly uint MJPG = Make('M', 'J', 'P', 'G');
        public static readonly uint YUY2 = Make('Y', 'U', 'Y', '2');
        public static readonly uint NV12 = Make('N', 'V', '1', '2');

        public static string ToText(uint fourcc)
        {
            var chars = new char[4];
            for (int i = 0; i < 4; i++)
            {
                char c = (char)((fourcc >> (8 * i)) & 0xFF);
                chars[i] = c >= ' ' && c <= '~' ? c : '?';
            }
            return new string(chars);
        }
    }

    /// <summary>Values for the warmupMs argument of <c>Open</c> (UVC_WARMUP_* in uvccam.h).</summary>
    public static class UvcWarmup
    {
        /// <summary>0: the default warm-up, <see cref="DefaultMs"/>.</summary>
        public const int Default = 0;
        /// <summary>Deliver from the first sample.</summary>
        public const int Off = -1;
        public const int DefaultMs = 1000;
        public const int MaxMs = 10000;
    }

    /// <summary>A native camera mode (source format, size, frame rate).</summary>
    [Serializable]
    public struct UvcMode
    {
        public uint Fourcc;
        public int Width;
        public int Height;
        public int FpsNumerator;
        public int FpsDenominator;

        public double Fps => FpsDenominator > 0 ? (double)FpsNumerator / FpsDenominator : 0;

        public static UvcMode Mjpg(int width, int height, int fps) =>
            new UvcMode { Fourcc = UvcFourcc.MJPG, Width = width, Height = height, FpsNumerator = fps, FpsDenominator = 1 };

        /// <summary>
        /// This mode with another frame rate. Opening with a rate below the mode's own delivers
        /// frames at that rate: the DLL thins the faster stream by capture time, and thinned
        /// frames are neither counted nor numbered (no frame-id gaps).
        /// E.g. <c>mode.WithFps(30)</c> on a 60 fps mode.
        /// </summary>
        public UvcMode WithFps(int numerator, int denominator = 1)
        {
            var m = this;
            m.FpsNumerator = numerator;
            m.FpsDenominator = denominator;
            return m;
        }

        public override string ToString() => $"{UvcFourcc.ToText(Fourcc)} {Width}x{Height}@{Fps:0.##}";
    }

    /// <summary>One camera control, read-only, as of the last device refresh.</summary>
    public readonly struct UvcControlInfo
    {
        public readonly UvcControl Control;
        public readonly int Minimum;
        public readonly int Maximum;
        public readonly int Step;
        public readonly int DefaultValue;
        /// <summary>Only meaningful when <see cref="CurrentValid"/>.</summary>
        public readonly int CurrentValue;
        public readonly bool AutoSupported;
        public readonly bool ManualSupported;
        public readonly bool IsAuto;
        public readonly bool CurrentValid;

        internal UvcControlInfo(UvcControl control, int min, int max, int step, int def, int current, uint flags)
        {
            Control = control;
            Minimum = min;
            Maximum = max;
            Step = step;
            DefaultValue = def;
            CurrentValue = current;
            AutoSupported = (flags & Native.UvcControlFlags.AutoSupported) != 0;
            ManualSupported = (flags & Native.UvcControlFlags.ManualSupported) != 0;
            IsAuto = (flags & Native.UvcControlFlags.Auto) != 0;
            CurrentValid = (flags & Native.UvcControlFlags.CurrentValid) != 0;
        }

        public override string ToString() =>
            $"{Control} [{Minimum}..{Maximum}] default {DefaultValue}" +
            (CurrentValid ? $", now {CurrentValue}{(IsAuto ? " (auto)" : "")}" : "");
    }

    /// <summary>Camera information from the device list. Key by <see cref="Serial"/>.</summary>
    public sealed class UvcDeviceInfo
    {
        public string Symlink { get; internal set; }
        public string Name { get; internal set; }
        public string Location { get; internal set; }
        /// <summary>Empty unless Windows marks it unique (<see cref="SerialIsUnique"/>).</summary>
        public string Serial { get; internal set; }
        public bool SerialIsUnique { get; internal set; }
        public ushort Vid { get; internal set; }
        public ushort Pid { get; internal set; }
        /// <summary>Open in this process at the time of the refresh.</summary>
        public bool IsOpen { get; internal set; }
        public IReadOnlyList<UvcMode> Modes { get; internal set; } = Array.Empty<UvcMode>();
        public IReadOnlyList<UvcControlInfo> Controls { get; internal set; } = Array.Empty<UvcControlInfo>();

        public override string ToString() =>
            $"{Name} {Vid:x4}:{Pid:x4}" + (string.IsNullOrEmpty(Serial) ? "" : $" #{Serial}");
    }

    /// <summary>Geometry of the frames a camera delivers (fixed for the session).</summary>
    public readonly struct UvcFormatInfo
    {
        public readonly int Width;
        public readonly int Height;
        /// <summary>Bytes per row of the first plane (NV12: = Width; BGRA32: = Width * 4; MJPG: 0).</summary>
        public readonly int Stride;
        /// <summary>NV12 only: byte offset of the interleaved UV plane.</summary>
        public readonly int UvOffset;
        public readonly UvcPixelFormat PixelFormat;
        /// <summary>Size of one pool buffer; MJPG frames are smaller and vary.</summary>
        public readonly int MaxByteCount;

        internal UvcFormatInfo(int width, int height, int stride, int uvOffset, UvcPixelFormat format, int maxBytes)
        {
            Width = width;
            Height = height;
            Stride = stride;
            UvOffset = uvOffset;
            PixelFormat = format;
            MaxByteCount = maxBytes;
        }
    }

    public struct UvcCameraStats
    {
        public long Captured;
        public long Delivered;
        public long Dropped;
        public double MeasuredFps;
    }

    public sealed class UvcException : Exception
    {
        public int HResult32 { get; }
        public UvcException(string op, int hr) : base($"{op} failed: {Native.UvcResult.Describe(hr)} (0x{hr:X8})") { HResult32 = hr; }
    }
}
