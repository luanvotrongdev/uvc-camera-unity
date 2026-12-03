# Golf Swing Studio (sample)

Watch yourself live from up to three cameras, press **Impact** (or Space) when you hit the
ball, and the seconds before and after it are saved from every camera into one H.264 MP4:
each camera at half size in a 2x2 grid, so a single encoder records the swing. The swing
then replays on its own, every camera in sync, in slow motion if you like.

**One video or one per camera.** Stitching needs every camera at the same size (a multiple
of 4, as 1920x1080 and 1280x720 are) and at most four cameras; camera 0 (the first enabled
slot) sets the video's frames and rate, and each other camera shows its frame captured
nearest in time. When the cameras differ in size the swing is saved one MP4 per camera
instead, with a warning in the log. To always save full-size files per camera, set
`"separateFilesPerCamera": true` in `settings.json` (one encoder per camera). Swings saved
by earlier versions (one file per camera) still replay.

Open `UIToolkit/GolfSwing_UIToolkit.unity` or `uGUI/GolfSwing_uGUI.unity` and press Play.
On the first run the setup screen opens with the connected cameras already given roles.

**Needs:** Windows x64, or iOS 15 and later (see [On iPhone and iPad](#on-iphone-and-ipad)), the Video and UI Toolkit modules (on in new projects), and
`com.unity.ugui` for the uGUI scene (its assembly compiles only when uGUI is installed).
The uGUI scene's EventSystem uses the legacy Input Manager; with the Input System package,
swap its module for `InputSystemUIInputModule`.

## Screens

- **Setup:** each connected camera with a live preview, its serial (or "matched by USB
  port" when it has no unique one), a role (Face-On, Down-the-Line, Rear, Overhead, or not
  used), a mode, mirror and rotation. Below: seconds before and after the impact (with the
  memory it takes), video quality, auto-replay, replay speed, loop, where swings are saved,
  how many to keep, and a sync calibration that films a flashing screen to measure each
  camera's timestamp offset. Changes preview live; **Save** keeps them (JSON in
  `persistentDataPath/GolfSwing/settings.json`), **Cancel** goes back.
- **Live:** every camera side by side with its fps, the recorder's state, the **Impact**
  button, and the last swing's thumbnail (click to replay it).
- **Replay:** the swing from every camera, a timeline with the impact marked in red, frame
  back / play / frame forward, jump to impact, 1× ½× ¼× ⅛×, loop, a **Show file** button on
  each camera that opens Explorer with that MP4 selected, and the list of saved swings
  (click to open, X to delete).

## On iPhone and iPad

The built-in front camera is the only camera. Frames come as the sensor is mounted, so on
some devices the picture is upside down at first: set **Rotation** to 180° in Setup once.
Rotation and mirror apply to the live view, the replay and the thumbnails; the MP4 itself
keeps the raw orientation.

- **Lock the app to one landscape direction** (Player Settings > Resolution and Presentation
  > Default Orientation: Landscape Left). If it may turn around, the rotation has to be
  changed each time.
- **Fill in Player Settings > iOS > Camera Usage Description.** The sample's post-build step
  adds a text if there is none, and shares the app's Documents folder so **Show file** can
  open the Files app (`Editor/GolfSwingIosPostBuild.cs`).
- **Memory:** the frame history holds uncompressed frames (1080p30 for 6 s is about 660 MB).
  A new camera gets 1080p30 only if that stays within a quarter of the device's memory, else
  720p30; settings above 40% are not saved.
- Leaving the app while a swing is being recorded or saved cancels that swing. The camera
  pauses in the background and resumes by itself.
- Sync calibration is hidden: it needs two cameras.

## Components

The two scenes share every component on the `SwingStudio` GameObject; only the UI differs.

| Component | Does |
| --- | --- |
| `UvcCameraManager` | The package's device list and camera lifetime |
| `SwingCameraRig` | Opens one camera per enabled slot (matched by serial, USB location, then symlink), keeps a live texture and a frame history (`UvcFrameRing`) for each, and reopens cameras that are plugged back in |
| `SwingRecorder` | `MarkImpact()` / `MarkImpact(qpcTicks)`: starts `UvcClipRecorder.StartGrid` over every camera's history and writes `saveFolder/yyyyMMdd-HHmmss/` with `swing.mp4` (or `<role>.mp4` per camera), `swing.json` and `thumb.png`. Each camera's entry in `swing.json` records its `cell` in the stitched video |
| `SwingImpactInput` | The sample's trigger: Space, and `Press()` for buttons |
| `SwingPlayback` | One `VideoPlayer` per file on one timeline, placed by each file's `firstFrameOffsetSeconds`; a stitched video's cells are copied into each camera's texture (`UvcGrid.CellUvRect`). Native playback at ½× and faster, frame-accurate seeking below that and when paused or stepping |
| `SwingLibrary` | Lists, loads, deletes and prunes saved swings |
| `SwingStudio` | The presenter: screens, the settings draft, the swing list, sync calibration, and every command the UIs call |
| `SwingStudioDocument` / `SwingStudioCanvas` | The UI Toolkit and uGUI front-ends: they read SwingStudio's state and call its methods, nothing else |

## Using a launch monitor (GTRAK)

Replace `SwingImpactInput` with a component that receives the sensor's event and calls

```csharp
long impact = UvcClock.Now - UvcClock.FromSeconds(sensorLatencySeconds);
recorder.MarkImpact(impact);
```

`UvcClock.Now` is QueryPerformanceCounter, the clock every frame is stamped with. If the
sensor gives its own timestamp, convert it to that clock instead. Impacts that arrive while
the previous swing is still being saved are ignored.

## Changing the layout

The scenes are generated by `Editor/GolfSwingSceneBuilder.cs` (**Tools > Golf Swing Sample >
Rebuild Scenes**). Edit `UIToolkit/SwingStudio.uxml` and `.uss` freely; for uGUI, edit the
scene and prefabs directly, or change the builder and rebuild (that overwrites them).
