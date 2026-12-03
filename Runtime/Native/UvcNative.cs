// 1:1 mirror of native/include/uvccam/uvccam.h. Change both in the same commit.
using System;
using System.Runtime.InteropServices;

namespace Lulu.UvcCamera.Native
{
    internal static class UvcResult
    {
        public const int S_OK = 0;
        public const int S_FALSE = 1;

        public const int E_BLOCKED_BY_PRIVACY = unchecked((int)0x80040201);
        public const int E_DEVICE_BUSY = unchecked((int)0x80040202);
        public const int E_DEVICE_LOST = unchecked((int)0x80040203);
        public const int E_MODE_NOT_FOUND = unchecked((int)0x80040204);
        public const int E_ALREADY_OPEN = unchecked((int)0x80040205);
        public const int E_INVALID_HANDLE = unchecked((int)0x80040206);
        public const int E_TOO_MANY_CAMERAS = unchecked((int)0x80040207);
        public const int E_NO_MEDIA_FOUNDATION = unchecked((int)0x80040208);
        public const int E_NO_FLASHES = unchecked((int)0x80040209);
        public const int E_BUSY = unchecked((int)0x800700AA);          // HRESULT_FROM_WIN32(ERROR_BUSY)
        public const int E_NOT_SUPPORTED = unchecked((int)0x80070032); // HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED)

        // Standard HRESULTs the DLL returns.
        public const int E_INVALIDARG = unchecked((int)0x80070057);
        public const int E_POINTER = unchecked((int)0x80004003);
        public const int E_BOUNDS = unchecked((int)0x8000000B);
        public const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
        public const int E_INSUFFICIENT_BUFFER = unchecked((int)0x8007007A); // HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER)
        public const int E_TIMEOUT = unchecked((int)0x800705B4);             // HRESULT_FROM_WIN32(ERROR_TIMEOUT)
        public const int E_NO_DATA = unchecked((int)0x800700E8);             // HRESULT_FROM_WIN32(ERROR_NO_DATA)
        public const int E_TOO_MANY_OPEN_FILES = unchecked((int)0x80070004); // HRESULT_FROM_WIN32(ERROR_TOO_MANY_OPEN_FILES)
        public const int E_ILLEGAL_METHOD_CALL = unchecked((int)0x8000000E);
        public const int E_ABORT = unchecked((int)0x80004004);
        public const int MF_E_TOPO_CODEC_NOT_FOUND = unchecked((int)0xC00D5212);

        public static bool Failed(int hr) => hr < 0;

        public static string Describe(int hr)
        {
            switch (hr)
            {
                case S_OK: return "ok";
                case E_BLOCKED_BY_PRIVACY: return "blocked by the camera privacy setting";
                case E_NO_FLASHES: return "no camera saw the flashes";
                case E_BUSY: return "a sync test is already running";
                case E_NOT_SUPPORTED: return "not supported for this output format (sync test needs NV12 or BGRA32)";
                case E_DEVICE_BUSY: return "camera busy in another app";
                case E_DEVICE_LOST: return "camera lost";
                case E_MODE_NOT_FOUND: return "mode not offered by the camera";
                case E_ALREADY_OPEN: return "already open in this process";
                case E_INVALID_HANDLE: return "invalid or closed camera handle";
                case E_TOO_MANY_CAMERAS: return "too many cameras open";
                case E_NO_MEDIA_FOUNDATION: return "Media Foundation not installed (Media Feature Pack)";
                case E_INVALIDARG: return "invalid argument";
                case E_BOUNDS: return "index out of range";
                case E_OUTOFMEMORY: return "out of memory";
                case E_TIMEOUT: return "timed out";
                case E_NO_DATA: return "no frames were written";
                case E_TOO_MANY_OPEN_FILES: return "too many encoders open";
                case E_ILLEGAL_METHOD_CALL: return "the encoder is already finished";
                case E_ABORT: return "aborted";
                case MF_E_TOPO_CODEC_NOT_FOUND: return "no H.264 encoder installed";
                default: return "error";
            }
        }
    }

