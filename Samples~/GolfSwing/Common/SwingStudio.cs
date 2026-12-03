using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    public enum SwingScreen { Setup, Live, Replay }

    /// <summary>
    /// The sample's presenter: which screen is showing, the settings being edited, the list of
    /// saved swings, and every command a UI needs. It knows nothing about UI Toolkit or uGUI;
    /// both front-ends (<c>SwingStudioDocument</c>, <c>SwingStudioCanvas</c>) only read its
    /// state, listen to its events and call its methods. Main thread only.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SwingStudio : MonoBehaviour
    {
        [SerializeField] private SwingCameraRig _rig;
        [SerializeField] private SwingRecorder _recorder;
        [SerializeField] private SwingPlayback _playback;
        [SerializeField] private SwingImpactInput _impactInput;

        private SwingSettings _settings;
        private SwingSettings _draft;
        private SwingLibrary _library;
        private readonly List<SwingClipInfo> _swings = new List<SwingClipInfo>();
        private SwingScreen _screen = SwingScreen.Live;
        private UvcSyncResult[] _syncResults;
        private bool _syncRunning;

        public SwingCameraRig Rig => _rig;
        public SwingRecorder Recorder => _recorder;
        public SwingPlayback Playback => _playback;
        public UvcCameraManager Manager => _rig.Manager;

        public SwingScreen Screen => _screen;
        public event Action<SwingScreen> ScreenChanged;

        /// <summary>The saved settings the cameras run with.</summary>
        public SwingSettings Settings => _settings;

        /// <summary>The copy the setup screen edits; null outside Setup.</summary>
        public SwingSettings Draft => _draft;

        /// <summary>Saved swings, newest first.</summary>
        public IReadOnlyList<SwingClipInfo> Swings => _swings;
        public event Action SwingsChanged;

        /// <summary>Raised when the device list or the open cameras change.</summary>
        public event Action CamerasChanged;

        /// <summary>A short message for a status line (errors, "Saved", ...).</summary>
        public string Message { get; private set; } = "";
        public event Action<string> MessageChanged;

        public IReadOnlyList<UvcDeviceInfo> Devices => Manager.Devices;

        private void Awake()
        {
            if (_rig == null) _rig = GetComponent<SwingCameraRig>();
            if (_recorder == null) _recorder = GetComponent<SwingRecorder>();
            if (_playback == null) _playback = GetComponent<SwingPlayback>();
            if (_impactInput == null) _impactInput = GetComponent<SwingImpactInput>();
            _recorder.Rig = _rig;
        }

        private void OnEnable()
        {
            _recorder.SwingSaved += OnSwingSaved;
            _recorder.SwingFailed += OnSwingFailed;
            _rig.FeedsChanged += RaiseCamerasChanged;
            Manager.DeviceAdded += OnDeviceAdded;
            Manager.DeviceRemoved += OnDeviceRemoved;
        }

        private void OnDisable()
        {
            if (_recorder != null)
            {
                _recorder.SwingSaved -= OnSwingSaved;
                _recorder.SwingFailed -= OnSwingFailed;
            }
            if (_rig != null)
            {
                _rig.FeedsChanged -= RaiseCamerasChanged;
                Manager.DeviceAdded -= OnDeviceAdded;
                Manager.DeviceRemoved -= OnDeviceRemoved;
            }
        }

        private void Start()
        {
            SwingPlatform.Configure();
            _settings = SwingSettingsStore.Load();
            bool firstRun = _settings.cameras.Count == 0;
            if (firstRun) AutoAssign(_settings, Devices);
            _rig.Apply(_settings);
            _library = new SwingLibrary(_settings.SaveFolderOrDefault);
            RefreshSwings();
            // The setup screen always edits a draft: open it through BeginSetup, never ShowScreen.
            if (firstRun || _rig.Feeds.Count == 0) BeginSetup();
            else ShowScreen(SwingScreen.Live);
        }

        private void Update()
        {
            if (_syncRunning) PollSync();
        }

        // ---- Screens ----

        private void ShowScreen(SwingScreen screen)
        {
            if (_impactInput != null) _impactInput.Active = screen != SwingScreen.Setup;
            if (_screen == screen) return;
            _screen = screen;
            ScreenChanged?.Invoke(screen);
        }

        public void ShowLive()
        {
            if (_screen == SwingScreen.Setup) CancelSetup();
            _playback.Unload();
            ShowScreen(SwingScreen.Live);
        }

        /// <summary>Opens a saved swing in the replay screen.</summary>
        public void OpenReplay(SwingClipInfo swing, bool autoPlay = true)
        {
            if (swing == null) return;
            if (_screen == SwingScreen.Setup) CancelSetup();
            _playback.Loop = _settings.loopReplay;
            _playback.Load(swing, autoPlay, _settings.defaultReplaySpeed);
            ShowScreen(SwingScreen.Replay);
        }

        // ---- Setup ----

        /// <summary>False while a swing is being saved (the cameras cannot change then).</summary>
        public bool CanEditSetup => !_recorder.IsBusy;

        /// <summary>Opens the setup screen with a copy of the settings to edit.</summary>
        public bool BeginSetup()
        {
            if (!CanEditSetup)
            {
                SetMessage("Wait until the swing is saved.");
                return false;
            }
            _playback.Unload();
            _draft = _settings.Clone();
            _rig.Apply(_draft);  // rebinds the open cameras to the draft's slots (nothing reopens)
            if (_screen == SwingScreen.Setup) ScreenChanged?.Invoke(SwingScreen.Setup);  // refill the fields
            ShowScreen(SwingScreen.Setup);
            return true;
        }

        /// <summary>Applies the draft to the cameras now, so the setup screen previews it.</summary>
        public void PreviewDraft()
        {
            if (_draft == null) return;
            _draft.Clamp();
            _rig.Apply(_draft);
            RaiseCamerasChanged();
        }

        /// <summary>The draft slot for a device, or null if it is not used.</summary>
        public SwingCameraSlot DraftSlotFor(UvcDeviceInfo device)
        {
            if (_draft == null || device == null) return null;
            SwingCameraSlot best = null;
            int bestScore = 0;
            foreach (var slot in _draft.cameras)
            {
                int score = slot.MatchScore(device);
                if (score > bestScore)
                {
                    best = slot;
                    bestScore = score;
                }
            }
            return best;
        }

        /// <summary>
        /// Gives a device a role in the draft (null role = not used). A role is held by one camera
        /// at a time: another camera that had it loses it. Previews the change.
        /// </summary>
        public void AssignRole(UvcDeviceInfo device, SwingCameraRole? role)
        {
            if (_draft == null || device == null) return;
            var slot = DraftSlotFor(device);
            if (role == null)
            {
                if (slot != null) _draft.cameras.Remove(slot);
                PreviewDraft();
                return;
            }
            _draft.cameras.RemoveAll(s => s != slot && s.role == role.Value);
            if (slot == null)
            {
                var mode = SwingModeOption.Preferred(device, _draft.RingSeconds, SwingPlatform.PreferredRingBytes);
                slot = new SwingCameraSlot
                {
                    width = mode.Width, height = mode.Height, fps = mode.Fps,
                    mirror = role.Value == SwingCameraRole.FaceOn,
                };
                slot.AssignDevice(device);
                _draft.cameras.Add(slot);
            }
            slot.role = role.Value;
            slot.enabled = true;
            _draft.cameras.Sort((a, b) => a.role.CompareTo(b.role));
            PreviewDraft();
        }

        /// <summary>Saves the draft, keeps the cameras as previewed and returns to Live.</summary>
        public void SaveSetup()
        {
            if (_draft == null) return;
            _draft.Clamp();
            if (!_draft.FitsMemory(SwingPlatform.MaxRingBytes))
            {
                SetMessage($"Not saved: the frame history needs {SwingSettings.FormatBytes(_draft.EstimatedRingBytes())}, this device allows " +
                           $"{SwingSettings.FormatBytes(SwingPlatform.MaxRingBytes)}. Choose a smaller mode or a shorter window.");
                return;
            }
            _settings = _draft;
            _draft = null;
            try
            {
                SwingSettingsStore.Save(_settings);
                SetMessage("Settings saved.");
            }
            catch (Exception e)
            {
                SetMessage($"Settings not saved: {e.Message}");
            }
            _rig.Apply(_settings);
            _library = new SwingLibrary(_settings.SaveFolderOrDefault);
            RefreshSwings();
            ShowScreen(SwingScreen.Live);
        }

        /// <summary>Drops the draft and returns the cameras to the saved settings.</summary>
        public void CancelSetup()
        {
            if (_draft == null) return;
            _draft = null;
            UvcSyncTest.Cancel();
            _syncRunning = false;
            _rig.Apply(_settings);
            ShowScreen(SwingScreen.Live);
        }

        /// <summary>Memory the draft's (or the settings') frame histories take, and whether that is a lot.</summary>
        public long EstimatedMemory(out bool warning)
        {
            var s = _draft ?? _settings;
            long bytes = s.EstimatedRingBytes();
            long limit = SwingPlatform.IsMobile ? SwingPlatform.MaxRingBytes : (long)SystemInfo.systemMemorySize * 1024 * 1024 / 2;
            warning = limit > 0 && bytes > limit;
            return bytes;
        }

        /// <summary>Gives the first cameras the roles Face-On, Down-the-Line and Rear, at their preferred mode.</summary>
        public static void AutoAssign(SwingSettings settings, IReadOnlyList<UvcDeviceInfo> devices)
        {
            settings.cameras.Clear();
            int count = Math.Min(devices.Count, UvcCameraManager.MaxCameras);
            long budget = count > 0 && SwingPlatform.IsMobile ? SwingPlatform.PreferredRingBytes / count : long.MaxValue;
            for (int i = 0; i < count; i++)
            {
                var mode = SwingModeOption.Preferred(devices[i], settings.RingSeconds, budget);
                var slot = new SwingCameraSlot
                {
                    role = (SwingCameraRole)i, width = mode.Width, height = mode.Height, fps = mode.Fps,
                    mirror = i == 0,
                };
                slot.AssignDevice(devices[i]);
                settings.cameras.Add(slot);
            }
        }

        // ---- Sync calibration (UvcSyncTest) ----

        /// <summary>True while the flash measurement runs.</summary>
        public bool SyncRunning => _syncRunning;
        public string SyncStatusText { get; private set; } = "";
        public IReadOnlyList<UvcSyncResult> SyncResults => _syncResults;

        /// <summary>
        /// Starts the screen-flash measurement on the open cameras (point them all at this
        /// monitor). Needs at least two cameras. The flash window covers the screen; Esc stops it.
        /// </summary>
        public bool StartSyncCalibration()
        {
            var cameras = new List<UvcCamera>();
            foreach (var f in _rig.Feeds)
            {
                if (f.Camera is UvcCamera c) cameras.Add(c);
            }
            if (cameras.Count < 2)
            {
                SyncStatusText = "Calibration needs at least two open cameras.";
                return false;
            }
            try
            {
                UvcSyncTest.Start(cameras, measureMs: 20000);
                _syncRunning = true;
                _syncResults = null;
                SyncStatusText = "Point every camera at the screen...";
                return true;
            }
            catch (Exception e)
            {
                SyncStatusText = e.Message;
                return false;
            }
        }

        public void CancelSyncCalibration()
        {
            UvcSyncTest.Cancel();
            _syncRunning = false;
            SyncStatusText = "Calibration cancelled.";
        }

        private void PollSync()
        {
            var status = UvcSyncTest.Status;
            switch (status.State)
            {
                case UvcSyncState.Aiming:
                    SyncStatusText = "Point every camera at the screen...";
                    break;
                case UvcSyncState.Measuring:
                    SyncStatusText = $"Measuring {status.Progress}%";
                    break;
                case UvcSyncState.Done:
                    _syncRunning = false;
                    _syncResults = UvcSyncTest.GetResults();
                    SyncStatusText = "Done. Apply to save the offsets.";
                    break;
                case UvcSyncState.Failed:
                case UvcSyncState.Cancelled:
                case UvcSyncState.Idle:
                    _syncRunning = false;
                    SyncStatusText = status.State == UvcSyncState.Failed ? $"Calibration failed (0x{status.LastResult:X8}). Can every camera see the whole screen?" : "Calibration stopped.";
                    break;
            }
        }

        /// <summary>The measured offset of a camera relative to the first, in ms, or null.</summary>
        public double? SyncOffsetMs(SwingCameraFeed feed)
        {
            if (_syncResults == null || !(feed.Camera is UvcCamera cam)) return null;
            foreach (var r in _syncResults)
            {
                if (r.Camera == cam && r.Flips > 0) return r.RelativeMs;
            }
            return null;
        }

        /// <summary>Copies the measured offsets into the draft and onto the cameras.</summary>
        public void ApplySyncResults()
        {
            if (_syncResults == null || _draft == null) return;
            foreach (var feed in _rig.Feeds)
            {
                if (!(feed.Camera is UvcCamera cam)) continue;
                foreach (var r in _syncResults)
                {
                    if (r.Camera != cam || r.Flips == 0) continue;
                    long offset = r.SuggestedTimestampOffset;  // the value to set, not a change
                    feed.Slot.timestampOffsetTicks = Math.Max(-UvcClock.Frequency, Math.Min(UvcClock.Frequency, offset));
                }
            }
            _rig.Apply(_draft);
            SyncStatusText = "Offsets applied. Save to keep them.";
        }

        // ---- Swings ----

        public void MarkImpact()
        {
            if (_screen == SwingScreen.Setup) return;
            _recorder.MarkImpact();
        }

        /// <summary>Sync calibration compares cameras: with fewer than two there is nothing to do.</summary>
        public bool CanCalibrateSync => Devices.Count >= 2;

        /// <summary>Shows a replayed camera's MP4 in Explorer (Windows) or the Files app (iOS).</summary>
        public void RevealVideo(SwingPlaybackView view)
        {
            if (view == null) return;
            if (!SwingLibrary.RevealInExplorer(view.Path)) SetMessage($"{view.RoleName}: {Path.GetFileName(view.Path)} is gone.");
        }

        public void RefreshSwings()
        {
            _swings.Clear();
            if (_library != null) _swings.AddRange(_library.Scan());
            SwingsChanged?.Invoke();
        }

        public void DeleteSwing(SwingClipInfo swing)
        {
            if (swing == null) return;
            if (_playback.Clip != null && _playback.Clip.folder == swing.folder) _playback.Unload();
            if (_library != null && _library.Delete(swing)) SetMessage("Swing deleted.");
            RefreshSwings();
            if (_screen == SwingScreen.Replay && _playback.Clip == null)
            {
                if (_swings.Count > 0) OpenReplay(_swings[0], autoPlay: false);
                else ShowLive();
            }
        }

        private void OnSwingSaved(SwingClipInfo swing)
        {
            RefreshSwings();
            SetMessage($"Swing saved ({swing.cameras.Count} camera{(swing.cameras.Count == 1 ? "" : "s")}).");
            if (_settings.autoReplay && _screen != SwingScreen.Setup) OpenReplay(swing);
        }

        private void OnSwingFailed(string reason) => SetMessage($"Swing not saved: {reason}");

        private void OnDeviceAdded(UvcDeviceInfo device) => RaiseCamerasChanged();
        private void OnDeviceRemoved(string symlink) => RaiseCamerasChanged();
        private void RaiseCamerasChanged() => CamerasChanged?.Invoke();

        private void SetMessage(string message)
        {
            Message = message;
            MessageChanged?.Invoke(message);
        }
    }
}
