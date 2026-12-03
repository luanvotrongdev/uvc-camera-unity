# Changelog

All notable changes to this package. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/); versions follow
[Semantic Versioning](https://semver.org/). The native API version (`UVCCAM_API_VERSION`)
is listed with each release.

## [1.1.0] - Unreleased

Native API version 7.

### Breaking

- The package is opt-in. Add `UVCCAM_ENABLED` to *Scripting Define Symbols* for each platform
  that uses it, or `Lulu.UvcCamera` does not compile. Without the define a player contains
  neither the C# bindings nor `UvcCamera.xcframework` / `UvcCamera.dll`. Samples imported from
  an earlier version must be imported again to get the same constraint. See the README,
  *Install*.

### Recording

- Encoder options, for PCs where Wi-Fi, Bluetooth or the displays falter when a clip is
  recorded (`docs/encoder-trigger-disruption.md`): `UvcClipWriterSettings.Flags`
  (`UvcEncoderFlags.SoftwareOnly` keeps the GPU out entirely, `SerialOpen` keeps cameras from
  starting GPU encoder sessions at the same instant) and `MaxSpeedPercent` (encode a pre-roll
  at most this fast relative to real time instead of flat out). The defaults behave as before.
- `UvcClipWriter.Encoder` and `UvcClipFile.Encoder`: the encoder that wrote the file, its
  vendor and GPU adapter. The DLL logs the same at INFO, and the encode speed at Finish.
- One stitched clip, one encoder (ADR 0005): `UvcClipRecorder.StartGrid` records up to four
  cameras into one MP4, each at half size in a 2x2 grid, paired to camera 0 by capture time;
  `UvcClipFile.GridCameras` reports each camera. `UvcClipWriter.WriteGrid`, `UvcGridTile`,
  `UvcGrid.CellUvRect` and `UvcFrameRingReader.TryPeekTimestamp`. Native:
  `UvcCam_EncoderWriteNv12Grid`, `UvcGridTile`, `UVC_GRID_MAX_TILES`.
- Native: `UvcEncoderParams.flags` and `maxSpeedPercent` (were `reserved`),
  `UVC_ENCODER_FLAG_SOFTWARE_ONLY`, `UVC_ENCODER_FLAG_SERIAL_OPEN`, `UvcCam_EncoderGetInfo`.
  `uvc-probe record` gains `--preroll`, `--flags` and `--max-speed`.

### iOS

- The built-in front camera of iPhone and iPad (iOS 15 and later), through the same API:
  device list, modes, read-only controls, capture as NV12 or BGRA32, stats, timestamps on
  `UvcClock`, and the clip encoder. Frames arrive raw (not turned, not mirrored). Not
  supported: MJPG, the sync test, more than one camera. See the README, *iOS*.
- `UvcCameraTexture(camera)`: uses the platform's colours (BT.601 on Windows as before,
  BT.709 on iOS). The constructor with a matrix is unchanged.
- A build-time warning when the iOS camera usage text is empty.
- GolfSwing on iPhone and iPad: touch-sized layout, safe area, memory limits, Files app.
  Thumbnails now show the mirror and rotation settings (Windows too).

## [1.0.0] - Unreleased

First release. Native API version 6. Not tagged until Gate 4 (a 60-minute three-camera soak
on the reference cameras) passes. MIT license.

### Camera information

- List cameras with name, symlink, VID/PID, USB location, serial number (with Windows'
  uniqueness flag), native modes and a read-only snapshot of the camera controls
  (`UvcCameraManager.Devices`, `RefreshDevices`, `RefreshDevicesAsync`).
- Plug and unplug events: `DeviceAdded` / `DeviceRemoved`, debounced, with the device list
  refreshed on a worker thread.

### Capture

- Up to three cameras at once, each with its own capture thread and a fixed frame pool.
- Output as NV12 (the default), BGRA32 or MJPG passthrough. Output is tightly packed and
  top-down.
- Borrowed frames (`UvcFrame`) with no copy and no managed allocation. Frames stay valid
  after their camera closes. `TryAcquireNext` (every frame, in order) and
  `TryAcquireLatest`.
- Camera states (Opening, Warming, Running, Lost, Busy, Blocked, Closed), stats, startup
  warm-up (1 s by default), and the requested frame rate as the delivered rate, thinning a
  faster mode.
- `UvcCameraTexture`: every frame received, the newest uploaded to an RGB `RenderTexture`
  (BT.601/BT.709, full or video range), with no per-frame allocation.

### Timestamps and sync

- A capture timestamp on the shared QPC clock for every frame (`UvcClock`).
- `UvcFrameSync`: pairs frames across cameras relative to camera 0.
- `UvcSyncTest`: measures each camera's timestamp offset against a flashing screen.
  `UvcCamera.TimestampOffsetTicks` applies the calibration.

### Recording (API version 6)

- H.264 clip encoder in the DLL (`UvcCam_Encoder*`, C# `UvcClipWriter`): NV12 frames in, one
  MP4 out, hardware encoder when available, timed from the frames' QPC timestamps.
- `UvcFrameRing`: a camera's frame history in memory allocated once; one reader pins
  frames, the writer drops rather than overwrites them.
- `UvcClipRecorder`: the seconds before and after an event from every camera, one MP4 each,
  encoded on worker threads while the cameras keep running.
- `UvcClock.Now` and `UvcClock.FromSeconds`, to mark an event (a sensor trigger) on the
  frame clock.
- `uvc-probe record`.
- Sample *Golf Swing Studio*: live view from up to 3 cameras, an impact button (Space),
  synced replay (½ to ⅛ speed, frame stepping, timeline with the impact marked), a swing
  library, and a setup screen (camera roles, modes, mirror, rotation, seconds before and
  after the impact, sync calibration), in a UI Toolkit scene and a uGUI scene.

### Diagnostics and hardening

- DLL log lines go to the Unity console (`UvcLog`). A frame held longer than 1 s is warned
  about once.
- `UvcDiagnostics.GetResourceCounts()`: what the DLL holds (handles, sessions, capture
  threads, frame pools, borrowed frames, pool memory, clip encoders), for leak checks.
- Profiler markers `UvcCam.Acquire` and `UvcCam.Release`.
- Every camera closes on `OnDestroy`, before a domain reload and on quit. The manager warns
  when frames are still borrowed at a reload.
- Tested:
  - Native unit, API and hardware tests, also under AddressSanitizer.
  - EditMode tests, including 50 Play Mode enter/exit cycles with cameras open.
  - PlayMode hardware tests, including cost per frame (acquire + release under 0.05 ms, no
    managed allocation).
  - Soak tools: `uvc-probe capture --soak` and the sandbox soak player.

### Known limits

- Windows x64 only, Direct3D 11.
- Camera controls are read-only (setting them is a later stage).
- Synchronization is software-only: paired frames are up to half a frame period apart.
