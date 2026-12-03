using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Lulu.UvcCamera.Tests.Runtime
{
    // The recording pipeline on a real camera: UvcCameraTexture.FrameReceived -> UvcFrameRing
    // -> UvcClipRecorder -> MP4. Any camera mode works (NV12 output). Ignored without a camera.
    [Category("Hardware")]
    public class ClipRecordingHardwareTests
    {
        private GameObject _go;
        private UvcCameraManager _manager;
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("UvcCameraManager (clip test)");
            _manager = _go.AddComponent<UvcCameraManager>();
            if (_manager.Devices.Count == 0 || _manager.Devices[0].Modes.Count == 0) Assert.Ignore("No camera connected.");
            _dir = Path.Combine(Path.GetTempPath(), "uvccam-clip-hw-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            if (_go != null) Object.Destroy(_go);
            if (_dir != null && Directory.Exists(_dir)) Directory.Delete(_dir, true);
        }

        [UnityTest]
        public IEnumerator RecordsTheWindowAroundAnImpactFromTheLiveStream()
        {
            var device = _manager.Devices[0];
            // 1080p or less: hardware H.264 encoders do not take every still-photo size.
            var native = device.Modes.FirstOrDefault(m => m.Width <= 1920 && m.Height <= 1080);
            if (native.Width == 0) native = device.Modes.First();
            const int fps = 30;
            var mode = new UvcMode { Width = native.Width, Height = native.Height }.WithFps(fps);
            var cam = _manager.Open(device.Symlink, mode, UvcPixelFormat.NV12);
            var texture = new UvcCameraTexture(cam);
            var ring = new UvcFrameRing(UvcFrameRing.CapacityFor(3, fps),
                                        System.Math.Max(cam.Format.MaxByteCount, cam.Format.Width * cam.Format.Height * 3 / 2));
            texture.FrameReceived += (in UvcFrame f) => ring.Write(f);
            try
            {
                // 2 s of history after warm-up, then the impact; 1 s before and 0.5 s after it.
                float until = Time.realtimeSinceStartup + 10;
                while (texture.FramesReceived < 2 * fps && Time.realtimeSinceStartup < until)
                {
                    texture.Update();
                    yield return null;
                }
                Assert.GreaterOrEqual(texture.FramesReceived, 2 * fps, "the camera delivered too few frames");
                long impact = UvcClock.Now;
                Assert.IsTrue(ring.TryGetNewestTimestamp(out long newest));
                Assert.That(UvcClock.ToSeconds(impact - newest), Is.InRange(-0.05, 1.0),
                            "UvcClock.Now and the frame timestamps must be the same clock");
                string path = Path.Combine(_dir, "clip.mp4");
                var settings = UvcClipWriterSettings.For(cam.Format, fps);
                using var rec = UvcClipRecorder.Start(new[] { new UvcClipSource { Ring = ring, Path = path, Settings = settings, Name = "cam" } },
                                                      impact, 1.0, 0.5);
                until = Time.realtimeSinceStartup + 15;
                while (!rec.IsDone && Time.realtimeSinceStartup < until)
                {
                    texture.Update();  // keep the ring fed through the post-roll
                    yield return null;
                }
                Assert.IsTrue(rec.IsDone, "the recorder did not finish");
                var file = rec.Result.Files[0];
                Assert.IsTrue(file.Succeeded, file.Error);
                Assert.IsTrue(File.Exists(path));
                Assert.That(file.Frames, Is.InRange(40, 47), "1.5 s at 30 fps");
                Assert.That(file.FirstFrameOffsetSeconds, Is.InRange(0.0, 0.1));
                Assert.That(file.LastFrameOffsetSeconds, Is.InRange(1.4, 1.5));
                Assert.Greater(new FileInfo(path).Length, 10_000);
            }
            finally
            {
                texture.Dispose();
                cam.Dispose();
                ring.Dispose();
            }
            yield return null;
            Assert.IsTrue(UvcDiagnostics.GetResourceCounts().IsEmpty, UvcDiagnostics.GetResourceCounts().ToString());
        }
    }
}
