using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// uGUI front-end of <see cref="SwingStudio"/>, the same screens as the UI Toolkit one.
    /// Every reference is a serialized field (the sample's scene builder wires them), the
    /// repeated parts are prefabs (<see cref="CameraTileView"/>, <see cref="SwingListItemView"/>,
    /// <see cref="SetupCameraRowView"/>). All logic lives in SwingStudio.
    /// </summary>
    public sealed class SwingStudioCanvas : MonoBehaviour
    {
        [SerializeField] private SwingStudio _studio;

        [Header("Prefabs")]
        [SerializeField] private CameraTileView _tilePrefab;
        [SerializeField] private SwingListItemView _swingItemPrefab;
        [SerializeField] private SetupCameraRowView _cameraRowPrefab;

        [Header("Top bar")]
        [SerializeField] private Button _tabLive;
        [SerializeField] private Button _tabReplay;
        [SerializeField] private Button _tabSetup;
        [SerializeField] private Text _message;

        [Header("Live")]
        [SerializeField] private GameObject _liveScreen;
        [SerializeField] private RectTransform _liveGrid;
        [SerializeField] private Text _recorderState;
        [SerializeField] private Button _impact;
        [SerializeField] private Button _lastSwing;
        [SerializeField] private RawImage _lastSwingThumb;
        [SerializeField] private Text _lastSwingLabel;
        [SerializeField] private Text _noCamera;

        [Header("Replay")]
        [SerializeField] private GameObject _replayScreen;
        [SerializeField] private RectTransform _replayGrid;
        [SerializeField] private RectTransform _swingList;
        [SerializeField] private Button _frameBack;
        [SerializeField] private Button _play;
        [SerializeField] private Text _playLabel;
        [SerializeField] private Button _frameForward;
        [SerializeField] private Button _toImpact;
        [SerializeField] private TimelineView _timeline;
        [SerializeField] private Text _time;
        [SerializeField] private Button[] _speedButtons;
        [SerializeField] private Toggle _loop;

        [Header("Setup")]
        [SerializeField] private GameObject _setupScreen;
        [SerializeField] private RectTransform _cameraRows;
        [SerializeField] private Slider _pre;
        [SerializeField] private Text _preValue;
        [SerializeField] private Slider _post;
        [SerializeField] private Text _postValue;
        [SerializeField] private Text _memory;
        [SerializeField] private Slider _bitrate;
        [SerializeField] private Text _bitrateValue;
        [SerializeField] private Toggle _autoReplay;
        [SerializeField] private Dropdown _replaySpeed;
        [SerializeField] private Toggle _loopReplay;
        [SerializeField] private InputField _saveFolder;
        [SerializeField] private InputField _keepSwings;
        [SerializeField] private Button _syncStart;
        [SerializeField] private Text _syncStartLabel;
        [SerializeField] private Button _syncApply;
        [SerializeField] private Text _syncStatus;
        [SerializeField] private Button _save;
        [SerializeField] private Button _cancel;

        private static readonly Color TabOn = new Color32(46, 125, 80, 255);
        private static readonly Color TabOff = new Color32(40, 44, 52, 255);

        private readonly List<(SwingCameraFeed feed, CameraTileView tile)> _liveTiles = new List<(SwingCameraFeed, CameraTileView)>();
        private readonly List<CameraTileView> _replayTiles = new List<CameraTileView>();
        private readonly List<SwingListItemView> _swingItems = new List<SwingListItemView>();
        private readonly List<SetupCameraRowView> _rows = new List<SetupCameraRowView>();
        private readonly SwingUiText.ThumbnailCache _thumbs = new SwingUiText.ThumbnailCache();
        private bool _filling;  // writing values into the setup fields: ignore their callbacks
        private bool _replayBuilt;
        private bool _rowsDirty;
        private RectTransform _content;
        private Rect _safeArea;

        private void Awake()
        {
            if (_studio == null) _studio = FindAnyObjectByType<SwingStudio>();
            _content = transform.Find("Root") as RectTransform;
            if (SwingPlatform.IsMobile)
            {
                // Touch-sized controls instead of a scaled-down desktop layout.
                if (TryGetComponent<CanvasScaler>(out var scaler))
                {
                    scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                    scaler.scaleFactor = SwingPlatform.TouchScale;
                }
                _saveFolder.gameObject.SetActive(false);  // only the app's own folder
            }
            _tabLive.onClick.AddListener(() => _studio.ShowLive());
            _tabReplay.onClick.AddListener(() =>
            {
                if (_studio.Swings.Count > 0) _studio.OpenReplay(_studio.Swings[0], autoPlay: false);
                else _message.text = "No swings yet.";
            });
            _tabSetup.onClick.AddListener(() => _studio.BeginSetup());

            _impact.onClick.AddListener(() => _studio.MarkImpact());
            _lastSwing.onClick.AddListener(() =>
            {
                if (_studio.Swings.Count > 0) _studio.OpenReplay(_studio.Swings[0]);
            });

            _frameBack.onClick.AddListener(() => _studio.Playback.StepFrame(-1));
            _frameForward.onClick.AddListener(() => _studio.Playback.StepFrame(1));
            _toImpact.onClick.AddListener(() => _studio.Playback.JumpToImpact());
            _play.onClick.AddListener(() => _studio.Playback.TogglePlay());
            _timeline.Scrubbed += t =>
            {
                _studio.Playback.Pause();
                _studio.Playback.Seek(t);
            };
            for (int i = 0; i < _speedButtons.Length && i < SwingSettings.ReplaySpeeds.Length; i++)
            {
                float speed = SwingSettings.ReplaySpeeds[i];
                _speedButtons[i].onClick.AddListener(() => _studio.Playback.Speed = speed);
                var label = _speedButtons[i].GetComponentInChildren<Text>();
                if (label != null) label.text = SwingUiText.SpeedLabel(speed);
            }
            _loop.onValueChanged.AddListener(v => _studio.Playback.Loop = v);

            _replaySpeed.ClearOptions();
            _replaySpeed.AddOptions(SwingUiText.SpeedChoices());
            _pre.minValue = SwingSettings.MinPreSeconds;
            _pre.maxValue = SwingSettings.MaxPreSeconds;
            _post.minValue = SwingSettings.MinPostSeconds;
            _post.maxValue = SwingSettings.MaxPostSeconds;
            _bitrate.minValue = SwingSettings.MinBitrateMbps;
            _bitrate.maxValue = SwingSettings.MaxBitrateMbps;
            _bitrate.wholeNumbers = true;
            _pre.onValueChanged.AddListener(v => EditDraft(d => d.preImpactSeconds = Round(v), preview: true));
            _post.onValueChanged.AddListener(v => EditDraft(d => d.postImpactSeconds = Round(v), preview: true));
            _bitrate.onValueChanged.AddListener(v => EditDraft(d => d.bitrateMbps = (int)v));
            _autoReplay.onValueChanged.AddListener(v => EditDraft(d => d.autoReplay = v));
            _replaySpeed.onValueChanged.AddListener(i => EditDraft(d => d.defaultReplaySpeed = SwingSettings.ReplaySpeeds[i]));
            _loopReplay.onValueChanged.AddListener(v => EditDraft(d => d.loopReplay = v));
            _saveFolder.onEndEdit.AddListener(v => EditDraft(d => d.saveFolder = v.Trim()));
            _keepSwings.contentType = InputField.ContentType.IntegerNumber;
            _keepSwings.onEndEdit.AddListener(v => EditDraft(d => d.keepLastSwings = int.TryParse(v, out int n) ? Mathf.Max(0, n) : d.keepLastSwings));
            _syncStart.onClick.AddListener(() =>
            {
                if (_studio.SyncRunning) _studio.CancelSyncCalibration();
                else _studio.StartSyncCalibration();
            });
            _syncApply.onClick.AddListener(() => _studio.ApplySyncResults());
            _save.onClick.AddListener(() => _studio.SaveSetup());
            _cancel.onClick.AddListener(() => _studio.CancelSetup());
        }

        private static float Round(float v) => Mathf.Round(v * 10f) / 10f;

        private void OnEnable()
        {
            _studio.ScreenChanged += OnScreenChanged;
            _studio.SwingsChanged += RebuildSwingList;
            _studio.CamerasChanged += OnCamerasChanged;
            _studio.MessageChanged += OnMessage;
            _studio.Playback.Ready += RebuildReplayTiles;
            OnScreenChanged(_studio.Screen);
            RebuildSwingList();
        }

        private void OnDisable()
        {
            if (_studio == null) return;
            _studio.ScreenChanged -= OnScreenChanged;
            _studio.SwingsChanged -= RebuildSwingList;
            _studio.CamerasChanged -= OnCamerasChanged;
            _studio.MessageChanged -= OnMessage;
            if (_studio.Playback != null) _studio.Playback.Ready -= RebuildReplayTiles;
        }

        private void OnDestroy() => _thumbs.Dispose();

        private void EditDraft(System.Action<SwingSettings> edit, bool preview = false)
        {
            if (_filling || _studio.Draft == null) return;
            edit(_studio.Draft);
            if (preview) _studio.PreviewDraft();
            UpdateSetupValues();
        }

        // ---- Screens ----

        private void OnScreenChanged(SwingScreen screen)
        {
            _liveScreen.SetActive(screen == SwingScreen.Live);
            _replayScreen.SetActive(screen == SwingScreen.Replay);
            _setupScreen.SetActive(screen == SwingScreen.Setup);
            Tint(_tabLive, screen == SwingScreen.Live);
            Tint(_tabReplay, screen == SwingScreen.Replay);
            Tint(_tabSetup, screen == SwingScreen.Setup);
            _replayBuilt = false;
            switch (screen)
            {
                case SwingScreen.Live:
                    RebuildLiveTiles();
                    break;
                case SwingScreen.Replay:
                    RebuildReplayTiles();
                    RebuildSwingList();
                    break;
                case SwingScreen.Setup:
                    FillSetupFields();
                    RebuildSetupRows();
                    break;
            }
        }

        private static void Tint(Button tab, bool on)
        {
            if (tab.targetGraphic != null) tab.targetGraphic.color = on ? TabOn : TabOff;
        }

        private void OnCamerasChanged()
        {
            if (_studio.Screen == SwingScreen.Live) RebuildLiveTiles();
            else if (_studio.Screen == SwingScreen.Setup) _rowsDirty = true;  // not from inside a row's own callback
        }

        private void OnMessage(string text) => _message.text = text;

        private static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--) Destroy(parent.GetChild(i).gameObject);
        }

        // ---- Live ----

        private void RebuildLiveTiles()
        {
            ClearChildren(_liveGrid);
            _liveTiles.Clear();
            foreach (var feed in _studio.Rig.Feeds)
            {
                var tile = Instantiate(_tilePrefab, _liveGrid);
                tile.Set(feed.LiveTexture, feed.Slot.RoleName, feed.Slot.mirror, feed.Slot.rotation);
                _liveTiles.Add((feed, tile));
            }
            _noCamera.gameObject.SetActive(_liveTiles.Count == 0);
        }

        // ---- Replay ----

        private void RebuildReplayTiles()
        {
            ClearChildren(_replayGrid);
            _replayTiles.Clear();
            var playback = _studio.Playback;
            foreach (var view in playback.Views)
            {
                var tile = Instantiate(_tilePrefab, _replayGrid);
                tile.Set(view.Texture, view.RoleName, view.Mirror, view.Rotation);
                tile.Status = "";
                var v = view;
                tile.SetAction("Show file", () => _studio.RevealVideo(v));
                _replayTiles.Add(tile);
            }
            _timeline.SetRange(playback.Duration, playback.ImpactTime);
            _loop.SetIsOnWithoutNotify(playback.Loop);
            _replayBuilt = playback.IsReady;
            HighlightSelectedSwing();
        }

        private void RebuildSwingList()
        {
            ClearChildren(_swingList);
            _swingItems.Clear();
            foreach (var swing in _studio.Swings)
            {
                var item = Instantiate(_swingItemPrefab, _swingList);
                item.Bind(swing, _thumbs.Get(swing), s => _studio.OpenReplay(s), s => _studio.DeleteSwing(s));
                _swingItems.Add(item);
            }
            HighlightSelectedSwing();
            UpdateLastSwing();
        }

        private void HighlightSelectedSwing()
        {
            var current = _studio.Playback.Clip;
            foreach (var item in _swingItems) item.SetSelected(current != null && item.Swing.folder == current.folder);
        }

        private void UpdateLastSwing()
        {
            bool any = _studio.Swings.Count > 0;
            _lastSwing.gameObject.SetActive(any);
            if (!any) return;
            var swing = _studio.Swings[0];
            var tex = _thumbs.Get(swing);
            _lastSwingThumb.texture = tex;
            _lastSwingThumb.color = tex != null ? Color.white : Color.black;
            _lastSwingLabel.text = $"Last swing\n{swing.RecordedAt:HH:mm:ss}";
        }

        // ---- Setup ----

        private void FillSetupFields()
        {
            var d = _studio.Draft;
            if (d == null) return;
            _filling = true;
            _pre.SetValueWithoutNotify(d.preImpactSeconds);
            _post.SetValueWithoutNotify(d.postImpactSeconds);
            _bitrate.SetValueWithoutNotify(d.bitrateMbps);
            _autoReplay.SetIsOnWithoutNotify(d.autoReplay);
            _replaySpeed.SetValueWithoutNotify(Mathf.Max(0, System.Array.IndexOf(SwingSettings.ReplaySpeeds, d.defaultReplaySpeed)));
            _loopReplay.SetIsOnWithoutNotify(d.loopReplay);
            _saveFolder.SetTextWithoutNotify(d.saveFolder ?? "");
            if (_saveFolder.placeholder is Text placeholder) placeholder.text = d.SaveFolderOrDefault;
            _keepSwings.SetTextWithoutNotify(d.keepLastSwings.ToString());
            _filling = false;
            UpdateSetupValues();
        }

        private void UpdateSetupValues()
        {
            var d = _studio.Draft;
            if (d == null) return;
            _preValue.text = $"{d.preImpactSeconds:0.0} s";
            _postValue.text = $"{d.postImpactSeconds:0.0} s";
            _bitrateValue.text = $"{d.bitrateMbps} Mbit/s";
            long bytes = _studio.EstimatedMemory(out bool warning);
            _memory.text = SwingUiText.MemoryText(bytes, warning);
            _memory.color = warning ? new Color32(240, 170, 80, 255) : new Color32(160, 166, 176, 255);
        }

        private void RebuildSetupRows()
        {
            _rowsDirty = false;
            _syncStart.gameObject.SetActive(_studio.CanCalibrateSync);
            _syncApply.gameObject.SetActive(_studio.CanCalibrateSync);
            ClearChildren(_cameraRows);
            _rows.Clear();
            foreach (var device in _studio.Devices)
            {
                var row = Instantiate(_cameraRowPrefab, _cameraRows);
                BindRow(row, device);
                _rows.Add(row);
            }
            UpdateSetupValues();
        }

        private void BindRow(SetupCameraRowView row, UvcDeviceInfo device)
        {
            var slot = _studio.DraftSlotFor(device);
            row.Bind(device, slot != null);
            var feed = slot != null ? _studio.Rig.FeedFor(slot) : null;
            row.Preview.Set(feed?.LiveTexture, slot?.RoleName ?? "Not used", slot?.mirror ?? false, slot?.rotation ?? 0);

            row.Role.ClearOptions();
            row.Role.AddOptions(SwingUiText.RoleChoices);
            row.Role.SetValueWithoutNotify(SwingUiText.RoleIndex(slot));
            row.Role.onValueChanged.AddListener(i =>
            {
                _studio.AssignRole(device, SwingUiText.RoleFromIndex(i));
                _rowsDirty = true;
            });
            if (slot == null) return;

            var modes = SwingModeOption.For(device);
            int current = modes.FindIndex(m => m.Width == slot.width && m.Height == slot.height && m.Fps == slot.fps);
            if (current < 0)
            {
                modes.Insert(0, new SwingModeOption(slot.width, slot.height, slot.fps));
                current = 0;
            }
            row.Mode.ClearOptions();
            row.Mode.AddOptions(modes.ConvertAll(m => m.Label));
            row.Mode.SetValueWithoutNotify(current);
            row.Mode.onValueChanged.AddListener(i =>
            {
                slot.width = modes[i].Width;
                slot.height = modes[i].Height;
                slot.fps = modes[i].Fps;
                _studio.PreviewDraft();
                _rowsDirty = true;
            });
            row.Mirror.SetIsOnWithoutNotify(slot.mirror);
            row.Mirror.onValueChanged.AddListener(v =>
            {
                slot.mirror = v;
                _studio.PreviewDraft();
                row.Preview.Set(_studio.Rig.FeedFor(slot)?.LiveTexture, slot.RoleName, slot.mirror, slot.rotation);
            });
            row.Rotation.ClearOptions();
            row.Rotation.AddOptions(SwingUiText.RotationChoices);
            row.Rotation.SetValueWithoutNotify(slot.rotation / 90);
            row.Rotation.onValueChanged.AddListener(i =>
            {
                slot.rotation = i * 90;
                _studio.PreviewDraft();
                row.Preview.Set(_studio.Rig.FeedFor(slot)?.LiveTexture, slot.RoleName, slot.mirror, slot.rotation);
            });
        }

        // ---- Every frame ----

        // Keeps controls clear of the notch, the rounded corners and the home indicator.
        private void ApplySafeArea()
        {
            if (!SwingPlatform.IsMobile || _content == null || Screen.safeArea == _safeArea) return;
            _safeArea = Screen.safeArea;
            var screen = new Vector2(Screen.width, Screen.height);
            _content.anchorMin = _safeArea.min / screen;
            _content.anchorMax = _safeArea.max / screen;
            _content.offsetMin = _content.offsetMax = Vector2.zero;
        }

        private void Update()
        {
            ApplySafeArea();
            switch (_studio.Screen)
            {
                case SwingScreen.Live:
                    _recorderState.text = SwingUiText.RecorderBanner(_studio.Recorder);
                    _impact.interactable = _studio.Recorder.State == SwingRecorderState.Armed;
                    foreach (var (feed, tile) in _liveTiles) tile.Status = feed.StatusText;
                    if (_lastSwing.gameObject.activeSelf && _lastSwingThumb.texture == null) UpdateLastSwing();
                    break;
                case SwingScreen.Replay:
                    var playback = _studio.Playback;
                    if (!_replayBuilt && playback.IsReady) RebuildReplayTiles();
                    _timeline.SetTime(playback.Time);
                    _time.text = SwingUiText.TimelineText(playback);
                    _playLabel.text = playback.IsPlaying ? "Pause" : "Play";
                    for (int i = 0; i < _speedButtons.Length && i < SwingSettings.ReplaySpeeds.Length; i++)
                    {
                        bool on = Mathf.Approximately(SwingSettings.ReplaySpeeds[i], playback.Speed);
                        if (_speedButtons[i].targetGraphic != null) _speedButtons[i].targetGraphic.color = on ? TabOn : TabOff;
                    }
                    if (_studio.Recorder.IsBusy) _message.text = SwingUiText.RecorderBanner(_studio.Recorder);
                    break;
                case SwingScreen.Setup:
                    if (_rowsDirty) RebuildSetupRows();
                    foreach (var row in _rows)
                    {
                        var slot = _studio.DraftSlotFor(row.Device);
                        var feed = slot != null ? _studio.Rig.FeedFor(slot) : null;
                        row.Status.text = slot == null ? "Not used" : _studio.Rig.StatusOf(slot) + (feed != null ? $" · {feed.StatusText}" : "");
                        double? ms = feed != null ? _studio.SyncOffsetMs(feed) : null;
                        row.Offset.text = ms.HasValue ? $"Measured offset: {ms.Value:+0.0;-0.0} ms" : "";
                    }
                    _syncStatus.text = _studio.SyncStatusText;
                    _syncStartLabel.text = _studio.SyncRunning ? "Stop" : "Calibrate sync";
                    _syncApply.interactable = !_studio.SyncRunning && _studio.SyncResults != null;
                    break;
            }
        }
    }
}
