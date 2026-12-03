using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
#if UVCCAM_UGUI
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Slider = UnityEngine.UI.Slider;  // UI Toolkit has a Slider and a Toggle too
using Toggle = UnityEngine.UI.Toggle;
#endif
using Object = UnityEngine.Object;

namespace Lulu.UvcCamera.Samples.GolfSwing.Editor
{
    /// <summary>
    /// Regenerates the sample's scenes from code: GolfSwing_UIToolkit.unity (with its panel
    /// settings) and, when uGUI is installed, GolfSwing_uGUI.unity with its prefabs. Both scenes
    /// share the same components (UvcCameraManager, SwingCameraRig, SwingRecorder,
    /// SwingPlayback, SwingImpactInput, SwingStudio); only the UI differs. Run it from
    /// Tools > Golf Swing Sample > Rebuild Scenes after changing the layout code.
    /// </summary>
    public static class GolfSwingSceneBuilder
    {
        [MenuItem("Tools/Golf Swing Sample/Rebuild Scenes")]
        public static void RebuildFromMenu()
        {
            var script = AssetDatabase.FindAssets("t:MonoScript GolfSwingSceneBuilder");
            if (script.Length == 0) throw new Exception("GolfSwingSceneBuilder.cs not found");
            string path = AssetDatabase.GUIDToAssetPath(script[0]);           // <root>/Editor/GolfSwingSceneBuilder.cs
            string root = Path.GetDirectoryName(Path.GetDirectoryName(path)).Replace('\\', '/');
            BuildAll(root);
        }

        /// <summary>Builds every scene under <paramref name="root"/> (the sample's folder, e.g. Assets/Samples/GolfSwing).</summary>
        public static void BuildAll(string root)
        {
            BuildUIToolkitScene(root);
#if UVCCAM_UGUI
            BuildUguiScene(root);
#else
            Debug.Log("[GolfSwing] com.unity.ugui is not installed: skipping the uGUI scene");
#endif
            AssetDatabase.SaveAssets();
        }

        // ---- Shared: camera and the UI-agnostic components ----

        private static void NewScene()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cameraObject = new GameObject("Main Camera") { tag = "MainCamera" };
            var camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
        }

        private static SwingStudio AddStudio()
        {
            var go = new GameObject("SwingStudio");
            go.AddComponent<UvcCameraManager>();
            var rig = go.AddComponent<SwingCameraRig>();
            var recorder = go.AddComponent<SwingRecorder>();
            var playback = go.AddComponent<SwingPlayback>();
            var input = go.AddComponent<SwingImpactInput>();
            var studio = go.AddComponent<SwingStudio>();
            Wire(rig, "_manager", go.GetComponent<UvcCameraManager>());
            Wire(recorder, "_rig", rig);
            Wire(input, "_recorder", recorder);
            Wire(studio, "_rig", rig);
            Wire(studio, "_recorder", recorder);
            Wire(studio, "_playback", playback);
            Wire(studio, "_impactInput", input);
            return studio;
        }

