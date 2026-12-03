using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// Opens the cameras the settings ask for and keeps them running: one
    /// <see cref="SwingCameraFeed"/> per enabled slot, matched to a connected camera by serial,
    /// USB location or symlink (<see cref="SwingCameraSlot.MatchScore"/>). Unplugged cameras
    /// are closed and reopened when they come back. Main thread only.
    /// <para>
    /// While <see cref="Locked"/> (a swing is being saved), <see cref="Apply"/> and reconnects
    /// wait, so no camera or history is replaced while the recorder reads it.
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SwingCameraRig : MonoBehaviour
    {
        [Tooltip("Leave empty to use (or add) a UvcCameraManager on this GameObject.")]
        [SerializeField] private UvcCameraManager _manager;

        private readonly List<SwingCameraFeed> _feeds = new List<SwingCameraFeed>();
        private readonly Dictionary<SwingCameraSlot, string> _slotStatus = new Dictionary<SwingCameraSlot, string>();
        private SwingSettings _settings = new SwingSettings();
        private bool _locked;
        private bool _applyPending;

        /// <summary>Open cameras, in slot order.</summary>
        public IReadOnlyList<SwingCameraFeed> Feeds => _feeds;

        /// <summary>The settings last applied.</summary>
        public SwingSettings Settings => _settings;

        public UvcCameraManager Manager
        {
            get
            {
                if (_manager == null)
                {
                    _manager = GetComponent<UvcCameraManager>();
                    if (_manager == null) _manager = gameObject.AddComponent<UvcCameraManager>();
                }
                return _manager;
            }
        }

        /// <summary>Raised after cameras were opened or closed.</summary>
        public event Action FeedsChanged;

        public bool Locked
        {
            get => _locked;
            set
            {
                _locked = value;
                if (!_locked && _applyPending) Apply(_settings);
            }
        }

        private void OnEnable()
        {
            Manager.DeviceAdded += OnDeviceAdded;
            Manager.DeviceRemoved += OnDeviceRemoved;
        }

        private void OnDisable()
        {
            if (_manager == null) return;
            _manager.DeviceAdded -= OnDeviceAdded;
            _manager.DeviceRemoved -= OnDeviceRemoved;
        }

        private void Update()
        {
            foreach (var feed in _feeds) feed.Update();
        }

        private void OnDestroy() => CloseAll();

        /// <summary>The feed of a slot, or null if that camera is not open.</summary>
        public SwingCameraFeed FeedFor(SwingCameraSlot slot)
        {
            foreach (var f in _feeds)
            {
                if (ReferenceEquals(f.Slot, slot)) return f;
            }
            return null;
        }

        /// <summary>"Live", "Not connected", "Disabled", or the reason it failed to open.</summary>
        public string StatusOf(SwingCameraSlot slot)
        {
            if (!slot.enabled) return "Disabled";
            var feed = FeedFor(slot);
            if (feed != null) return feed.IsHealthy ? "Live" : feed.Camera.State.ToString();
            return _slotStatus.TryGetValue(slot, out var s) ? s : "Not connected";
        }

        /// <summary>
        /// Makes the open cameras match <paramref name="settings"/>: closes cameras whose slot
        /// is gone, disabled or changed device or mode, opens the missing ones, resizes the
        /// histories, and updates mirror, rotation and timestamp offsets in place. The rig
        /// keeps a reference to <paramref name="settings"/>. Deferred while <see cref="Locked"/>.
        /// </summary>
        public void Apply(SwingSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            if (_locked)
            {
                _applyPending = true;
                return;
            }
            _applyPending = false;
            var devices = Manager.Devices;
            bool changed = false;

            // Keep a feed only if an enabled slot still wants that device in that mode.
            var keep = new Dictionary<SwingCameraSlot, SwingCameraFeed>();
            for (int i = _feeds.Count - 1; i >= 0; i--)
            {
                var feed = _feeds[i];
                SwingCameraSlot owner = null;
                foreach (var slot in settings.cameras)
                {
                    if (!slot.enabled || keep.ContainsKey(slot)) continue;
                    if (string.Equals(ResolveSymlink(slot, devices), feed.Symlink, StringComparison.OrdinalIgnoreCase) &&
                        slot.width == feed.Slot.width && slot.height == feed.Slot.height && slot.fps == feed.Slot.fps)
                    {
                        owner = slot;
                        break;
                    }
                }
                if (owner == null)
                {
                    _feeds.RemoveAt(i);
                    feed.Dispose();
                    changed = true;
                    continue;
                }
                keep[owner] = feed;
            }

            _feeds.Clear();
            _slotStatus.Clear();
            foreach (var slot in settings.cameras)
            {
                if (!slot.enabled) continue;
                if (keep.TryGetValue(slot, out var feed))
                {
                    feed.Slot = slot;
                    // Over the limit (mobile): keep the old history; such a window cannot be saved.
                    if (settings.FitsMemory(SwingPlatform.MaxRingBytes)) feed.ResizeRing(settings.RingSeconds);
                    ApplyOffset(feed);
                    _feeds.Add(feed);
                    continue;
                }
                var opened = TryOpen(slot, devices, settings.RingSeconds, settings.FitsMemory(SwingPlatform.MaxRingBytes));
                if (opened != null)
                {
                    _feeds.Add(opened);
                    changed = true;
                }
            }
            if (changed) FeedsChanged?.Invoke();
        }

        private SwingCameraFeed TryOpen(SwingCameraSlot slot, IReadOnlyList<UvcDeviceInfo> devices, float ringSeconds, bool settingsFit)
        {
            var device = FindDevice(slot, devices);
            if (device == null)
            {
                _slotStatus[slot] = "Not connected";
                return null;
            }
            foreach (var f in _feeds)
            {
                if (string.Equals(f.Symlink, device.Symlink, StringComparison.OrdinalIgnoreCase))
                {
                    _slotStatus[slot] = $"Already used by {f.Slot.RoleName}";
                    return null;
                }
            }
            if (_feeds.Count >= UvcCameraManager.MaxCameras)
            {
                _slotStatus[slot] = $"At most {UvcCameraManager.MaxCameras} cameras";
                return null;
            }
            if (!settingsFit)
            {
                _slotStatus[slot] = "Too much memory: choose a smaller mode or a shorter window";
                return null;
            }
            ICameraSource camera = null;
            try
            {
                var mode = new UvcMode { Width = slot.width, Height = slot.height }.WithFps(slot.fps);
                camera = Manager.Open(device.Symlink, mode, UvcPixelFormat.NV12);
                var feed = new SwingCameraFeed(slot, device, camera, ringSeconds);
                slot.AssignDevice(device);  // refresh the stored identity (a new symlink after a move)
                ApplyOffset(feed);
                return feed;
            }
            catch (Exception e)
            {
                camera?.Dispose();
                _slotStatus[slot] = e is UvcException ? e.Message : $"Failed: {e.Message}";
                Debug.LogWarning($"[GolfSwing] {slot.RoleName}: {e.Message}");
                return null;
            }
        }

        private static void ApplyOffset(SwingCameraFeed feed)
        {
            if (!(feed.Camera is UvcCamera cam)) return;
            long offset = feed.Slot.timestampOffsetTicks;
            long limit = UvcClock.Frequency;
            offset = Math.Max(-limit, Math.Min(limit, offset));
            try
            {
                if (cam.TimestampOffsetTicks != offset) cam.TimestampOffsetTicks = offset;
            }
            catch (UvcException e)
            {
                Debug.LogWarning($"[GolfSwing] {feed.Slot.RoleName}: timestamp offset not applied: {e.Message}");
            }
        }

        /// <summary>The connected device that best matches the slot, or null.</summary>
        public static UvcDeviceInfo FindDevice(SwingCameraSlot slot, IReadOnlyList<UvcDeviceInfo> devices)
        {
            UvcDeviceInfo best = null;
            int bestScore = 0;
            foreach (var d in devices)
            {
                int score = slot.MatchScore(d);
                if (score > bestScore)
                {
                    best = d;
                    bestScore = score;
                }
            }
            return best;
        }

        // The symlink of the slot's device if it is connected now, else null (so an unplugged
        // camera's feed is not kept).
        private static string ResolveSymlink(SwingCameraSlot slot, IReadOnlyList<UvcDeviceInfo> devices) =>
            FindDevice(slot, devices)?.Symlink;

        private void OnDeviceAdded(UvcDeviceInfo device)
        {
            if (_locked)
            {
                _applyPending = true;
                return;
            }
            Apply(_settings);
        }

        private void OnDeviceRemoved(string symlink)
        {
            for (int i = _feeds.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(_feeds[i].Symlink, symlink, StringComparison.OrdinalIgnoreCase)) continue;
                if (_locked)
                {
                    // The recorder may still read its history: close it once the save is done.
                    _applyPending = true;
                    continue;
                }
                var feed = _feeds[i];
                _feeds.RemoveAt(i);
                _slotStatus[feed.Slot] = "Not connected";
                feed.Dispose();
                FeedsChanged?.Invoke();
            }
        }

        /// <summary>Closes every camera.</summary>
        public void CloseAll()
        {
            if (_feeds.Count == 0) return;
            foreach (var feed in _feeds) feed.Dispose();
            _feeds.Clear();
            FeedsChanged?.Invoke();
        }
    }
}
