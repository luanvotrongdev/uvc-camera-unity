using System;
using System.Collections.Generic;
using Lulu.UvcCamera.Native;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Lulu.UvcCamera.Tests.Editor
{
    // UvcFrameSync against fake cameras with chosen capture times (in ms on the QPC clock).
    public unsafe class UvcFrameSyncTests
    {
        private byte* _buffer;

        [SetUp]
        public void Alloc() => _buffer = (byte*)UnsafeUtility.Malloc(16, 16, Allocator.Persistent);

        [TearDown]
        public void Free() => UnsafeUtility.Free(_buffer, Allocator.Persistent);

        private sealed class TimedCamera : ICameraSource
        {
            private readonly Queue<UvcFrameNative> _frames = new Queue<UvcFrameNative>();
            private long _nextId;
            private readonly byte* _data;
            public TimedCamera(byte* data) { _data = data; }

            public void Add(params double[] ms)
            {
                foreach (double t in ms)
                {
                    _frames.Enqueue(new UvcFrameNative
                    {
                        data = _data, frameId = _nextId++, byteCount = 16, width = 4, height = 4,
                        qpcTimestamp = (long)(t / 1000.0 * UvcClock.Frequency),
                        pixelFormat = (int)UvcPixelFormat.MJPG,
                    });
                }
            }

            public int Queued => _frames.Count;
            public string Symlink => "fake";
            public UvcFormatInfo Format => default;
            public UvcCameraState State => UvcCameraState.Running;
            public int LastResult => 0;
            public UvcCameraStats Stats => default;
            public bool TryAcquireNext(out UvcFrame frame)
            {
                if (_frames.Count == 0) { frame = default; return false; }
                var f = _frames.Dequeue();
                frame = new UvcFrame(0, f);  // handle 0: releasing is a harmless no-op
                return true;
            }
            public bool TryAcquireLatest(out UvcFrame frame) => TryAcquireNext(out frame);
            public void Dispose() { }
        }

        private static double Ms(in UvcFrame f) => UvcClock.ToSeconds(f.QpcTimestamp) * 1000.0;

        private static List<(double a, double b)> Drain(UvcFrameSync sync)
        {
            var sets = new List<(double, double)>();
            var set = new UvcFrame[2];
            while (sync.TryGetSet(set))
            {
                sets.Add((Ms(set[0]), Ms(set[1])));
                foreach (var f in set) f.Dispose();
            }
            return sets;
        }

        [Test]
        public void ToleranceDefaultsToHalfAPeriod()
        {
            var a = new TimedCamera(_buffer);
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, a }, fps: 30))
                Assert.AreEqual(1.0 / 60, sync.Tolerance, 1e-12);
            using (var sync = new UvcFrameSync(new ICameraSource[] { a }, toleranceSeconds: 0.005))
                Assert.AreEqual(0.005, sync.Tolerance, 1e-12);
            Assert.Throws<ArgumentException>(() => new UvcFrameSync(new ICameraSource[0]));
        }

        [Test]
        public void PairsFreeRunningCamerasWithinHalfAPeriod()
        {
            // Two 30 fps cameras, B 12 ms behind A: every frame pairs, 12 ms apart.
            var a = new TimedCamera(_buffer);
            var b = new TimedCamera(_buffer);
            for (int i = 0; i < 10; i++)
            {
                a.Add(1000 + i * 33.333);
                b.Add(1012 + i * 33.333);
            }
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, b }, fps: 30))
            {
                var sets = Drain(sync);
                Assert.AreEqual(10, sets.Count);
                foreach (var (ta, tb) in sets) Assert.AreEqual(12.0, tb - ta, 0.01);
                Assert.AreEqual(0.012, sync.LastOffset(1), 1e-4);
                Assert.AreEqual(0.0, sync.LastOffset(0));
                Assert.AreEqual(0.012, sync.LastSpread, 1e-4);
                Assert.AreEqual(0, sync.Unmatched(0) + sync.Unmatched(1));
            }
        }

        [Test]
        public void CameraThatStartsLateDropsTheOthersEarlyFrames()
        {
            var a = new TimedCamera(_buffer);
            var b = new TimedCamera(_buffer);
            a.Add(0, 33.3, 66.7, 100, 133.3);
            b.Add(70, 103.3, 136.7);  // started late
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, b }, fps: 30))
            {
                var sets = Drain(sync);
                Assert.AreEqual(3, sets.Count);
                Assert.AreEqual(66.7, sets[0].a, 0.01);
                Assert.AreEqual(70.0, sets[0].b, 0.01);
                Assert.AreEqual(2, sync.Unmatched(0), "frames at 0 and 33.3 ms had no partner");
                Assert.AreEqual(0, sync.Unmatched(1));
            }
        }

        [Test]
        public void DroppedFrameOnOneCameraSkipsOnlyThatMoment()
        {
            var a = new TimedCamera(_buffer);
            var b = new TimedCamera(_buffer);
            a.Add(0, 33.3, 66.7, 100);
            b.Add(5, 71.7, 105);  // B lost its frame near 38 ms
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, b }, fps: 30))
            {
                var sets = Drain(sync);
                Assert.AreEqual(3, sets.Count);
                Assert.AreEqual(1, sync.Unmatched(0), "A's 33.3 ms frame");
                Assert.AreEqual(66.7, sets[1].a, 0.01);
                Assert.AreEqual(71.7, sets[1].b, 0.01);
            }
        }

        [Test]
        public void WaitsForEveryCameraAndHoldsOneFrameEach()
        {
            var a = new TimedCamera(_buffer);
            var b = new TimedCamera(_buffer);
            a.Add(0, 33.3, 66.7);
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, b }, fps: 30))
            {
                var set = new UvcFrame[2];
                Assert.IsFalse(sync.TryGetSet(set));
                Assert.AreEqual(2, a.Queued, "only one frame of A is taken while B has none");
                b.Add(2);
                Assert.IsTrue(sync.TryGetSet(set));
                Assert.AreEqual(0.0, Ms(set[0]), 0.01);
                foreach (var f in set) f.Dispose();
                Assert.AreEqual(1, sync.SetsMatched);
            }
        }

        [Test]
        public void EveryFrameIsWithinToleranceOfTheReference()
        {
            var rng = new Random(7);
            var a = new TimedCamera(_buffer);
            var b = new TimedCamera(_buffer);
            var c = new TimedCamera(_buffer);
            for (int i = 0; i < 300; i++)
            {
                // 30 fps, phases 0 / 9 / 21 ms (no half-period window holds all three, so
                // matching must be relative to camera 0), +-2 ms jitter, occasional drops.
                if (rng.NextDouble() > 0.05) a.Add(i * 33.333 + rng.NextDouble() * 4 - 2);
                if (rng.NextDouble() > 0.05) b.Add(i * 33.333 + 9 + rng.NextDouble() * 4 - 2);
                if (rng.NextDouble() > 0.05) c.Add(i * 33.333 + 21 + rng.NextDouble() * 4 - 2);
            }
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, b, c }, fps: 30))
            {
                var set = new UvcFrame[3];
                int sets = 0;
                while (sync.TryGetSet(set))
                {
                    sets++;
                    for (int cam = 1; cam < 3; cam++)
                    {
                        Assert.LessOrEqual(Math.Abs(Ms(set[cam]) - Ms(set[0])), sync.Tolerance * 1000 + 1e-6);
                        Assert.AreEqual(Ms(set[cam]) - Ms(set[0]), sync.LastOffset(cam) * 1000, 1e-6);
                    }
                    // Camera 2 (21 ms phase) pairs with the frame before: about -12 ms.
                    Assert.Less(sync.LastOffset(2), 0);
                    Assert.LessOrEqual(sync.LastSpread, 2 * sync.Tolerance + 1e-9);
                    foreach (var f in set) f.Dispose();
                }
                Assert.Greater(sets, 200, "most moments pair");
            }
        }

        [Test]
        public void TooShortSetArrayIsRejected()
        {
            var a = new TimedCamera(_buffer);
            using (var sync = new UvcFrameSync(new ICameraSource[] { a, a }))
                Assert.Throws<ArgumentException>(() => sync.TryGetSet(new UvcFrame[1]));
        }
    }
}
