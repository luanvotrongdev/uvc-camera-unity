using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Lulu.UvcCamera.Tests.Runtime
{
    // PlayMode hardware tests: need the native library and a camera. On a camera with an MJPG
    // mode (Windows) that mode is used; otherwise (iOS) 1080p30 or the first mode, and the
    // MJPG-only checks are skipped. Ignored (not failed) when no camera is connected.
    [Category("Hardware")]
    public class HardwareTests
    {
        private GameObject _go;
        private UvcCameraManager _manager;
        private UvcDeviceInfo _device;
        private UvcMode _mode;
        private bool _mjpg;
        private UvcPixelFormat _native;  // MJPG when the camera has it, else NV12

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("UvcCameraManager (test)");
            _manager = _go.AddComponent<UvcCameraManager>();  // Awake refreshes devices
            _device = _manager.Devices.FirstOrDefault(d => d.Modes.Any(m => m.Fourcc == UvcFourcc.MJPG));
            _mjpg = _device != null;
            _native = _mjpg ? UvcPixelFormat.MJPG : UvcPixelFormat.NV12;
            _device ??= _manager.Devices.FirstOrDefault(d => d.Modes.Count > 0);
            if (_device == null) Assert.Ignore("No camera connected.");
            if (_mjpg)
            {
                _mode = _device.Modes.First(m => m.Fourcc == UvcFourcc.MJPG);  // largest, fastest first
            }
            else
            {
                var hd = _device.Modes.Where(m => m.Width == 1920 && m.Height == 1080 && m.Fps == 30).ToList();
                _mode = hd.Count > 0 ? hd[0] : _device.Modes[0];
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (_go != null) UnityEngine.Object.Destroy(_go);  // OnDestroy closes every camera
        }

        [Test]
        public void DllApiVersionMatchesBindings()
        {
            Assert.AreEqual(Native.UvcNative.ApiVersion, Native.UvcNative.UvcCam_GetApiVersion());
        }

        [Test]
        public void DeviceInfoIsFilledIn()
        {
            Assert.IsFalse(string.IsNullOrEmpty(_device.Name));
            Assert.IsFalse(string.IsNullOrEmpty(_device.Symlink));
            if (_mjpg) Assert.That(_device.Vid != 0 || _device.Pid != 0);  // a USB camera
            else Assert.IsFalse(string.IsNullOrEmpty(_device.Location));
            Assert.IsNotEmpty(_device.Modes);
        }

        // Every frame in order, the advertised geometry, and the borrow contract.
        [UnityTest]
        public IEnumerator FramesArriveInOrderAndAreReleased()
        {
            var cam = (UvcCamera)_manager.Open(_device.Symlink, _mode, UvcPixelFormat.NV12, warmupMs: UvcWarmup.Off);
            Assert.AreEqual(UvcPixelFormat.NV12, cam.Format.PixelFormat);
            Assert.AreEqual(_mode.Width, cam.Format.Width);

            long lastId = -1;
            int received = 0;
            float end = Time.realtimeSinceStartup + 2f;
            while (Time.realtimeSinceStartup < end)
            {
                while (cam.TryAcquireNext(out var frame))
                {
                    using (frame)
                    {
                        Assert.Greater(frame.FrameId, lastId);
                        lastId = frame.FrameId;
                        Assert.AreEqual(cam.Format.MaxByteCount, frame.ByteCount);
                        Assert.AreEqual(frame.ByteCount, frame.Data.Length);
                        received++;
                    }
                }
                yield return null;
            }
            Assert.Greater(received, 3);
            Assert.AreEqual(UvcCameraState.Running, cam.State);
            Assert.AreEqual(1, _manager.OpenCameras.Count);
            cam.Dispose();
            Assert.AreEqual(UvcCameraState.Closed, cam.State);
            Assert.AreEqual(0, _manager.OpenCameras.Count, "a disposed camera leaves the manager's list");
        }

        [UnityTest]
        public IEnumerator DisposedFrameCannotBeReadAndDoubleDisposeIsHarmless()
        {
            var cam = _manager.Open(_device.Symlink, _mode, _native);
            UvcFrame frame = default;
            float end = Time.realtimeSinceStartup + 5f;
            while (!cam.TryAcquireNext(out frame) && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(frame.IsValid, "no frame within 5 s");
            if (_mjpg) Assert.AreEqual(0xFF, frame.Data[0], "MJPG frames start with a JPEG marker");

            var copy = frame;  // same borrowed frame
            frame.Dispose();
            copy.Dispose();    // harmless
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            // Unity throws ObjectDisposedException, a subclass of InvalidOperationException.
            Assert.Catch<InvalidOperationException>(() => { var _ = copy.Data; });
#endif
            cam.Dispose();
        }

        [UnityTest]
        public IEnumerator DefaultWarmupHoldsFramesThenStartsAtZero()
        {
            var cam = _manager.Open(_device.Symlink, _mode, _native);  // UvcWarmup.Default: 1000 ms
            // iOS starts the stream after Open returns (Opening); Windows is warming up already.
            Assert.That(cam.State, Is.EqualTo(UvcCameraState.Warming).Or.EqualTo(UvcCameraState.Opening));
            Assert.IsFalse(cam.TryAcquireNext(out _));

            UvcFrame first = default;
            float end = Time.realtimeSinceStartup + 6f;
            while (!cam.TryAcquireNext(out first) && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(first.IsValid, "no frame within 6 s");
            Assert.AreEqual(0, first.FrameId);
            Assert.AreEqual(UvcCameraState.Running, cam.State);
            first.Dispose();
            cam.Dispose();
        }

        // The display path: every frame received in order through UvcCameraTexture, newest shown.
        [UnityTest]
        public IEnumerator CameraTextureReceivesEveryFrame()
        {
            var cam = _manager.Open(_device.Symlink, _mode, UvcPixelFormat.NV12, warmupMs: UvcWarmup.Off);
            var texture = new UvcCameraTexture(cam);
            float end = Time.realtimeSinceStartup + 2f;
            while (Time.realtimeSinceStartup < end)
            {
                texture.Update();
                yield return null;
            }
            Assert.Greater(texture.FramesReceived, 3);
            Assert.AreEqual(0, texture.FramesMissed, "frame-id gaps");
            Assert.Greater(texture.FramesShown, 0);
            Assert.AreEqual(0, cam.Stats.Dropped);
            texture.Dispose();
            cam.Dispose();
        }

        [Test]
        public void OpeningTheSameCameraTwiceThrows()
        {
            var cam = _manager.Open(_device.Symlink, _mode, _native);
            var e = Assert.Throws<UvcException>(() => _manager.Open(_device.Symlink, _mode, _native));
            Assert.AreEqual(Native.UvcResult.E_ALREADY_OPEN, e.HResult32);
            cam.Dispose();
        }

        [Test]
        public void CloseAllClosesEveryCamera()
        {
            var cam = _manager.Open(_device.Symlink, _mode, _native);
            _manager.CloseAll();
            Assert.IsTrue(((UvcCamera)cam).IsDisposed);
            Assert.AreEqual(UvcCameraState.Closed, cam.State);
            Assert.AreEqual(0, _manager.OpenCameras.Count);
        }

        // A camera without MJPG refuses MJPG, as a source and as an output.
        [Test]
        public void MjpgIsRefusedByACameraWithoutIt()
        {
            if (_mjpg) Assert.Ignore("This camera has MJPG modes.");
            var source = UvcMode.Mjpg(_mode.Width, _mode.Height, 30);
            var e = Assert.Throws<UvcException>(() => _manager.Open(_device.Symlink, source));
            Assert.AreEqual(Native.UvcResult.E_MODE_NOT_FOUND, e.HResult32);
            e = Assert.Throws<UvcException>(() => _manager.Open(_device.Symlink, _mode, UvcPixelFormat.MJPG));
            Assert.AreEqual(Native.UvcResult.E_MODE_NOT_FOUND, e.HResult32);
        }

        // Frame timestamps and UvcClock.Now are one clock: a frame is taken before it arrives,
        // and not long before.
        [UnityTest]
        public IEnumerator FrameTimestampsAreOnTheClock()
        {
            var cam = _manager.Open(_device.Symlink, _mode, UvcPixelFormat.NV12, warmupMs: UvcWarmup.Off);
            UvcFrame frame = default;
            float end = Time.realtimeSinceStartup + 6f;
            while (!cam.TryAcquireLatest(out frame) && Time.realtimeSinceStartup < end) yield return null;
            Assert.IsTrue(frame.IsValid, "no frame within 6 s");
            double age = UvcClock.ToSeconds(UvcClock.Now - frame.QpcTimestamp);
            frame.Dispose();
            cam.Dispose();
            Assert.That(age, Is.InRange(0.0, 1.0));
        }

        // Nothing is left behind after many quick open/close cycles.
        [UnityTest]
        public IEnumerator RepeatedOpenAndCloseLeavesNothingBehind()
        {
            for (int i = 0; i < 10; i++)
            {
                var cam = _manager.Open(_device.Symlink, _mode, UvcPixelFormat.NV12, warmupMs: UvcWarmup.Off);
                if (i % 2 == 0) yield return new WaitForSecondsRealtime(0.5f);
                cam.Dispose();
                var counts = UvcDiagnostics.GetResourceCounts();
                Assert.IsTrue(counts.IsEmpty, $"cycle {i}: {counts}");
            }
        }
    }
}
