using System;
using System.Collections.Generic;
using Lulu.UvcCamera.Native;
using UnityEngine;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// Device list and camera lifetime. Call <see cref="RefreshDevices"/> and
    /// <see cref="Open"/> from the main thread; frames are pulled from each camera on any
    /// thread. Every camera is closed on OnDestroy, before a domain reload and on quit, so
    /// no capture thread outlives the scripts that use it.
    /// </summary>
    public sealed class UvcCameraManager : MonoBehaviour, ICameraManager
    {
        public const int MaxCameras = 3;

        [Tooltip("Lines from the DLL below this level are not shown in the console.")]
        [SerializeField] private UvcLogLevel _logLevel = UvcLogLevel.Info;

        [Tooltip("Poll the DLL's device watcher every frame and refresh the device list when a camera " +
                 "is plugged in or removed. Off: call PollDeviceEvents or RefreshDevices yourself.")]
        [SerializeField] private bool _watchDevices = true;

        private const int DeviceRemovedKind = 2;  // UVC_DEVICE_REMOVED

        private readonly List<UvcDeviceInfo> _devices = new List<UvcDeviceInfo>();
        private readonly List<UvcDeviceInfo> _scratch = new List<UvcDeviceInfo>();
        // Cameras may be disposed from any thread, so the open list is locked.
        private readonly object _openLock = new object();
        private readonly List<UvcCamera> _open = new List<UvcCamera>();
        // Symlinks the watcher reported removed since the last refresh started (see
        // UvcDeviceDiff), and those of the refresh running now.
        private readonly List<string> _bounced = new List<string>();
        private readonly List<string> _bouncedInFlight = new List<string>();
        private readonly UvcDeviceRefresher _refresher = new UvcDeviceRefresher();
        private bool _refreshAgain;  // a change arrived while a refresh was running
        // Bumped by every synchronous RefreshDevices: a background result started before it
        // is older than the list it would replace, so it is dropped.
        private int _generation;
        private int _inFlightGeneration;
        private long _listVersion = -1;
        private bool _watchFailureLogged;

        public IReadOnlyList<UvcDeviceInfo> Devices => _devices;

        /// <summary>A background refresh (from a device event or <see cref="RefreshDevicesAsync"/>) is running.</summary>
        public bool IsRefreshing => _refresher.IsBusy;
        public event Action<UvcDeviceInfo> DeviceAdded;
        public event Action<string> DeviceRemoved; // symlink

        public bool WatchDevices
        {
            get => _watchDevices;
            set => _watchDevices = value;
        }

        /// <summary>A copy of the cameras opened through this manager and not yet closed.</summary>
        public IReadOnlyList<UvcCamera> OpenCameras
        {
            get { lock (_openLock) return _open.ToArray(); }
        }

        private void Awake()
        {
            int version = UvcNative.UvcCam_GetApiVersion();
            if (version != UvcNative.ApiVersion)
            {
                enabled = false;
                throw new InvalidOperationException(
                    $"UvcCamera.dll API version {version} does not match bindings version {UvcNative.ApiVersion}.");
            }
            UvcLog.MinimumLevel = _logLevel;
            UvcLog.Install();
            Application.quitting += CloseAll;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
#endif
            // Read the version first, so a change during the first refresh is picked up next frame.
            if (UvcNative.UvcCam_GetDeviceListVersion(out long listVersion) == UvcResult.S_OK) _listVersion = listVersion;
            RefreshDevices();
        }

        private void OnDestroy()
        {
            Application.quitting -= CloseAll;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
#endif
            CloseAll();
        }

#if UNITY_EDITOR
        // After a reload no script can reach a frame borrowed before it, so its buffer and
        // the closed camera's pool stay allocated until the Editor restarts. Say so.
        private void OnBeforeAssemblyReload()
        {
            CloseAll();
            try
            {
                var counts = UvcDiagnostics.GetResourceCounts();
                if (counts.BorrowedFrames > 0)
                {
                    Debug.LogWarning($"[UvcCamera] {counts.BorrowedFrames} frame(s) still borrowed at a domain reload: " +
                                     $"{counts.PoolBytes / (1024 * 1024)} MB of frame pools stay allocated until the " +
                                     "Editor restarts. Dispose every UvcFrame (UvcCameraTexture.Dispose releases its own).");
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }
#endif

        private void Update()
        {
            ApplyFinishedRefresh();
            if (_watchDevices) PollDeviceEvents();
            if (_refreshAgain && !_refresher.IsBusy) RefreshDevicesAsync();
        }

        /// <summary>
        /// Drains the DLL's device events (debounced plug/unplug, from its device watcher)
        /// and, if a camera came or went, starts a background refresh
        /// (<see cref="RefreshDevicesAsync"/>). When it finishes, a later Update applies it
        /// and raises DeviceAdded / DeviceRemoved on the main thread. A camera unplugged and
        /// plugged back in is reported removed and added again, so an app can reopen a camera
        /// whose session went Lost. Runs every frame while <see cref="WatchDevices"/> is on.
        /// Main thread. Returns true if a change was seen.
        /// </summary>
        public unsafe bool PollDeviceEvents()
        {
            bool changed = false;
            UvcDeviceEventNative e;
            int hr;
            while ((hr = UvcNative.UvcCam_PollDeviceEvent(&e)) == UvcResult.S_OK)
            {
                changed = true;
                if (e.kind == DeviceRemovedKind) _bounced.Add(UvcText.FromFixed(e.symlink, 512));
            }
            if (UvcResult.Failed(hr))
            {
                if (!_watchFailureLogged)
                {
                    _watchFailureLogged = true;
                    Debug.LogWarning($"[UvcCamera] device watcher unavailable: {UvcResult.Describe(hr)} (0x{hr:X8}); " +
                                     "call RefreshDevices to update the list");
                }
                return false;
            }
            // The version also moves when queued events were dropped: resync with a refresh.
            if (UvcNative.UvcCam_GetDeviceListVersion(out long version) == UvcResult.S_OK && version != _listVersion)
            {
                _listVersion = version;
                changed = true;
            }
            if (!changed) return false;
            RefreshDevicesAsync();
            return true;
        }

        /// <summary>
        /// Takes a new device snapshot on a worker thread; a later Update applies it on the
        /// main thread and raises DeviceAdded / DeviceRemoved. If a refresh is already running,
        /// one more runs after it (so a change during it is not missed). Main thread.
        /// </summary>
        public void RefreshDevicesAsync()
        {
            if (_refresher.IsBusy)
            {
                _refreshAgain = true;
                return;
            }
            _refreshAgain = false;
            _inFlightGeneration = _generation;
            _bouncedInFlight.AddRange(_bounced);
            _bounced.Clear();
            if (!_refresher.Start())
            {
                _bounced.AddRange(_bouncedInFlight);  // try again next frame
                _bouncedInFlight.Clear();
                _refreshAgain = true;
            }
        }

        private void ApplyFinishedRefresh()
        {
            if (!_refresher.TryTake(out var devices, out int hr)) return;
            if (_inFlightGeneration != _generation)
            {
                // A synchronous refresh ran meanwhile and already reported its bounced
                // cameras; this result may be older than the list. Drop it and look again.
                _bouncedInFlight.Clear();
                _refreshAgain = true;
                return;
            }
            if (UvcResult.Failed(hr))
            {
                Debug.LogWarning($"[UvcCamera] device refresh failed: {UvcResult.Describe(hr)} (0x{hr:X8})");
                _bounced.AddRange(_bouncedInFlight);  // keep them for the next refresh
                _bouncedInFlight.Clear();
                return;
            }
            Apply(devices, _bouncedInFlight);
            _bouncedInFlight.Clear();
        }

        /// <summary>
        /// Takes a new device snapshot now, on the calling (main) thread, and raises
        /// DeviceAdded / DeviceRemoved for the difference to the previous one, keyed by symlink.
        /// It briefly opens each camera to read modes and controls (tens of milliseconds per
        /// camera), so it blocks the frame: Awake uses it once so <see cref="Devices"/> is
        /// filled right away; device events use <see cref="RefreshDevicesAsync"/>.
        /// </summary>
        public void RefreshDevices()
        {
            int hr = UvcDeviceList.Read(_scratch);
            if (UvcResult.Failed(hr))
            {
                Debug.LogWarning($"[UvcCamera] RefreshDevices failed: {UvcResult.Describe(hr)} (0x{hr:X8})");
                return;
            }
            var bounced = new List<string>(_bounced);
            bounced.AddRange(_bouncedInFlight);  // a background refresh in flight is now stale
            _bounced.Clear();
            _bouncedInFlight.Clear();
            _generation++;
            Apply(_scratch, bounced);
            _scratch.Clear();
        }

        // Replaces the device list with `now` and raises the events. Main thread.
        private void Apply(List<UvcDeviceInfo> now, List<string> bounced)
        {
            var removed = new List<string>();
            var added = new List<UvcDeviceInfo>();
            UvcDeviceDiff.Compute(_devices, now, bounced, removed, added);
            _devices.Clear();
            _devices.AddRange(now);
            foreach (var symlink in removed) DeviceRemoved?.Invoke(symlink);
            foreach (var info in added) DeviceAdded?.Invoke(info);
        }

        /// <summary>
        /// Opens a camera by symlink (never by index: indexes shift on plug/unplug).
        /// The mode's frame rate is the delivered rate: a faster native mode is thinned down to
        /// it (see <see cref="UvcMode.WithFps"/>).
        /// warmupMs: <see cref="UvcWarmup.Default"/> (0, 1000 ms), <see cref="UvcWarmup.Off"/>, or
        /// 1..10000. During warm-up the camera is <see cref="UvcCameraState.Warming"/> and
        /// delivers no frames until that time has passed after its first sample.
        /// Throws <see cref="UvcException"/> on failure.
        /// </summary>
        public ICameraSource Open(string symlink, UvcMode mode, UvcPixelFormat format = UvcPixelFormat.NV12,
                                  int queueCapacity = 0, int warmupMs = UvcWarmup.Default)
        {
            if (string.IsNullOrEmpty(symlink)) throw new ArgumentException("symlink is empty", nameof(symlink));
            lock (_openLock)
            {
                if (_open.Count >= MaxCameras) throw new UvcException("Open", UvcResult.E_TOO_MANY_CAMERAS);
            }

            var p = new UvcOpenParamsNative
            {
                width = mode.Width,
                height = mode.Height,
                fpsNumerator = mode.FpsNumerator,
                fpsDenominator = mode.FpsDenominator,
                sourceFourcc = mode.Fourcc,
                outputFormat = (int)format,
                queueCapacity = queueCapacity,
                warmupMs = warmupMs,
            };
            int hr = UvcNative.UvcCam_Open(symlink, in p, out ulong handle);
            if (UvcResult.Failed(hr)) throw new UvcException("Open", hr);

            var cam = new UvcCamera(symlink, handle, Forget);
            lock (_openLock) _open.Add(cam);
            return cam;
        }

        /// <summary>Closes every camera opened through this manager (and stops a running sync test).</summary>
        public void CloseAll()
        {
            UvcSyncTest.Cancel();
            UvcCamera[] cameras;
            lock (_openLock)
            {
                cameras = _open.ToArray();
                _open.Clear();
            }
            // Dispose outside the lock: Close joins the camera's capture thread.
            foreach (var cam in cameras) cam.Dispose();
        }

        private void Forget(UvcCamera cam)
        {
            lock (_openLock) _open.Remove(cam);
        }
    }
}
