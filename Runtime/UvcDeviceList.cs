using System;
using System.Collections.Generic;
using Lulu.UvcCamera.Native;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// Reads the native device snapshot into managed types. Plain class (no MonoBehaviour)
    /// so EditMode tests can use it. Safe from any thread: reads are serialized, because a
    /// read refreshes the snapshot and then fetches it by index, and two interleaved reads
    /// could mix entries of two snapshots. The manager reads on a worker thread
    /// (<see cref="UvcDeviceRefresher"/>) and, for an explicit RefreshDevices, on the main thread.
    /// </summary>
    internal static unsafe class UvcDeviceList
    {
        // The snapshot only changes on the next refresh, but another refresh (e.g. from a
        // second manager) could replace it between the count query and the fetch.
        private const int MaxAttempts = 3;
        private static readonly object s_readLock = new object();

        /// <summary>Takes a new snapshot. Returns the HRESULT; on success fills `devices`.</summary>
        public static int Read(List<UvcDeviceInfo> devices)
        {
            lock (s_readLock) return ReadLocked(devices);
        }

        private static int ReadLocked(List<UvcDeviceInfo> devices)
        {
            devices.Clear();
            int hr = UvcNative.UvcCam_RefreshDevices(out int count);
            if (UvcResult.Failed(hr)) return hr;

            for (int i = 0; i < count; i++)
            {
                UvcDeviceInfoNative n;
                hr = UvcNative.UvcCam_GetDeviceInfo(i, &n);
                if (hr == UvcResult.E_BOUNDS) break;      // replaced by a smaller snapshot
                if (UvcResult.Failed(hr)) continue;       // e.g. symlink too long: skip it

                var info = new UvcDeviceInfo
                {
                    Symlink = UvcText.FromFixed(n.symlink, 512),
                    Name = UvcText.FromFixed(n.name, 128),
                    Location = UvcText.FromFixed(n.location, 256),
                    Serial = UvcText.FromFixed(n.serial, 64),
                    SerialIsUnique = n.serialIsUnique != 0,
                    Vid = n.vid,
                    Pid = n.pid,
                    IsOpen = n.isOpen != 0,
                    Modes = ReadModes(i),
                    Controls = ReadControls(i),
                };
                devices.Add(info);
            }
            return UvcResult.S_OK;
        }

        private static UvcMode[] ReadModes(int index)
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                int hr = UvcNative.UvcCam_GetModes(index, null, 0, out int total);
                if (hr != UvcResult.S_OK && hr != UvcResult.E_INSUFFICIENT_BUFFER) return Array.Empty<UvcMode>();
                if (total <= 0) return Array.Empty<UvcMode>();
                var native = new UvcModeNative[total];
                fixed (UvcModeNative* p = native)
                {
                    hr = UvcNative.UvcCam_GetModes(index, p, total, out total);
                }
                if (hr == UvcResult.E_INSUFFICIENT_BUFFER) continue;
                if (UvcResult.Failed(hr)) return Array.Empty<UvcMode>();
                var modes = new UvcMode[total];
                for (int m = 0; m < total; m++)
                {
                    modes[m] = new UvcMode
                    {
                        Fourcc = native[m].fourcc,
                        Width = native[m].width,
                        Height = native[m].height,
                        FpsNumerator = native[m].fpsNumerator,
                        FpsDenominator = native[m].fpsDenominator,
                    };
                }
                return modes;
            }
            return Array.Empty<UvcMode>();
        }

        private static UvcControlInfo[] ReadControls(int index)
        {
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                int hr = UvcNative.UvcCam_GetControls(index, null, 0, out int total);
                if (hr != UvcResult.S_OK && hr != UvcResult.E_INSUFFICIENT_BUFFER) return Array.Empty<UvcControlInfo>();
                if (total <= 0) return Array.Empty<UvcControlInfo>();
                var native = new UvcControlInfoNative[total];
                fixed (UvcControlInfoNative* p = native)
                {
                    hr = UvcNative.UvcCam_GetControls(index, p, total, out total);
                }
                if (hr == UvcResult.E_INSUFFICIENT_BUFFER) continue;
                if (UvcResult.Failed(hr)) return Array.Empty<UvcControlInfo>();
                var controls = new UvcControlInfo[total];
                for (int c = 0; c < total; c++) controls[c] = FromNative(native[c]);
                return controls;
            }
            return Array.Empty<UvcControlInfo>();
        }

        internal static UvcControlInfo FromNative(in UvcControlInfoNative n) =>
            new UvcControlInfo((UvcControl)n.control, n.minimum, n.maximum, n.step, n.defaultValue,
                               n.currentValue, n.flags);
    }
}
