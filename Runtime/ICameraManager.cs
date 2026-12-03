using System;
using System.Collections.Generic;

namespace Lulu.UvcCamera
{
    /// <summary>Camera information + opening cameras. Bind in the app's own DI scope.</summary>
    public interface ICameraManager
    {
        IReadOnlyList<UvcDeviceInfo> Devices { get; }
        event Action<UvcDeviceInfo> DeviceAdded;
        event Action<string> DeviceRemoved; // symlink

        ICameraSource Open(string symlink, UvcMode mode, UvcPixelFormat format = UvcPixelFormat.NV12, int queueCapacity = 0, int warmupMs = UvcWarmup.Default);
        void RefreshDevices();
    }
}
