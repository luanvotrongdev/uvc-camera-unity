using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Lulu.UvcCamera.Samples.GolfSwing
{
    /// <summary>
    /// UI Toolkit front-end of <see cref="SwingStudio"/>: binds SwingStudio.uxml by element
    /// name, builds the camera tiles, setup rows and swing list in code, and refreshes the
    /// moving parts every frame. All logic lives in SwingStudio; this only shows and forwards.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    public sealed class SwingStudioDocument : MonoBehaviour
    {
        [SerializeField] private SwingStudio _studio;

        private VisualElement _root, _syncSection;
        private Rect _safeArea;
        private readonly Dictionary<SwingScreen, VisualElement> _screens = new Dictionary<SwingScreen, VisualElement>();
        private readonly Dictionary<SwingScreen, Button> _tabs = new Dictionary<SwingScreen, Button>();
        private Label _message, _recorderState, _time, _memory, _syncStatus, _lastSwingLabel;
        private VisualElement _liveGrid, _replayGrid, _cameraRows, _speeds, _lastSwing, _lastSwingThumb;
        private ScrollView _swingList;
        private Button _impact, _play, _syncStart, _syncApply;
        private TimelineElement _timeline;
        private Toggle _loop;
        private Slider _pre, _post;
        private SliderInt _bitrate;
        private Toggle _autoReplay, _loopReplay;
        private DropdownField _replaySpeed;
        private TextField _saveFolder;
        private IntegerField _keepSwings;

        private readonly List<CameraTileElement> _liveTiles = new List<CameraTileElement>();
        private readonly List<CameraTileElement> _replayTiles = new List<CameraTileElement>();
        private readonly List<(SwingCameraFeed feed, CameraTileElement tile)> _liveFeeds = new List<(SwingCameraFeed, CameraTileElement)>();
        private readonly List<(UvcDeviceInfo device, CameraTileElement tile, Label status, Label offset)> _setupRows =
            new List<(UvcDeviceInfo, CameraTileElement, Label, Label)>();
        private readonly List<Button> _speedButtons = new List<Button>();
        private readonly SwingUiText.ThumbnailCache _thumbs = new SwingUiText.ThumbnailCache();
        private bool _replayBuiltForClip;

        private void Awake()
        {
            if (_studio == null) _studio = FindAnyObjectByType<SwingStudio>();
        }

        private void OnEnable()
        {
            var document = GetComponent<UIDocument>();
            if (SwingPlatform.IsMobile && document.panelSettings != null && document.panelSettings.scaleMode != PanelScaleMode.ConstantPixelSize)
            {
                // Touch-sized controls instead of a scaled-down desktop layout. A copy: the asset stays as it is.
                var panel = Instantiate(document.panelSettings);
                panel.scaleMode = PanelScaleMode.ConstantPixelSize;
                panel.scale = SwingPlatform.TouchScale;
                document.panelSettings = panel;
            }
            _root = document.rootVisualElement;
            if (_root == null || _studio == null) return;
            Bind();
            _studio.ScreenChanged += OnScreenChanged;
            _studio.SwingsChanged += RebuildSwingList;
            _studio.CamerasChanged += OnCamerasChanged;
            _studio.MessageChanged += OnMessage;
            _studio.Playback.Ready += OnReplayReady;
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
            if (_studio.Playback != null) _studio.Playback.Ready -= OnReplayReady;
        }

        private void OnDestroy() => _thumbs.Dispose();

        // ---- Binding ----

        private void Bind()
        {
            _root.Q("studio").EnableInClassList("studio--touch", SwingPlatform.IsMobile);
            _safeArea = default;
            _syncSection = _root.Q("sync-section");
            _screens[SwingScreen.Live] = _root.Q("screen-live");
            _screens[SwingScreen.Replay] = _root.Q("screen-replay");
            _screens[SwingScreen.Setup] = _root.Q("screen-setup");
            _tabs[SwingScreen.Live] = _root.Q<Button>("tab-live");
            _tabs[SwingScreen.Replay] = _root.Q<Button>("tab-replay");
            _tabs[SwingScreen.Setup] = _root.Q<Button>("tab-setup");
            _tabs[SwingScreen.Live].clicked += () => _studio.ShowLive();
            _tabs[SwingScreen.Replay].clicked += () =>
            {
                if (_studio.Swings.Count > 0) _studio.OpenReplay(_studio.Swings[0], autoPlay: false);
                else OnMessage("No swings yet.");
            };
            _tabs[SwingScreen.Setup].clicked += () => _studio.BeginSetup();
            _message = _root.Q<Label>("message");

            // Live
            _liveGrid = _root.Q("live-grid");
            _recorderState = _root.Q<Label>("recorder-state");
            _impact = _root.Q<Button>("impact");
            _impact.clicked += () => _studio.MarkImpact();
            _lastSwing = _root.Q("last-swing");
            _lastSwingThumb = _root.Q("last-swing-thumb");
            _lastSwingLabel = _root.Q<Label>("last-swing-label");
            _lastSwing.RegisterCallback<ClickEvent>(_ =>
            {
                if (_studio.Swings.Count > 0) _studio.OpenReplay(_studio.Swings[0]);
            });

            // Replay
            _replayGrid = _root.Q("replay-grid");
            _swingList = _root.Q<ScrollView>("swing-list");
            _root.Q<Button>("frame-back").clicked += () => _studio.Playback.StepFrame(-1);
            _root.Q<Button>("frame-forward").clicked += () => _studio.Playback.StepFrame(1);
            _root.Q<Button>("to-impact").clicked += () => _studio.Playback.JumpToImpact();
            _play = _root.Q<Button>("play");
            _play.clicked += () => _studio.Playback.TogglePlay();
            _timeline = new TimelineElement();
            _timeline.Scrubbed += t =>
            {
                _studio.Playback.Pause();
                _studio.Playback.Seek(t);
            };
            _root.Q("timeline-host").Add(_timeline);
            _time = _root.Q<Label>("time");
            _speeds = _root.Q("speeds");
            foreach (float speed in SwingSettings.ReplaySpeeds)
            {
                var b = new Button(() => _studio.Playback.Speed = speed) { text = SwingUiText.SpeedLabel(speed) };
                b.AddToClassList("speed");
                b.userData = speed;
                _speeds.Add(b);
                _speedButtons.Add(b);
            }
            _loop = _root.Q<Toggle>("loop");
            _loop.RegisterValueChangedCallback(e => _studio.Playback.Loop = e.newValue);

            // Setup
            _cameraRows = _root.Q("camera-rows");
            _pre = _root.Q<Slider>("pre-seconds");
            _post = _root.Q<Slider>("post-seconds");
            _memory = _root.Q<Label>("memory");
            _bitrate = _root.Q<SliderInt>("bitrate");
            _autoReplay = _root.Q<Toggle>("auto-replay");
            _replaySpeed = _root.Q<DropdownField>("replay-speed");
            _replaySpeed.choices = SwingUiText.SpeedChoices();
            _loopReplay = _root.Q<Toggle>("loop-replay");
            _saveFolder = _root.Q<TextField>("save-folder");
            if (SwingPlatform.IsMobile) _saveFolder.style.display = DisplayStyle.None;  // only the app's own folder
            _keepSwings = _root.Q<IntegerField>("keep-swings");
            _syncStatus = _root.Q<Label>("sync-status");
            _syncStart = _root.Q<Button>("sync-start");
            _syncApply = _root.Q<Button>("sync-apply");

            _pre.RegisterValueChangedCallback(e => EditDraft(d => d.preImpactSeconds = e.newValue, preview: true));
            _post.RegisterValueChangedCallback(e => EditDraft(d => d.postImpactSeconds = e.newValue, preview: true));
            _bitrate.RegisterValueChangedCallback(e => EditDraft(d => d.bitrateMbps = e.newValue));
            _autoReplay.RegisterValueChangedCallback(e => EditDraft(d => d.autoReplay = e.newValue));
            _replaySpeed.RegisterValueChangedCallback(e =>
                EditDraft(d => d.defaultReplaySpeed = SwingSettings.ReplaySpeeds[Mathf.Max(0, _replaySpeed.index)]));
            _loopReplay.RegisterValueChangedCallback(e => EditDraft(d => d.loopReplay = e.newValue));
            _saveFolder.RegisterValueChangedCallback(e => EditDraft(d => d.saveFolder = e.newValue.Trim()));
            _keepSwings.RegisterValueChangedCallback(e => EditDraft(d => d.keepLastSwings = Mathf.Max(0, e.newValue)));
            _syncStart.clicked += () =>
            {
                if (_studio.SyncRunning) _studio.CancelSyncCalibration();
                else _studio.StartSyncCalibration();
            };
            _syncApply.clicked += () => _studio.ApplySyncResults();
            _root.Q<Button>("setup-save").clicked += () => _studio.SaveSetup();
            _root.Q<Button>("setup-cancel").clicked += () => _studio.CancelSetup();
        }

        private void EditDraft(System.Action<SwingSettings> edit, bool preview = false)
        {
            var draft = _studio.Draft;
            if (draft == null) return;
            edit(draft);
            if (preview) _studio.PreviewDraft();  // the histories are resized to the new window
            UpdateMemory();
        }

        // ---- Screens ----

        private void OnScreenChanged(SwingScreen screen)
        {
            foreach (var pair in _screens) pair.Value.EnableInClassList("screen--visible", pair.Key == screen);
            foreach (var pair in _tabs) pair.Value.EnableInClassList("tab--selected", pair.Key == screen);
            _replayBuiltForClip = false;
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

        private void OnCamerasChanged()
        {
            if (_studio.Screen == SwingScreen.Live) RebuildLiveTiles();
            else if (_studio.Screen == SwingScreen.Setup) RebuildSetupRowsLater();
        }

        // Not from inside a field's own change callback: that field is about to be removed.
        private void RebuildSetupRowsLater() => _cameraRows.schedule.Execute(RebuildSetupRows);

        private void OnMessage(string text) => _message.text = text;

        private void OnReplayReady() => RebuildReplayTiles();

        // ---- Live ----

        private void RebuildLiveTiles()
        {
            _liveGrid.Clear();
            _liveFeeds.Clear();
            foreach (var feed in _studio.Rig.Feeds)
            {
                var tile = new CameraTileElement();
                tile.Set(feed.LiveTexture, feed.Slot.RoleName, feed.Slot.mirror, feed.Slot.rotation);
                _liveGrid.Add(tile);
                _liveFeeds.Add((feed, tile));
            }
            if (_liveFeeds.Count == 0)
            {
                var empty = new Label("No camera is running. Open Setup to choose cameras.");
                empty.AddToClassList("tile-empty");
                _liveGrid.Add(empty);
            }
        }

        // ---- Replay ----

        private void RebuildReplayTiles()
        {
            _replayGrid.Clear();
            _replayTiles.Clear();
            var playback = _studio.Playback;
            foreach (var view in playback.Views)
            {
                var tile = new CameraTileElement();
                tile.Set(view.Texture, view.RoleName, view.Mirror, view.Rotation);
                var v = view;
                tile.SetAction("Show file", () => _studio.RevealVideo(v), v.Path);
                _replayGrid.Add(tile);
                _replayTiles.Add(tile);
            }
            _timeline.SetRange(playback.Duration, playback.ImpactTime);
            _loop.SetValueWithoutNotify(playback.Loop);
            _replayBuiltForClip = playback.IsReady;
            HighlightSelectedSwing();
        }

        private void RebuildSwingList()
        {
            if (_swingList == null) return;
            _swingList.Clear();
            foreach (var swing in _studio.Swings)
            {
                var item = new VisualElement { userData = swing };
                item.AddToClassList("swing-item");
                var thumb = new VisualElement();
                thumb.AddToClassList("thumb");
                var tex = _thumbs.Get(swing);
                if (tex != null) thumb.style.backgroundImage = new StyleBackground(tex);
                var label = new Label($"{swing.Title}\n{swing.cameras.Count} camera(s), {swing.DurationSeconds:0.#} s");
                label.AddToClassList("swing-item-label");
                var delete = new Button(() => _studio.DeleteSwing(swing)) { text = "X", tooltip = "Delete this swing" };
                delete.AddToClassList("swing-item-delete");
                item.Add(thumb);
                item.Add(label);
                item.Add(delete);
                item.RegisterCallback<ClickEvent>(e =>
                {
                    if (e.target == delete) return;
                    _studio.OpenReplay(swing);
                });
                _swingList.Add(item);
            }
            HighlightSelectedSwing();
            UpdateLastSwing();
        }

        private void HighlightSelectedSwing()
        {
            if (_swingList == null) return;
            var current = _studio.Playback.Clip;
            foreach (var child in _swingList.Children())
            {
                var swing = child.userData as SwingClipInfo;
                child.EnableInClassList("swing-item--selected", current != null && swing != null && swing.folder == current.folder);
            }
        }

        private void UpdateLastSwing()
        {
            if (_studio.Swings.Count == 0)
            {
                _lastSwing.style.display = DisplayStyle.None;
                return;
            }
            _lastSwing.style.display = DisplayStyle.Flex;
            var swing = _studio.Swings[0];
            var tex = _thumbs.Get(swing);
            _lastSwingThumb.style.backgroundImage = tex != null ? new StyleBackground(tex) : new StyleBackground(StyleKeyword.None);
            _lastSwingLabel.text = $"Last swing\n{swing.RecordedAt:HH:mm:ss}";
        }

        // ---- Setup ----

        private void FillSetupFields()
        {
            var d = _studio.Draft;
            if (d == null) return;
            _pre.SetValueWithoutNotify(d.preImpactSeconds);
            _post.SetValueWithoutNotify(d.postImpactSeconds);
            _bitrate.SetValueWithoutNotify(d.bitrateMbps);
            _autoReplay.SetValueWithoutNotify(d.autoReplay);
            _replaySpeed.SetValueWithoutNotify(SwingUiText.SpeedLabel(d.defaultReplaySpeed));
            _loopReplay.SetValueWithoutNotify(d.loopReplay);
            _saveFolder.SetValueWithoutNotify(string.IsNullOrEmpty(d.saveFolder) ? "" : d.saveFolder);
#if UNITY_2023_1_OR_NEWER
            _saveFolder.textEdition.placeholder = d.SaveFolderOrDefault;
#endif
            _saveFolder.tooltip = $"Empty: {d.SaveFolderOrDefault}";
            _keepSwings.SetValueWithoutNotify(d.keepLastSwings);
            UpdateMemory();
        }

        private void UpdateMemory()
        {
            long bytes = _studio.EstimatedMemory(out bool warning);
            _memory.text = SwingUiText.MemoryText(bytes, warning);
            _memory.EnableInClassList("warning", warning);
        }

        private void RebuildSetupRows()
        {
            _cameraRows.Clear();
            _setupRows.Clear();
            var devices = _studio.Devices;
            _syncSection.style.display = _studio.CanCalibrateSync ? DisplayStyle.Flex : DisplayStyle.None;
            if (devices.Count == 0)
            {
                _cameraRows.Add(new Label("No camera found. Plug one in; it appears here.") { name = "no-camera" });
                return;
            }
            foreach (var device in devices) _cameraRows.Add(BuildCameraRow(device));
            UpdateMemory();
        }

        private VisualElement BuildCameraRow(UvcDeviceInfo device)
        {
            var slot = _studio.DraftSlotFor(device);
            var row = new VisualElement();
            row.AddToClassList("camera-row");

            var tile = new CameraTileElement();
            var feed = slot != null ? _studio.Rig.FeedFor(slot) : null;
            tile.Set(feed?.LiveTexture, slot?.RoleName ?? "Not used", slot?.mirror ?? false, slot?.rotation ?? 0);
            row.Add(tile);

            var info = new VisualElement();
            info.AddToClassList("camera-info");
            var name = new Label(device.Name);
            name.AddToClassList("camera-name");
            var serial = new Label(SwingUiText.SerialText(device));
            serial.AddToClassList("hint");
            var status = new Label();
            status.AddToClassList("hint");
            var offset = new Label();
            offset.AddToClassList("hint");
            info.Add(name);
            info.Add(serial);
            info.Add(status);
            info.Add(offset);
            row.Add(info);

            var fields = new VisualElement();
            fields.AddToClassList("camera-fields");
            var role = new DropdownField("Role", SwingUiText.RoleChoices, SwingUiText.RoleIndex(slot));
            role.RegisterValueChangedCallback(_ =>
            {
                _studio.AssignRole(device, SwingUiText.RoleFromIndex(role.index));
                RebuildSetupRowsLater();
            });
            fields.Add(role);
            if (slot != null)
            {
                var modes = SwingModeOption.For(device);
                var labels = modes.ConvertAll(m => m.Label);
                int current = modes.FindIndex(m => m.Width == slot.width && m.Height == slot.height && m.Fps == slot.fps);
                if (current < 0)
                {
                    labels.Insert(0, new SwingModeOption(slot.width, slot.height, slot.fps).Label);
                    modes.Insert(0, new SwingModeOption(slot.width, slot.height, slot.fps));
                    current = 0;
                }
                var mode = new DropdownField("Mode", labels, current);
                mode.RegisterValueChangedCallback(_ =>
                {
                    var m = modes[mode.index];
                    slot.width = m.Width;
                    slot.height = m.Height;
                    slot.fps = m.Fps;
                    _studio.PreviewDraft();
                    RebuildSetupRowsLater();
                });
                var mirror = new Toggle("Mirror") { value = slot.mirror };
                mirror.RegisterValueChangedCallback(e =>
                {
                    slot.mirror = e.newValue;
                    _studio.PreviewDraft();
                    tile.Set(feed?.LiveTexture, slot.RoleName, slot.mirror, slot.rotation);
                });
                var rotation = new DropdownField("Rotation", SwingUiText.RotationChoices, slot.rotation / 90);
                rotation.RegisterValueChangedCallback(_ =>
                {
                    slot.rotation = rotation.index * 90;
                    _studio.PreviewDraft();
                    tile.Set(feed?.LiveTexture, slot.RoleName, slot.mirror, slot.rotation);
                });
                fields.Add(mode);
                fields.Add(mirror);
                fields.Add(rotation);
            }
            row.Add(fields);
            _setupRows.Add((device, tile, status, offset));
            return row;
        }

        // ---- Every frame ----

        private void Update()
        {
            if (_root == null || _studio == null) return;
            ApplySafeArea();
            switch (_studio.Screen)
            {
                case SwingScreen.Live:
                    UpdateLive();
                    break;
                case SwingScreen.Replay:
                    UpdateReplay();
                    break;
                case SwingScreen.Setup:
                    UpdateSetup();
                    break;
            }
        }

        // Keeps controls clear of the notch, the rounded corners and the home indicator.
        private void ApplySafeArea()
        {
            if (!SwingPlatform.IsMobile || _root.panel == null || Screen.safeArea == _safeArea) return;
            _safeArea = Screen.safeArea;
            float unit = 1f / SwingPlatform.TouchScale;
            var style = _root.Q("studio").style;
            style.paddingLeft = _safeArea.xMin * unit;
            style.paddingRight = (Screen.width - _safeArea.xMax) * unit;
            style.paddingBottom = _safeArea.yMin * unit;
            style.paddingTop = (Screen.height - _safeArea.yMax) * unit;
        }

        private void UpdateLive()
        {
            var recorder = _studio.Recorder;
            _recorderState.text = SwingUiText.RecorderBanner(recorder);
            _impact.SetEnabled(recorder.State == SwingRecorderState.Armed);
            foreach (var (feed, tile) in _liveFeeds)
            {
                tile.Status = feed.StatusText;
                tile.Refresh();
            }
            if (_lastSwing.style.display == DisplayStyle.Flex && _lastSwingThumb.style.backgroundImage.keyword == StyleKeyword.None)
            {
                UpdateLastSwing();  // the thumbnail is written a moment after the swing
            }
        }

        private void UpdateReplay()
        {
            var playback = _studio.Playback;
            if (!_replayBuiltForClip && playback.IsReady) RebuildReplayTiles();
            foreach (var tile in _replayTiles) tile.Refresh();
            _timeline.SetTime(playback.Time);
            _time.text = SwingUiText.TimelineText(playback);
            _play.text = playback.IsPlaying ? "Pause" : "Play";
            foreach (var b in _speedButtons) b.EnableInClassList("speed--selected", Mathf.Approximately((float)b.userData, playback.Speed));
            if (_studio.Recorder.IsBusy) _message.text = SwingUiText.RecorderBanner(_studio.Recorder);
        }

        private void UpdateSetup()
        {
            foreach (var (device, tile, status, offset) in _setupRows)
            {
                var slot = _studio.DraftSlotFor(device);
                var feed = slot != null ? _studio.Rig.FeedFor(slot) : null;
                status.text = slot == null ? "Not used" : $"{_studio.Rig.StatusOf(slot)}" + (feed != null ? $" · {feed.StatusText}" : "");
                double? ms = feed != null ? _studio.SyncOffsetMs(feed) : null;
                offset.text = ms.HasValue ? $"Measured offset: {ms.Value:+0.0;-0.0} ms" : "";
                tile.Refresh();
            }
            _syncStatus.text = _studio.SyncStatusText;
            _syncStart.text = _studio.SyncRunning ? "Stop" : "Calibrate sync";
            _syncApply.SetEnabled(!_studio.SyncRunning && _studio.SyncResults != null);
        }
    }
}
