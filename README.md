# UVC Camera (Windows, iOS) — com.lulu.uvccamera

Frames from up to three UVC cameras, delivered to Unity with no per-frame copy or managed
allocation, safely from any thread. It runs on Windows x64 through Media Foundation, on
Unity 2022.3 or later with Direct3D 11, and on iPhone and iPad with the built-in front
camera (see [iOS](#ios)). The package only delivers frames; what you do with
them (display, recording, slow motion, computer vision) is up to your code.

## Install

- **GitHub:** *Package Manager → + → Install package from git URL…* with
  `https://github.com/luanvotrongdev/uvc-camera-unity.git#v<version>` for a release, or
  without `#v<version>` for the latest. It contains `UvcCamera.dll` and
  `UvcCamera.xcframework`. The PC needs Git.
- **Release tarball:** download `com.lulu.uvccamera-<version>.tgz` from the
  [releases](https://github.com/luanvotrongdev/uvc-camera-unity/releases), then
  *Package Manager → + → Install package from tarball…*. It contains the same libraries.
- **From the source repository** (access needed): for iOS run `native/tools/build-ios.sh` on a Mac (into
  `Runtime/Plugins/iOS/`). For Windows build the native DLL (see the repository README; the build copies
  it into `Runtime/Plugins/x86_64/`), then *Install package from disk…* with this folder's
  `package.json`.

Then **turn the package on**: add `UVCCAM_ENABLED` to *Project Settings → Player → Other
Settings → Scripting Define Symbols*, for each platform that uses it. Without the define
the package does not compile, and a player contains neither its scripts nor
`UvcCamera.xcframework` / `UvcCamera.dll`; code of yours that uses `Lulu.UvcCamera` needs
`#if UVCCAM_ENABLED`, or an asmdef with the same define constraint. Set it there, not in
`BuildPlayerOptions.extraScriptingDefines`: those reach the player's scripts only, so the
native library would be left out. A build script sees the defines of the active build
target, so switch to the target first (`-buildTarget`).

The Editor locks `UvcCamera.dll` once it is loaded. To replace it, close the Editor first.

## Quick start

```csharp
using Lulu.UvcCamera;
using UnityEngine;

public class ShowCamera : MonoBehaviour
{
    UvcCameraManager _manager;
    ICameraSource _camera;
    UvcCameraTexture _texture;

    void Start()
    {
        _manager = gameObject.AddComponent<UvcCameraManager>();   // lists cameras in Awake
        var device = _manager.Devices[0];
        Debug.Log($"{device.Name} #{device.Serial} {device.Vid:X4}:{device.Pid:X4}");
        _camera = _manager.Open(device.Symlink, UvcMode.Mjpg(1920, 1080, 30), UvcPixelFormat.NV12);
        _texture = new UvcCameraTexture(_camera);                // every frame in, newest shown
    }

    void Update() => _texture?.Update();

    void OnGUI()
    {
        if (_texture != null) GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), _texture.Texture);
    }

    void OnDestroy() => _texture?.Dispose();                    // the manager closes the camera
}
```

The *Camera Preview* sample (Package Manager → Samples) does the same, with live stats.

## iOS

The same API delivers the **built-in front camera** of iPhone and iPad (iOS 15 and later).
What to know:

- **Player Settings:** fill in *Camera Usage Description* (without it `Open` fails with
  Blocked), and lock the app to one landscape direction.
- **Permission:** the first `Open` shows the system prompt and the camera stays `Opening`
  until it is answered; then it starts, or becomes `Blocked`. `Open` never waits for the
  stream: expect `Opening`, then `Warming` and `Running`.
- **Background, calls, Split View:** the camera is `Busy` and resumes by itself.
- **Orientation:** frames are exactly as the sensor is mounted, never mirrored. On some
  devices that is upside down, so let the user turn the picture by 180°. MP4s are raw too.
- **Modes** are NV12. Use `new UvcMode { Width = 1920, Height = 1080 }.WithFps(30)`;
  `UvcMode.Mjpg(...)` and MJPG output fail with "mode not offered".
- **Identity:** use `Location` (`builtin:front`); there is no serial, VID or PID.
- **Colours** are BT.709 full range: `new UvcCameraTexture(camera)` knows.
- **Not supported:** the sync test, a second camera, recording in the background (iOS takes
  the hardware encoder away; the clip fails and its file is deleted).
- `WebCamTexture` or ARKit in the same app interrupts the camera.
- The Editor on macOS cannot open it: test on a device. The Simulator lists no camera.

## Reading frames yourself

```csharp
while (camera.TryAcquireNext(out var frame))     // every frame, in order; any thread
    using (frame)                                // gives the buffer back to the pool
        Consume(frame.Data, frame.FrameId, frame.QpcTimestamp);
```

- A `UvcFrame` borrows a buffer from a small fixed pool (32 queued frames by default). Use
  or copy it, then dispose it **promptly**:
  - If you fall behind, the oldest frames are dropped. You see gaps in `FrameId`, and
    `Stats.Dropped` goes up.
  - If you hold every buffer, new frames are dropped.
  - A frame held longer than 1 s is reported in the log.
- A frame stays valid until it is disposed, even if its camera is closed or unplugged
  first.
- In the Editor, reading `Data` after `Dispose` throws.
- `TryAcquireLatest` skips to the newest frame, for live display. `UvcCameraTexture` takes
  every frame (raising `FrameReceived` for each) and uploads only the newest.
- Geometry comes from `frame` or `camera.Format`. NV12 is tightly packed:
  `Stride == Width`, and the UV plane starts at `UvOffset == Width * Height`. BGRA32 is
  top-down with alpha 255. MJPG passthrough is one JPEG per frame.

## Modes, frame rate and warm-up

- `Open(symlink, mode, format, queueCapacity, warmupMs)` picks the native mode by exact
  size, then FOURCC (MJPG preferred when `Fourcc` is 0), then the closest frame rate.
- The requested rate is the delivered rate. A faster native mode is thinned down to it
  (`UvcMode.WithFps`), with no frame-ID gaps. Request the mode's own rate to get every
  frame.
- Warm-up discards frames for a while after the stream starts (state `Warming`):
  `UvcWarmup.Default` (1 s), `UvcWarmup.Off`, or 1 to 10000 ms. Frame IDs start at 0 after
  it.
- `camera.State` is one of `Opening`, `Warming`, `Running`, `Lost` (unplugged), `Busy`
  (another app has it), `Blocked` (privacy setting) or `Closed`.

## Cameras coming and going

`UvcCameraManager` watches for plug and unplug (`WatchDevices`, on by default). It
refreshes the device list on a worker thread and raises `DeviceAdded` / `DeviceRemoved` on
the main thread. A camera that was unplugged goes to `Lost`. When `DeviceAdded` reports it
again, dispose the old `ICameraSource` and open the camera again by symlink. Identify
cameras by `Serial` when `SerialIsUnique` is true; otherwise `Location` (the USB port) is
the best key.

## Several cameras

- **Pairing frames:** up to three cameras open at once. `UvcFrameSync` pairs their frames
  by `QpcTimestamp`, relative to camera 0, within half a frame period by default.
- **Measuring offsets:** `UvcSyncTest` measures each camera's timestamp offset against a
  flashing full-screen window. `ApplySuggestedOffsets` aligns the cameras through
  `UvcCamera.TimestampOffsetTicks`.
- **Saving offsets:** offsets are not persisted. Store them by serial and set them after
  every open.

## Recording clips

A rolling history per camera and a clip cut from it around an event (a ball impact, a
sensor trigger), written as one H.264 MP4 per camera by the DLL's encoder (hardware when the
GPU has one). Everything here is safe from the threads stated.

- **History:** `UvcFrameRing` keeps a camera's last frames in memory allocated once.
  Feed it from `UvcCameraTexture.FrameReceived` (`ring.Write(frame)`). Size it with
  `UvcFrameRing.CapacityFor(preSeconds + postSeconds, fps)`; 6 s of 1080p NV12 is about
  610 MB per camera.
- **Clip:** `UvcClipRecorder.Start(sources, impactQpc, preSeconds, postSeconds)` encodes
  impact − pre .. impact + post of every ring on a worker thread per camera, following the
  cameras through the post-roll. Poll `IsDone`, then read `Result.Files` (path, frame count,
  gaps, and `FirstFrameOffsetSeconds` to line the files up on one timeline).
- **One stitched clip:** `UvcClipRecorder.StartGrid(cameras, path, settings, impactQpc,
  preSeconds, postSeconds)` records up to four cameras into one MP4 with one encoder: each
  camera at half size in a 2x2 grid of `settings`' size (a multiple of 4; every ring holds
  frames of that size). Camera 0 sets the frames and their times; the other cells show the
  frame captured nearest to it, or black. `Result.Files[0].GridCameras` reports each camera
  (frames, repeats, black cells, offset from camera 0). Show one camera of the clip with
  `UvcGrid.CellUvRect(cell)` (for example as a `RawImage.uvRect`). By hand:
  `UvcClipWriter.WriteGrid(tiles, qpc)`.
- **Mark the event on the frame clock:** `UvcClock.Now` is QueryPerformanceCounter, the
  clock of `UvcFrame.QpcTimestamp`. For a sensor such as GTRAK, call
  `UvcClock.Now - UvcClock.FromSeconds(sensorLatency)` when it reports. (Do not use
  `Stopwatch.GetTimestamp`: under Unity's Mono it counts from another origin.)
- **One file by hand:** `UvcClipWriter.Open(path, settings)`, `Write(frame)` from a worker
  thread, `Finish()`. Disposing without Finish deletes the partial file.
- **Encoder options:** `UvcClipWriterSettings.Flags` (`UvcEncoderFlags.SoftwareOnly`,
  `SerialOpen`) and `MaxSpeedPercent` (0 = flat out; 150 = at most 1.5x real time) control
  what a trigger does to the GPU. Use them when Wi-Fi, Bluetooth or the displays falter as a
  clip is recorded. `UvcClipWriter.Encoder` and `UvcClipFile.Encoder` tell which encoder (and
  which GPU) did the work; log it with each clip.
- **Sample:** *Golf Swing Studio* (Package Manager > Samples) puts it all together: live
  view, an impact button, synced multi-camera replay with slow motion and frame stepping,
  and a setup screen, in a UI Toolkit scene and a uGUI scene. See its README.

## Threads and lifetime

- **Main thread only:** `UvcCameraManager` and `UvcCameraTexture`.
- **Any thread:** `UvcCamera` members, including `TryAcquire*` and `Dispose`. Jobs work too.
- **Closing:** the manager closes every camera on `OnDestroy`, before a domain reload and
  on quit.
- **Domain reload:** frames still borrowed at a reload can never be released, so their
  pools stay allocated until the Editor restarts. The manager logs a warning when that
  happens. Dispose every frame, and dispose `UvcCameraTexture` (it holds one).

## Diagnostics

- **Log:** DLL log lines go to the console (`UvcCameraManager` log level, `UvcLog`).
- **Profiler:** the markers `UvcCam.Acquire` and `UvcCam.Release` show the per-frame cost.
- **Leak checks:** `UvcDiagnostics.GetResourceCounts()` reports what the DLL holds
  (handles, capture threads, frame pools, borrowed frames, clip encoders). After everything
  is closed and disposed, `IsEmpty` must be true.

## Troubleshooting

| Symptom | Cause |
| --- | --- |
| `DllNotFoundException` / `EntryPointNotFoundException` | DLL missing or older than the scripts. Rebuild it and restart the Editor |
| "API version … does not match" | The DLL and the package come from different versions |
| `Open` fails with "Media Foundation not installed" | Windows N/KN edition: install the Media Feature Pack |
| State `Busy` | Another app has the camera |
| State `Blocked` | *Settings → Privacy → Camera* denies desktop apps |
| Low frame rate in a dim room | Auto exposure lengthens frames. Camera controls are a later stage |
| Drops with three cameras | Too many cameras on one USB controller. Use one controller per camera |

The C API behind this package is documented in `docs/API.md` in the repository.

## License

MIT. See [LICENSE.md](LICENSE.md).