    internal static unsafe class UvcText
    {
        // Fixed-size UTF-16 field -> string, never reading past `capacity` even if the
        // terminator were missing.
        public static string FromFixed(char* text, int capacity)
        {
            int length = 0;
            while (length < capacity && text[length] != '\0') length++;
            return new string(text, 0, length);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct UvcDeviceInfoNative
    {
        public fixed char symlink[512];
        public fixed char name[128];
        public fixed char location[256];
        public fixed char serial[64];
        public ushort vid;
        public ushort pid;
        public int modeCount;
        public int isOpen;
        public int serialIsUnique;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcModeNative
    {
        public uint fourcc;
        public int width;
        public int height;
        public int fpsNumerator;
        public int fpsDenominator;
    }

    // UvcControl values (uvccam.h).
    internal static class UvcControlId
    {
        public const int Brightness = 1;
        public const int Contrast = 2;
        public const int Hue = 3;
        public const int Saturation = 4;
        public const int Sharpness = 5;
        public const int Gamma = 6;
        public const int WhiteBalance = 7;
        public const int BacklightCompensation = 8;
        public const int Gain = 9;
        public const int PowerLineFrequency = 10;
        public const int Exposure = 101;
        public const int Focus = 102;
        public const int Zoom = 103;
        public const int Pan = 104;
        public const int Tilt = 105;
        public const int Iris = 106;
    }

    // UVC_CONTROL_FLAG_* (uvccam.h).
    internal static class UvcControlFlags
    {
        public const uint AutoSupported = 0x1;
        public const uint ManualSupported = 0x2;
        public const uint Auto = 0x4;
        public const uint CurrentValid = 0x8;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcControlInfoNative
    {
        public int control;
        public int minimum;
        public int maximum;
        public int step;
        public int defaultValue;
        public int currentValue;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcOpenParamsNative
    {
        public int width;
        public int height;
        public int fpsNumerator;
        public int fpsDenominator;
        public uint sourceFourcc;
        public int outputFormat;
        public int queueCapacity;
        public int warmupMs;      // 0 = default (1000 ms), -1 = off, else 1..10000
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcFormatNative
    {
        public int width;
        public int height;
        public int stride;
        public int uvOffset;
        public int pixelFormat;
        public int maxByteCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcStatsNative
    {
        public long captured;
        public long delivered;
        public long dropped;
        public double measuredFps;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UvcFrameNative
    {
        public byte* data;
        public long frameId;
        public long qpcTimestamp;
        public long deviceTimestamp;
        public ulong token;
        public int byteCount;
        public int width;
        public int height;
        public int stride;
        public int uvOffset;
        public int pixelFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcSyncParamsNative
    {
        public int measureMs;
        public int aimTimeoutMs;
        public int minContrast;
        public int reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcSyncResultNative
    {
        public ulong handle;
        public int flips;
        public int flipsSkipped;
        public double offsetMs;
        public double sdMs;
        public double ci95Ms;
        public double mfOffsetMs;
        public double mfSdMs;
        public double relativeMs;
        public double contrast;
        public long suggestedTimestampOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcResourceCountsNative
    {
        public int openHandles;
        public int sessions;
        public int captureThreads;
        public int framePools;
        public int borrowedFrames;
        public int encoders;  // API version 6 (was reserved)
        public long poolBytes;
    }

    // API version 6; flags and maxSpeedPercent API version 7 (were reserved).
    [StructLayout(LayoutKind.Sequential)]
    internal struct UvcEncoderParamsNative
    {
        public int width;
        public int height;
        public int fpsNumerator;
        public int fpsDenominator;
        public int bitrateKbps;
        public int keyframeInterval;
        public int flags;
        public int maxSpeedPercent;
    }

    // API version 7.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct UvcEncoderInfoNative
    {
        public int isHardware;
        public int vendorId;
        public long adapterLuid;
        public fixed char name[128];
        public fixed int reserved[4];
    }

    // API version 7: one camera's frame for UvcCam_EncoderWriteNv12Grid.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct UvcGridTileNative
    {
        public byte* data;  // NULL = a black cell
        public int byteCount;
        public int reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal unsafe struct UvcDeviceEventNative
    {
        public int kind;
        public fixed char symlink[512];
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void UvcLogFn(int level, ulong handle, IntPtr utf8Message);

    internal static unsafe class UvcNative
    {
        public const int ApiVersion = 7;
#if UNITY_IOS && !UNITY_EDITOR
        private const string Dll = "__Internal";  // linked into the app
#else
        private const string Dll = "UvcCamera";
#endif

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetApiVersion();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void UvcCam_SetLogCallback(UvcLogFn fn);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern long UvcCam_GetQpcFrequency();

        // API version 5.
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetResourceCounts(out UvcResourceCountsNative counts);

        // ---- 1. Camera information ----
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_RefreshDevices(out int count);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetDeviceInfo(int index, UvcDeviceInfoNative* info);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetModes(int index, UvcModeNative* modes, int max, out int count);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetControls(int index, UvcControlInfoNative* controls, int max, out int count);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetDeviceListVersion(out long version);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_PollDeviceEvent(UvcDeviceEventNative* evt);

        // ---- Sync test and timestamp calibration (API version 4) ----
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_SyncTestStart(ulong* handles, int count, in UvcSyncParamsNative p);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_SyncTestGetStatus(out int state, out int progress, out int lastHr);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_SyncTestGetResult(int index, out UvcSyncResultNative result);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_SyncTestCancel();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_SetTimestampOffset(ulong h, long qpcTicks);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetTimestampOffset(ulong h, out long qpcTicks);

        // ---- 2. Frames ----
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        public static extern int UvcCam_Open(string symlink, in UvcOpenParamsNative p, out ulong handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_Close(ulong handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetState(ulong handle, out int state, out int lastHr);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetFormat(ulong handle, out UvcFormatNative format);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_GetStats(ulong handle, out UvcStatsNative stats);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_AcquireNextFrame(ulong handle, UvcFrameNative* frame);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_AcquireLatestFrame(ulong handle, UvcFrameNative* frame);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_ReleaseFrame(ulong handle, ulong token);

        // ---- 3. Clip encoder (API version 6) ----
        public const int EncoderDefaultBitrateKbps = 12000;
        public const int EncoderDefaultKeyframeInterval = 15;
        public const int MaxEncoders = 8;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        public static extern int UvcCam_EncoderOpen(string path, in UvcEncoderParamsNative p, out ulong handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_EncoderWriteNv12(ulong handle, byte* data, int byteCount, long qpcTimestamp);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_EncoderFinish(ulong handle);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_EncoderClose(ulong handle);

        // API version 7.
        public const int EncoderFlagSoftwareOnly = 0x1;
        public const int EncoderFlagSerialOpen = 0x2;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_EncoderGetInfo(ulong handle, out UvcEncoderInfoNative info);

        public const int GridMaxTiles = 4;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int UvcCam_EncoderWriteNv12Grid(ulong handle, UvcGridTileNative* tiles, int count, long qpcTimestamp);
    }
}