        private static void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (!EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), path)) throw new Exception($"could not save {path}");
            Debug.Log($"[GolfSwing] saved {path}");
        }

        private static void Wire(Object target, string field, Object value)
        {
            var so = new SerializedObject(target);
            var p = so.FindProperty(field) ?? throw new Exception($"{target.GetType().Name}.{field} not found");
            p.objectReferenceValue = value;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WireArray(Object target, string field, Object[] values)
        {
            var so = new SerializedObject(target);
            var p = so.FindProperty(field) ?? throw new Exception($"{target.GetType().Name}.{field} not found");
            p.arraySize = values.Length;
            for (int i = 0; i < values.Length; i++) p.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        // ---- UI Toolkit ----

        private static void BuildUIToolkitScene(string root)
        {
            string dir = root + "/UIToolkit";
            var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(dir + "/SwingStudio.uxml")
                       ?? throw new Exception($"{dir}/SwingStudio.uxml not found");
            var theme = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(dir + "/GolfSwingTheme.tss")
                        ?? throw new Exception($"{dir}/GolfSwingTheme.tss not found");

            string settingsPath = dir + "/GolfSwingPanelSettings.asset";
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(settingsPath);
            if (panel == null)
            {
                panel = ScriptableObject.CreateInstance<PanelSettings>();
                AssetDatabase.CreateAsset(panel, settingsPath);
            }
            panel.themeStyleSheet = theme;
            panel.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            panel.referenceResolution = new Vector2Int(1920, 1080);
            panel.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            panel.match = 0.5f;
            EditorUtility.SetDirty(panel);

            NewScene();
            var studio = AddStudio();
            var ui = new GameObject("UI");
            var doc = ui.AddComponent<UIDocument>();
            doc.panelSettings = panel;
            doc.visualTreeAsset = tree;
            var binder = ui.AddComponent<SwingStudioDocument>();
            Wire(binder, "_studio", studio);
            Save(dir + "/GolfSwing_UIToolkit.unity");
        }

#if UVCCAM_UGUI
        // ---- uGUI ----

        private static readonly Color Background = new Color32(18, 20, 24, 255);
        private static readonly Color Bar = new Color32(28, 31, 37, 255);
        private static readonly Color Panel = new Color32(30, 33, 40, 255);
        private static readonly Color TextColor = new Color32(230, 232, 236, 255);
        private static readonly Color Muted = new Color32(160, 166, 176, 255);
        private static readonly Color ButtonColor = new Color32(40, 44, 52, 255);
        private static readonly Color Green = new Color32(46, 125, 80, 255);
        private static readonly Color Red = new Color32(200, 60, 50, 255);

        private static Font _font;
        private static DefaultControls.Resources _res;

        private static void BuildUguiScene(string root)
        {
            string dir = root + "/uGUI";
            string prefabs = dir + "/Prefabs";
            Directory.CreateDirectory(prefabs);
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _res = new DefaultControls.Resources
            {
                standard = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd"),
                background = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Background.psd"),
                inputField = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/InputFieldBackground.psd"),
                knob = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Knob.psd"),
                checkmark = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/Checkmark.psd"),
                dropdown = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/DropdownArrow.psd"),
                mask = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UIMask.psd"),
            };

            SavePrefab(BuildTile("CameraTile"), prefabs + "/CameraTile.prefab");
            SavePrefab(BuildSwingItem(), prefabs + "/SwingListItem.prefab");
            SavePrefab(BuildCameraRow(), prefabs + "/SetupCameraRow.prefab");

            NewScene();
            // Load the prefabs after NewScene: opening a scene unloads assets nothing references,
            // which would turn references taken before it into nulls.
            var tilePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabs + "/CameraTile.prefab").GetComponent<CameraTileView>();
            var itemPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabs + "/SwingListItem.prefab").GetComponent<SwingListItemView>();
            var rowPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabs + "/SetupCameraRow.prefab").GetComponent<SetupCameraRowView>();
            var studio = AddStudio();
            var es = new GameObject("EventSystem");
            es.AddComponent<EventSystem>();
            es.AddComponent<StandaloneInputModule>();  // legacy Input Manager; swap for InputSystemUIInputModule with the Input System

            var canvasGo = new GameObject("Canvas", typeof(RectTransform));
            canvasGo.layer = 5;
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;
            canvasGo.AddComponent<GraphicRaycaster>();
            var view = canvasGo.AddComponent<SwingStudioCanvas>();
            Wire(view, "_studio", studio);
            Wire(view, "_tilePrefab", tilePrefab);
            Wire(view, "_swingItemPrefab", itemPrefab);
            Wire(view, "_cameraRowPrefab", rowPrefab);

            var rootPanel = Image("Root", canvasGo.transform, Background);
            Stretch(rootPanel.rectTransform);
            var rootLayout = Vertical(rootPanel.gameObject, 0, 0);

            // Top bar
            var top = Image("TopBar", rootPanel.transform, Bar);
            Prefer(top.gameObject, height: 56);
            Horizontal(top.gameObject, 8, 12);
            Prefer(Label("Title", top.transform, "Golf Swing Studio", 22, TextAnchor.MiddleLeft, TextColor, FontStyle.Bold).gameObject, width: 280);
            Wire(view, "_tabLive", Button("TabLive", top.transform, "Live", ButtonColor, 110, out _));
            Wire(view, "_tabReplay", Button("TabReplay", top.transform, "Replay", ButtonColor, 110, out _));
            Wire(view, "_tabSetup", Button("TabSetup", top.transform, "Setup", ButtonColor, 110, out _));
            var message = Label("Message", top.transform, "", 16, TextAnchor.MiddleRight, Muted);
            Prefer(message.gameObject, flexWidth: 1);
            Wire(view, "_message", message);

            var screens = UiObject("Screens", rootPanel.transform);
            Prefer(screens, flexHeight: 1);

            // Live
            var live = UiObject("Live", screens.transform);
            Stretch(live.GetComponent<RectTransform>());
            Vertical(live, 0, 0);
            var liveGrid = UiObject("LiveGrid", live.transform);
            Prefer(liveGrid, flexHeight: 1);
            Horizontal(liveGrid, 8, 8, expand: true);
            var noCamera = Label("NoCamera", live.transform, "No camera is running. Open Setup to choose cameras.", 20, TextAnchor.MiddleCenter, Muted);
            noCamera.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Stretch(noCamera.rectTransform);
            var bottom = Image("BottomBar", live.transform, Bar);
            Prefer(bottom.gameObject, height: 116);
            Horizontal(bottom.gameObject, 16, 16);
            var state = Label("RecorderState", bottom.transform, "", 22, TextAnchor.MiddleLeft, TextColor);
            Prefer(state.gameObject, flexWidth: 1);
            var lastSwing = Button("LastSwing", bottom.transform, "", Bar, 320, out var lastLabel);
            Horizontal(lastSwing.gameObject, 8, 4);
            Object.DestroyImmediate(lastLabel.gameObject);
            var thumb = RawImage("Thumb", lastSwing.transform);
            Prefer(thumb.gameObject, width: 128, height: 72);
            var lastText = Label("Label", lastSwing.transform, "Last swing", 15, TextAnchor.MiddleLeft, Muted);
            Prefer(lastText.gameObject, flexWidth: 1);
            var impact = Button("Impact", bottom.transform, "IMPACT", Red, 260, out var impactLabel);
            impactLabel.fontSize = 34;
            impactLabel.fontStyle = FontStyle.Bold;
            Wire(view, "_liveScreen", live);
            Wire(view, "_liveGrid", liveGrid.GetComponent<RectTransform>());
            Wire(view, "_recorderState", state);
            Wire(view, "_impact", impact);
            Wire(view, "_lastSwing", lastSwing);
            Wire(view, "_lastSwingThumb", thumb);
            Wire(view, "_lastSwingLabel", lastText);
            Wire(view, "_noCamera", noCamera);

            // Replay
            var replay = UiObject("Replay", screens.transform);
            Stretch(replay.GetComponent<RectTransform>());
            Vertical(replay, 0, 0);
            var body = UiObject("Body", replay.transform);
            Prefer(body, flexHeight: 1);
            var bodyLayout = Horizontal(body, 0, 0);
            bodyLayout.childForceExpandHeight = true;  // full height; widths: the grid takes what the list leaves
            var replayGrid = UiObject("ReplayGrid", body.transform);
            Prefer(replayGrid, flexWidth: 1);
            Horizontal(replayGrid, 8, 8, expand: true);
            var swingPanel = Image("SwingPanel", body.transform, new Color32(24, 27, 32, 255));
            Prefer(swingPanel.gameObject, width: 340, flexWidth: 0);
            Vertical(swingPanel.gameObject, 6, 8);
            Prefer(Label("Title", swingPanel.transform, "Swings", 19, TextAnchor.MiddleLeft, TextColor, FontStyle.Bold).gameObject, height: 32);
            var swingList = ScrollList("SwingList", swingPanel.transform);
            var transport = Image("Transport", replay.transform, Bar);
            Prefer(transport.gameObject, height: 76);
            Horizontal(transport.gameObject, 6, 12);
            Wire(view, "_frameBack", Button("FrameBack", transport.transform, "< Frame", ButtonColor, 100, out _));
            var play = Button("Play", transport.transform, "Play", Green, 110, out var playLabel);
            Wire(view, "_play", play);
            Wire(view, "_playLabel", playLabel);
            Wire(view, "_frameForward", Button("FrameForward", transport.transform, "Frame >", ButtonColor, 100, out _));
            Wire(view, "_toImpact", Button("ToImpact", transport.transform, "Impact", ButtonColor, 100, out _));
            Wire(view, "_timeline", Timeline(transport.transform));
            var time = Label("Time", transport.transform, "", 18, TextAnchor.MiddleRight, TextColor);
            Prefer(time.gameObject, width: 110);
            Wire(view, "_time", time);
            var speeds = new Object[SwingSettings.ReplaySpeeds.Length];
            for (int i = 0; i < speeds.Length; i++)
            {
                speeds[i] = Button($"Speed{i}", transport.transform, SwingUiText.SpeedLabel(SwingSettings.ReplaySpeeds[i]), ButtonColor, 64, out _);
            }
            WireArray(view, "_speedButtons", speeds);
            Wire(view, "_loop", Toggle("Loop", transport.transform, "Loop", 110));
            Wire(view, "_replayScreen", replay);
            Wire(view, "_replayGrid", replayGrid.GetComponent<RectTransform>());
            Wire(view, "_swingList", swingList);

            // Setup
            var setup = UiObject("Setup", screens.transform);
            Stretch(setup.GetComponent<RectTransform>());
            Vertical(setup, 0, 0);
            var content = ScrollList("SetupBody", setup.transform, spacing: 8, padding: 24);
            Section("Cameras", content);
            Hint("Give each camera a role. The preview shows what it sees with the settings below.", content);
            var rows = UiObject("CameraRows", content);
            Vertical(rows, 8, 0);
            Wire(view, "_cameraRows", rows.GetComponent<RectTransform>());
            Section("Recording", content);
            Wire(view, "_pre", LabeledSlider("PreSeconds", content, "Seconds before impact", out var preValue));
            Wire(view, "_preValue", preValue);
            Wire(view, "_post", LabeledSlider("PostSeconds", content, "Seconds after impact", out var postValue));
            Wire(view, "_postValue", postValue);
            Wire(view, "_memory", Hint("", content));
            Wire(view, "_bitrate", LabeledSlider("Bitrate", content, "Video quality", out var bitrateValue));
            Wire(view, "_bitrateValue", bitrateValue);
            Wire(view, "_autoReplay", Toggle("AutoReplay", Row("AutoReplayRow", content, "Replay each swing when it is saved"), "", 60));
            Wire(view, "_replaySpeed", Dropdown("ReplaySpeed", Row("ReplaySpeedRow", content, "Replay speed"), 240));
            Wire(view, "_loopReplay", Toggle("LoopReplay", Row("LoopReplayRow", content, "Loop the replay"), "", 60));
            Wire(view, "_saveFolder", Input("SaveFolder", Row("SaveFolderRow", content, "Save swings to"), 700));
            Wire(view, "_keepSwings", Input("KeepSwings", Row("KeepSwingsRow", content, "Keep the last N swings (0 = all)"), 160));
            Section("Sync between cameras", content);
            Hint("Point every camera at this screen, then start. The screen flashes for about 20 seconds (Esc stops it).", content);
            var syncRow = UiObject("SyncRow", content);
            Horizontal(syncRow, 8, 0);
            Prefer(syncRow, height: 44);
            var syncStart = Button("SyncStart", syncRow.transform, "Calibrate sync", ButtonColor, 180, out var syncLabel);
            Wire(view, "_syncStart", syncStart);
            Wire(view, "_syncStartLabel", syncLabel);
            Wire(view, "_syncApply", Button("SyncApply", syncRow.transform, "Apply offsets", ButtonColor, 180, out _));
            var syncStatus = Label("SyncStatus", syncRow.transform, "", 16, TextAnchor.MiddleLeft, Muted);
            Prefer(syncStatus.gameObject, flexWidth: 1);
            Wire(view, "_syncStatus", syncStatus);
            var footer = Image("Footer", setup.transform, Bar);
            Prefer(footer.gameObject, height: 64);
            var footerLayout = Horizontal(footer.gameObject, 10, 12);
            footerLayout.childAlignment = TextAnchor.MiddleRight;
            Wire(view, "_cancel", Button("Cancel", footer.transform, "Cancel", ButtonColor, 140, out _));
            Wire(view, "_save", Button("Save", footer.transform, "Save", Green, 140, out _));
            Wire(view, "_setupScreen", setup);

            replay.SetActive(false);
            setup.SetActive(false);
            Save(dir + "/GolfSwing_uGUI.unity");
        }

        // Prefabs

        private static GameObject BuildTile(string name)
        {
            var tile = Image(name, null, Color.black);
            tile.gameObject.AddComponent<RectMask2D>();
            Prefer(tile.gameObject, flexWidth: 1, flexHeight: 1);
            var image = RawImage("Image", tile.transform);
            var fitter = image.gameObject.AddComponent<AspectRatioFitter>();
            fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            fitter.aspectRatio = 16f / 9f;
            var label = Label("Label", tile.transform, "Camera", 18, TextAnchor.UpperLeft, TextColor, FontStyle.Bold);
            Corner(label.rectTransform, left: true);
            Outline(label);
            var status = Label("Status", tile.transform, "", 15, TextAnchor.UpperRight, new Color32(170, 220, 180, 255));
            Corner(status.rectTransform, left: false);
            Outline(status);
            var action = Button("Action", tile.transform, "Show file", new Color(0, 0, 0, 0.65f), 120, out var actionLabel);
            actionLabel.fontSize = 15;
            Object.DestroyImmediate(action.GetComponent<LayoutElement>());  // placed by anchors, not a layout
            var at = action.GetComponent<RectTransform>();
            at.anchorMin = at.anchorMax = at.pivot = new Vector2(1, 0);
            at.anchoredPosition = new Vector2(-10, 10);
            at.sizeDelta = new Vector2(120, 34);
            action.gameObject.SetActive(false);
            var v = tile.gameObject.AddComponent<CameraTileView>();
            Wire(v, "_image", image);
            Wire(v, "_fitter", fitter);
            Wire(v, "_label", label);
            Wire(v, "_status", status);
            Wire(v, "_action", action);
            Wire(v, "_actionLabel", actionLabel);
            return tile.gameObject;
        }

        private static GameObject BuildSwingItem()
        {
            var bg = Image("SwingListItem", null, new Color32(34, 38, 45, 255));
            var open = bg.gameObject.AddComponent<UnityEngine.UI.Button>();
            open.targetGraphic = bg;
            Prefer(bg.gameObject, height: 70);
            Horizontal(bg.gameObject, 8, 6);
            var thumb = RawImage("Thumb", bg.transform);
            Prefer(thumb.gameObject, width: 96, height: 54);
            var label = Label("Label", bg.transform, "", 15, TextAnchor.MiddleLeft, TextColor);
            Prefer(label.gameObject, flexWidth: 1);
            var delete = Button("Delete", bg.transform, "X", new Color32(90, 44, 44, 255), 36, out _);
            Prefer(delete.gameObject, width: 36, height: 36);
            var v = bg.gameObject.AddComponent<SwingListItemView>();
            Wire(v, "_open", open);
            Wire(v, "_delete", delete);
            Wire(v, "_thumb", thumb);
            Wire(v, "_label", label);
            Wire(v, "_background", bg);
            return bg.gameObject;
        }

        private static GameObject BuildCameraRow()
        {
            var bg = Image("SetupCameraRow", null, Panel);
            Prefer(bg.gameObject, height: 176);
            Horizontal(bg.gameObject, 12, 8);
            var tile = BuildTile("Preview");
            tile.transform.SetParent(bg.transform, false);
            Prefer(tile, width: 256, height: 144, flexWidth: 0, flexHeight: 0);

            var info = UiObject("Info", bg.transform);
            Prefer(info, width: 320);
            Vertical(info, 2, 0);
            var name = Label("Name", info.transform, "Camera", 18, TextAnchor.MiddleLeft, TextColor, FontStyle.Bold);
            var serial = Label("Serial", info.transform, "", 14, TextAnchor.MiddleLeft, Muted);
            var status = Label("Status", info.transform, "", 14, TextAnchor.MiddleLeft, Muted);
            var offset = Label("Offset", info.transform, "", 14, TextAnchor.MiddleLeft, Muted);

            var fields = UiObject("Fields", bg.transform);
            Prefer(fields, flexWidth: 1);
            Vertical(fields, 4, 0);
            var role = Dropdown("Role", Row("RoleRow", fields.transform, "Role", 140), 260);
            var options = UiObject("Options", fields.transform);
            Vertical(options, 4, 0);
            var mode = Dropdown("Mode", Row("ModeRow", options.transform, "Mode", 140), 260);
            var mirror = Toggle("Mirror", Row("MirrorRow", options.transform, "Mirror", 140), "", 60);
            var rotation = Dropdown("Rotation", Row("RotationRow", options.transform, "Rotation", 140), 160);

            var v = bg.gameObject.AddComponent<SetupCameraRowView>();
            Wire(v, "_preview", tile.GetComponent<CameraTileView>());
            Wire(v, "_name", name);
            Wire(v, "_serial", serial);
            Wire(v, "_status", status);
            Wire(v, "_offset", offset);
            Wire(v, "_role", role);
            Wire(v, "_options", options);
            Wire(v, "_mode", mode);
            Wire(v, "_mirror", mirror);
            Wire(v, "_rotation", rotation);
            return bg.gameObject;
        }

        private static void SavePrefab(GameObject go, string path)
        {
            PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
        }

        // Building blocks

        private static GameObject UiObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
            if (parent != null) go.transform.SetParent(parent, false);
            return go;
        }

        private static UnityEngine.UI.Image Image(string name, Transform parent, Color color)
        {
            var image = UiObject(name, parent).AddComponent<UnityEngine.UI.Image>();
            image.color = color;
            return image;
        }

        private static RawImage RawImage(string name, Transform parent)
        {
            var image = UiObject(name, parent).AddComponent<RawImage>();
            image.color = Color.black;
            return image;
        }

        private static Text Label(string name, Transform parent, string text, int size, TextAnchor align, Color color,
                                  FontStyle style = FontStyle.Normal)
        {
            var t = UiObject(name, parent).AddComponent<Text>();
            t.font = _font;
            t.text = text;
            t.fontSize = size;
            t.alignment = align;
            t.color = color;
            t.fontStyle = style;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;
            return t;
        }

        private static void Outline(Text t)
        {
            var o = t.gameObject.AddComponent<Shadow>();
            o.effectColor = new Color(0, 0, 0, 0.8f);
            o.effectDistance = new Vector2(1, -1);
        }

        private static UnityEngine.UI.Button Button(string name, Transform parent, string text, Color color, float width, out Text label)
        {
            var go = DefaultControls.CreateButton(_res);
            go.name = name;
            go.layer = 5;
            go.transform.SetParent(parent, false);
            go.GetComponent<UnityEngine.UI.Image>().color = color;
            label = go.GetComponentInChildren<Text>();
            label.font = _font;
            label.text = text;
            label.fontSize = 18;
            label.color = Color.white;
            Prefer(go, width: width, height: 44);
            return go.GetComponent<UnityEngine.UI.Button>();
        }

        private static Toggle Toggle(string name, Transform parent, string text, float width)
        {
            var go = DefaultControls.CreateToggle(_res);
            go.name = name;
            go.transform.SetParent(parent, false);
            var label = go.GetComponentInChildren<Text>();
            label.font = _font;
            label.text = text;
            label.fontSize = 17;
            label.color = TextColor;
            Prefer(go, width: width, height: 30);
            return go.GetComponent<Toggle>();
        }

        private static Dropdown Dropdown(string name, Transform parent, float width)
        {
            var go = DefaultControls.CreateDropdown(_res);
            go.name = name;
            go.transform.SetParent(parent, false);
            foreach (var t in go.GetComponentsInChildren<Text>(true))
            {
                t.font = _font;
                t.fontSize = 16;
            }
            Prefer(go, width: width, height: 34);
            return go.GetComponent<Dropdown>();
        }

        private static InputField Input(string name, Transform parent, float width)
        {
            var go = DefaultControls.CreateInputField(_res);
            go.name = name;
            go.transform.SetParent(parent, false);
            foreach (var t in go.GetComponentsInChildren<Text>(true))
            {
                t.font = _font;
                t.fontSize = 16;
            }
            Prefer(go, width: width, height: 34);
            return go.GetComponent<InputField>();
        }

        private static TimelineView Timeline(Transform parent)
        {
            var go = DefaultControls.CreateSlider(_res);
            go.name = "Timeline";
            go.transform.SetParent(parent, false);
            Prefer(go, flexWidth: 1, height: 30);
            var slider = go.GetComponent<Slider>();
            var area = go.transform.Find("Handle Slide Area");
            var marker = Image("ImpactMarker", area, Red);
            marker.raycastTarget = false;
            var rt = marker.rectTransform;
            rt.anchorMin = new Vector2(0.5f, 0);
            rt.anchorMax = new Vector2(0.5f, 1);
            rt.sizeDelta = new Vector2(3, 6);
            marker.transform.SetAsFirstSibling();  // under the handle
            var v = go.AddComponent<TimelineView>();
            Wire(v, "_slider", slider);
            Wire(v, "_impactMarker", rt);
            return v;
        }

        private static Slider LabeledSlider(string name, Transform parent, string label, out Text value)
        {
            var row = Row(name + "Row", parent, label);
            var go = DefaultControls.CreateSlider(_res);
            go.name = name;
            go.transform.SetParent(row, false);
            Prefer(go, width: 420, height: 24);
            value = Label("Value", row, "", 17, TextAnchor.MiddleLeft, TextColor);
            Prefer(value.gameObject, width: 140);
            return go.GetComponent<Slider>();
        }

        // A horizontal row with a label in front; returns the row for its control.
        private static Transform Row(string name, Transform parent, string label, float labelWidth = 380)
        {
            var row = UiObject(name, parent);
            var layout = Horizontal(row, 12, 0);
            layout.childAlignment = TextAnchor.MiddleLeft;
            Prefer(row, height: 38);
            Prefer(Label("Label", row.transform, label, 17, TextAnchor.MiddleLeft, TextColor).gameObject, width: labelWidth);
            return row.transform;
        }

        private static void Section(string text, Transform parent) =>
            Prefer(Label("Section " + text, parent, text, 21, TextAnchor.LowerLeft, TextColor, FontStyle.Bold).gameObject, height: 44);

        private static Text Hint(string text, Transform parent)
        {
            var t = Label("Hint", parent, text, 15, TextAnchor.MiddleLeft, Muted);
            Prefer(t.gameObject, height: 26);
            return t;
        }

        // A vertical scroll view; returns its content, which grows with its children.
        private static RectTransform ScrollList(string name, Transform parent, float spacing = 4, int padding = 0)
        {
            var go = DefaultControls.CreateScrollView(_res);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.GetComponent<UnityEngine.UI.Image>().color = new Color(0, 0, 0, 0);
            Prefer(go, flexHeight: 1, flexWidth: 1);
            var scroll = go.GetComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.scrollSensitivity = 30;
            if (scroll.horizontalScrollbar != null) Object.DestroyImmediate(scroll.horizontalScrollbar.gameObject);
            scroll.horizontalScrollbar = null;
            var content = scroll.content;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.padding = new RectOffset(padding, padding, padding / 2, padding / 2);
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return content;
        }

        private static HorizontalLayoutGroup Horizontal(GameObject go, float spacing, int padding, bool expand = false)
        {
            var l = go.AddComponent<HorizontalLayoutGroup>();
            l.spacing = spacing;
            l.padding = new RectOffset(padding, padding, padding / 2, padding / 2);
            l.childAlignment = TextAnchor.MiddleLeft;
            l.childControlWidth = true;
            l.childControlHeight = true;
            l.childForceExpandWidth = expand;
            l.childForceExpandHeight = expand;
            return l;
        }

        private static VerticalLayoutGroup Vertical(GameObject go, float spacing, int padding)
        {
            var l = go.AddComponent<VerticalLayoutGroup>();
            l.spacing = spacing;
            l.padding = new RectOffset(padding, padding, padding, padding);
            l.childControlWidth = true;
            l.childControlHeight = true;
            l.childForceExpandWidth = true;
            l.childForceExpandHeight = false;
            return l;
        }

        private static void Prefer(GameObject go, float width = -1, float height = -1, float flexWidth = -1, float flexHeight = -1)
        {
            // Not `GetComponent() ?? AddComponent()`: in the Editor a missing component is a fake null.
            if (!go.TryGetComponent<LayoutElement>(out var e)) e = go.AddComponent<LayoutElement>();
            if (width >= 0)
            {
                e.preferredWidth = width;
                e.minWidth = width;
            }
            if (height >= 0)
            {
                e.preferredHeight = height;
                e.minHeight = height;
            }
            if (flexWidth >= 0) e.flexibleWidth = flexWidth;
            if (flexHeight >= 0) e.flexibleHeight = flexHeight;
        }

        private static void Stretch(RectTransform t)
        {
            t.anchorMin = Vector2.zero;
            t.anchorMax = Vector2.one;
            t.offsetMin = Vector2.zero;
            t.offsetMax = Vector2.zero;
        }

        private static void Corner(RectTransform t, bool left)
        {
            t.anchorMin = t.anchorMax = new Vector2(left ? 0 : 1, 1);
            t.pivot = new Vector2(left ? 0 : 1, 1);
            t.anchoredPosition = new Vector2(left ? 10 : -10, -8);
            t.sizeDelta = new Vector2(360, 30);
        }
#endif
    }
}
