using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Lulu.UvcCamera.Tests.Runtime
{
    // Cost per frame (docs/PLAN.md, Testing: "Cost per frame"): acquire + release under
    // 0.05 ms, and no managed allocation per frame, either for a raw consumer or for
    // UvcCameraTexture. Runs on any camera (its first mode, NV12 output); ignored without one.
    [Category("Hardware")]
    public class FrameCostTests
    {
        private const double MaxAcquireReleaseMs = 0.05;
        private const int SkipFrames = 5;  // first calls JIT-compile and create textures

        private GameObject _go;
        private UvcCameraManager _manager;
        private ICameraSource _camera;

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("UvcCameraManager (cost test)");
            _manager = _go.AddComponent<UvcCameraManager>();
            var device = _manager.Devices.FirstOrDefault(d => d.Modes.Count > 0);
            if (device == null) Assert.Ignore("No camera connected.");
            _camera = _manager.Open(device.Symlink, device.Modes[0], UvcPixelFormat.NV12, warmupMs: UvcWarmup.Off);
        }

        [TearDown]
        public void TearDown()
        {
            // Destroy is deferred to the end of the frame: close now, so the next test can open.
            if (_manager != null) _manager.CloseAll();
            if (_go != null) Object.Destroy(_go);
        }

        [UnityTest]
        public IEnumerator AcquireAndReleaseAreCheapAndAllocateNothing()
        {
            long ticks = 0, allocated = 0;
            int measured = 0, seen = 0;
            float end = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < end && measured < 60)
            {
                while (true)
                {
                    long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
                    long t0 = Stopwatch.GetTimestamp();
                    if (!_camera.TryAcquireNext(out var frame)) break;
                    byte first = frame.Data[0];  // touch the buffer the way a consumer would
                    frame.Dispose();
                    long t1 = Stopwatch.GetTimestamp();
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
                    _ = first;
                    if (++seen <= SkipFrames) continue;
                    ticks += t1 - t0;
                    allocated += bytes;
                    measured++;
                }
                yield return null;
            }
            Assert.Greater(measured, 10, $"too few frames ({measured}) in 4 s");
            double meanMs = ticks * 1000.0 / Stopwatch.Frequency / measured;
            UnityEngine.Debug.Log($"[UvcCamera] acquire + release: {meanMs * 1000:0.0} us mean over {measured} frames, " +
                                  $"{allocated} bytes allocated");
            Assert.Less(meanMs, MaxAcquireReleaseMs, "mean acquire + release time (ms)");
            Assert.AreEqual(0, allocated, "managed bytes allocated by acquire + read + release");
        }

        [UnityTest]
        public IEnumerator CameraTextureUploadsWithoutManagedAllocation()
        {
            using var texture = new UvcCameraTexture(_camera);
            long allocated = 0;
            int updates = 0;
            float end = Time.realtimeSinceStartup + 4f;
            while (Time.realtimeSinceStartup < end && texture.FramesShown < 60)
            {
                bool measure = texture.FramesShown > SkipFrames;
                long before = GC.GetAllocatedBytesForCurrentThread();
                texture.Update();
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                if (measure)
                {
                    allocated += bytes;
                    updates++;
                }
                yield return null;
            }
            Assert.Greater(texture.FramesShown, SkipFrames + 10, "too few frames shown in 4 s");
            UnityEngine.Debug.Log($"[UvcCamera] UvcCameraTexture: {updates} updates, {allocated} bytes allocated");
            Assert.AreEqual(0, allocated, "managed bytes allocated by UvcCameraTexture.Update");
        }
    }
}
