using System;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Lulu.UvcCamera.Tests.Editor
{
    // UvcClipWriter and UvcClipRecorder through the real DLL with synthetic NV12 frames
    // (no camera needed). Skipped when the machine has no H.264 encoder.
    public unsafe class UvcClipRecorderTests
    {
        private const int W = 64, H = 48, Fps = 30;
        private const int FrameBytes = W * H * 3 / 2;
        private byte* _frame;
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _frame = (byte*)UnsafeUtility.Malloc(FrameBytes, 16, Allocator.Persistent);
            _dir = Path.Combine(Path.GetTempPath(), "uvccam-clip-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            UnsafeUtility.Free(_frame, Allocator.Persistent);
            try { Directory.Delete(_dir, true); } catch (IOException) { }
            Assert.AreEqual(0, UvcDiagnostics.GetResourceCounts().Encoders, "an encoder leaked");
        }

        private static UvcClipWriterSettings Settings => new UvcClipWriterSettings
        {
            Width = W, Height = H, FpsNumerator = Fps, FpsDenominator = 1,
        };

        private static long Ticks(double seconds) => UvcClock.FromSeconds(seconds);

        private void Fill(int id)
        {
            for (int i = 0; i < W * H; i++) _frame[i] = (byte)(i + id * 3);
            UnsafeUtility.MemSet(_frame + W * H, 128, W * H / 2);
        }

        private UvcClipWriter OpenOrIgnore(string path)
        {
            try
            {
                return UvcClipWriter.Open(path, Settings);
            }
            catch (UvcException e) when (e.HResult32 == Native.UvcResult.MF_E_TOPO_CODEC_NOT_FOUND ||
                                         e.HResult32 == Native.UvcResult.E_NO_MEDIA_FOUNDATION)
            {
                Assert.Ignore("no H.264 encoder on this machine: " + e.Message);
                return null;
            }
        }

        // Writes frames at Fps from `startQpc`, ids from `firstId`.
        private void Feed(UvcFrameRing ring, long startQpc, int count, int firstId = 0)
        {
            for (int i = 0; i < count; i++)
            {
                Fill(firstId + i);
                ring.Write((IntPtr)_frame, FrameBytes, startQpc + Ticks((double)i / Fps), firstId + i);
            }
        }

        [Test]
        public void ClockRunsAtItsFrequency()
        {
            // Frame timestamps against UvcClock.Now are checked on a real camera
            // (ClipRecordingHardwareTests); here only the rate.
            long a = UvcClock.Now;
            var sw = Stopwatch.StartNew();
            System.Threading.Thread.Sleep(200);
            long b = UvcClock.Now;
            sw.Stop();
            Assert.That(UvcClock.ToSeconds(b - a), Is.EqualTo(sw.Elapsed.TotalSeconds).Within(0.02));
            Assert.AreEqual(Ticks(1.5), (long)(1.5 * UvcClock.Frequency));
        }

        [Test]
        public void WriterEncodesAFileAndDeletesItWithoutFinish()
        {
            string done = Path.Combine(_dir, "done.mp4");
            using (var w = OpenOrIgnore(done))
            {
                Assert.AreEqual(FrameBytes, w.FrameBytes);
                for (int i = 0; i < 10; i++)
                {
                    Fill(i);
                    w.Write((IntPtr)_frame, FrameBytes, 1000 + Ticks(i / 30.0));
                }
                var e = Assert.Throws<UvcException>(() => w.Write((IntPtr)_frame, FrameBytes, 1000));
                Assert.AreEqual(Native.UvcResult.E_INVALIDARG, e.HResult32);  // not later than the last
                w.Finish();
                Assert.IsTrue(w.Finished);
                Assert.AreEqual(10, w.FramesWritten);
            }
            Assert.IsTrue(File.Exists(done));
            Assert.Greater(new FileInfo(done).Length, 0);

            string aborted = Path.Combine(_dir, "aborted.mp4");
            using (var w = OpenOrIgnore(aborted))
            {
                Fill(0);
                w.Write((IntPtr)_frame, FrameBytes, 1000);
            }
            Assert.IsFalse(File.Exists(aborted));
        }

        [Test]
        public void RecordsTheWindowAroundTheImpact()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }  // skip if no encoder
            using var a = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            using var b = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            Feed(a, t0, 90);                       // 3 s of camera a
            Feed(b, t0 + Ticks(0.010), 90);        // camera b, 10 ms later
            long impact = t0 + Ticks(2.0);
            var sources = new[]
            {
                new UvcClipSource { Ring = a, Path = Path.Combine(_dir, "a.mp4"), Settings = Settings, Name = "a" },
                new UvcClipSource { Ring = b, Path = Path.Combine(_dir, "b.mp4"), Settings = Settings, Name = "b" },
            };
            using var rec = UvcClipRecorder.Start(sources, impact, 1.0, 0.5);
            Assert.IsTrue(rec.Wait(20000), "recorder did not finish");
            var r = rec.Result;
            Assert.IsTrue(r.Succeeded, r.Files[0].Error ?? r.Files[1].Error);
            Assert.AreEqual(impact - Ticks(1.0), r.OriginQpc);
            foreach (var f in r.Files)
            {
                Assert.IsTrue(f.Succeeded, f.Error);
                Assert.IsTrue(File.Exists(f.Path));
                Assert.IsFalse(f.Truncated);
                Assert.AreEqual(0, f.FrameIdGaps);
                Assert.That(f.Frames, Is.InRange(44, 46));  // 1.5 s at 30 fps
            }
            Assert.That(r.Files[0].FirstFrameOffsetSeconds, Is.InRange(0.0, 1.0 / Fps));
            Assert.That(r.Files[1].FirstFrameOffsetSeconds - r.Files[0].FirstFrameOffsetSeconds,
                        Is.EqualTo(0.010).Within(0.002));
            Assert.That(r.Files[0].LastFrameOffsetSeconds, Is.InRange(1.5 - 1.0 / Fps, 1.5));
            Assert.AreEqual(1f, rec.Progress);
            Assert.IsFalse(a.IsPinned);
        }

        [Test]
        public void FollowsTheCameraThroughThePostRoll()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            using var ring = new UvcFrameRing(UvcFrameRing.CapacityFor(3, Fps), FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            Feed(ring, t0, 30);  // 1 s of history; the impact is at its end
            long impact = t0 + Ticks(1.0);
            var src = new UvcClipSource { Ring = ring, Path = Path.Combine(_dir, "post.mp4"), Settings = Settings };
            using var rec = UvcClipRecorder.Start(new[] { src }, impact, 0.5, 0.5);
            System.Threading.Thread.Sleep(50);
            Assert.IsFalse(rec.IsDone, "it must wait for the post-roll");
            Feed(ring, t0 + Ticks(1.0), 20, firstId: 30);  // the post-roll arrives
            Assert.IsTrue(rec.Wait(20000));
            var f = rec.Result.Files[0];
            Assert.IsTrue(f.Succeeded, f.Error);
            Assert.That(f.Frames, Is.InRange(29, 31));
        }

        [Test]
        public void EndsEarlyWhenTheCameraStops()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            using var ring = new UvcFrameRing(UvcFrameRing.CapacityFor(3, Fps), FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            Feed(ring, t0, 30);
            var src = new UvcClipSource { Ring = ring, Path = Path.Combine(_dir, "stop.mp4"), Settings = Settings };
            using var rec = UvcClipRecorder.Start(new[] { src }, t0 + Ticks(0.9), 0.5, 2.0, timeoutSeconds: 0.2);
            Assert.IsTrue(rec.Wait(20000));
            var f = rec.Result.Files[0];
            Assert.IsTrue(f.Succeeded, f.Error);
            Assert.IsTrue(f.Truncated);
            Assert.That(f.Frames, Is.InRange(17, 19));  // 0.4 s .. 0.967 s
        }

        [Test]
        public void NoFramesInTheWindowIsAnError()
        {
            using var ring = new UvcFrameRing(8, FrameBytes);
            var src = new UvcClipSource { Ring = ring, Path = Path.Combine(_dir, "none.mp4"), Settings = Settings };
            using var rec = UvcClipRecorder.Start(new[] { src }, UvcClock.Now, 0.5, 0.1, timeoutSeconds: 0.1);
            Assert.IsTrue(rec.Wait(5000));
            Assert.IsFalse(rec.Result.Succeeded);
            Assert.IsNotNull(rec.Result.Files[0].Error);
            Assert.IsFalse(File.Exists(src.Path));
        }

        [Test]
        public void CancelDeletesTheFiles()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            using var ring = new UvcFrameRing(UvcFrameRing.CapacityFor(3, Fps), FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            Feed(ring, t0, 30);
            var src = new UvcClipSource { Ring = ring, Path = Path.Combine(_dir, "cancel.mp4"), Settings = Settings };
            var rec = UvcClipRecorder.Start(new[] { src }, t0 + Ticks(1.0), 1.0, 5.0, timeoutSeconds: 30);
            System.Threading.Thread.Sleep(100);  // the history is encoded; it waits for the post-roll
            rec.Cancel();
            Assert.IsTrue(rec.Wait(5000));
            Assert.IsTrue(rec.Result.Cancelled);
            Assert.IsFalse(rec.Result.Succeeded);
            Assert.IsFalse(File.Exists(src.Path));
            rec.Dispose();
            Assert.IsFalse(ring.IsPinned);
        }

        [Test]
        public void StartValidatesItsArguments()
        {
            using var ring = new UvcFrameRing(8, FrameBytes);
            var ok = new UvcClipSource { Ring = ring, Path = Path.Combine(_dir, "x.mp4"), Settings = Settings };
            Assert.Throws<ArgumentException>(() => UvcClipRecorder.Start(new UvcClipSource[0], 0, 1, 1));
            Assert.Throws<ArgumentException>(() => UvcClipRecorder.Start(new[] { new UvcClipSource { Path = "x" } }, 0, 1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => UvcClipRecorder.Start(new[] { ok }, 0, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => UvcClipRecorder.Start(new[] { ok }, 0, -1, 1));
        }
    }
}
