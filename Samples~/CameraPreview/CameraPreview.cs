using Lulu.UvcCamera;
using UnityEngine;

namespace Lulu.UvcCamera.Samples
{
    /// <summary>
    /// Opens one camera and shows it full screen with its live stats. Put it on any
    /// GameObject; it adds a <see cref="UvcCameraManager"/> if there is none.
    /// Every frame is received in order (<see cref="UvcCameraTexture.Update"/>); only the
    /// newest is drawn.
    /// </summary>
    public sealed class CameraPreview : MonoBehaviour
    {
        [Tooltip("Index into the manager's device list.")]
        [SerializeField] private int _cameraIndex;
        [SerializeField] private int _width = 1920;
        [SerializeField] private int _height = 1080;
        [Tooltip("Delivered frame rate. A faster native mode is thinned down to it.")]
        [SerializeField] private int _fps = 30;
        [SerializeField] private UvcPixelFormat _format = UvcPixelFormat.NV12;
        [Tooltip("0 = default (1000 ms), -1 = off.")]
        [SerializeField] private int _warmupMs = UvcWarmup.Default;
        [Tooltip("Use the platform's own colours (BT.601 on Windows, BT.709 on iOS); off: the two below.")]
        [SerializeField] private bool _platformColours = true;
        [SerializeField] private UvcYuvMatrix _matrix = UvcYuvMatrix.BT601;
        [SerializeField] private bool _fullRange = true;
        [SerializeField] private bool _showStats = true;

        private UvcCameraManager _manager;
        private ICameraSource _camera;
        private UvcCameraTexture _texture;
        private string _status = "starting";

        public UvcCameraTexture Texture => _texture;

        private void Start()
        {
            if (Application.isMobilePlatform)
            {
                Application.targetFrameRate = 60;  // the mobile default of 30 halves a 60 fps camera
                Screen.sleepTimeout = SleepTimeout.NeverSleep;
            }
            _manager = GetComponent<UvcCameraManager>();
            if (_manager == null) _manager = gameObject.AddComponent<UvcCameraManager>();
            var devices = _manager.Devices;
            if (_cameraIndex < 0 || _cameraIndex >= devices.Count)
            {
                _status = $"no camera at index {_cameraIndex} ({devices.Count} found)";
                return;
            }
            var device = devices[_cameraIndex];
            if (!TryPickMode(device, out var mode))
            {
                _status = $"{device.Name}: no {_width}x{_height} mode";
                return;
            }
            try
            {
                _camera = _manager.Open(device.Symlink, mode, _format, warmupMs: _warmupMs);
                _texture = _platformColours ? new UvcCameraTexture(_camera) : new UvcCameraTexture(_camera, _matrix, _fullRange);
                _status = $"{device.Name}: {mode} as {_format}";
            }
            catch (System.Exception e)
            {
                _status = $"{device.Name}: {e.Message}";
                Debug.LogException(e);
            }
        }

        // The requested size at the requested fps; the DLL picks the closest native fps,
        // preferring MJPG where there is one, and thins a faster mode down to the request.
        private bool TryPickMode(UvcDeviceInfo device, out UvcMode mode)
        {
            foreach (var m in device.Modes)
            {
                if (m.Width == _width && m.Height == _height)
                {
                    mode = new UvcMode { Fourcc = 0, Width = _width, Height = _height }.WithFps(_fps);
                    return true;
                }
            }
            mode = default;
            return false;
        }

        private void Update()
        {
            _texture?.Update();
        }

        private void OnGUI()
        {
            var screen = new Rect(0, 0, Screen.width, Screen.height);
            if (_texture != null) GUI.DrawTexture(screen, _texture.Texture, ScaleMode.ScaleToFit, false);
            if (!_showStats) return;
            string text = _status;
            if (_texture != null)
            {
                var s = _camera.Stats;
                text += $"\n{_camera.State}  {s.MeasuredFps:0.0} fps  received {_texture.FramesReceived}" +
                        $"  missed {_texture.FramesMissed}  dropped {s.Dropped}";
            }
            GUI.Label(new Rect(10, 10, screen.width - 20, 60), text);
        }

        private void OnDestroy()
        {
            _texture?.Dispose();
            _camera?.Dispose();
            _texture = null;
            _camera = null;
        }
    }
}
