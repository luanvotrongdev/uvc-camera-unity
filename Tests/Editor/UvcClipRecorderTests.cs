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
        public void WriterReportsItsEncoderAndTakesTheOptions()
        {
            string hw = Path.Combine(_dir, "default.mp4");
            using (var w = OpenOrIgnore(hw))
            {
                Assert.IsFalse(string.IsNullOrEmpty(w.Encoder.Name));
                if (!w.Encoder.IsHardware) Assert.AreEqual(0, w.Encoder.VendorId);
            }

            var settings = Settings;
            settings.Flags = UvcEncoderFlags.SoftwareOnly | UvcEncoderFlags.SerialOpen;
            settings.MaxSpeedPercent = 400;
            string sw = Path.Combine(_dir, "software.mp4");
            var clock = Stopwatch.StartNew();
            using (var w = UvcClipWriter.Open(sw, settings))
            {
                Assert.IsFalse(w.Encoder.IsHardware, w.Encoder.ToString());
                Assert.AreEqual(0, w.Encoder.AdapterLuid);
                Assert.AreEqual(settings.MaxSpeedPercent, w.Settings.MaxSpeedPercent);
                for (int i = 0; i < 31; i++)  // 1 s of video
                {
                    Fill(i);
                    w.Write((IntPtr)_frame, FrameBytes, 1000 + Ticks(i / 30.0));
                }
                w.Finish();
            }
            Assert.GreaterOrEqual(clock.Elapsed.TotalSeconds, 0.24, "400% of 1 s takes at least 0.25 s");
            Assert.IsTrue(File.Exists(sw));
        }

        [Test]
        public void WriterRejectsAMaxSpeedSlowerThanRealTime()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            var settings = Settings;
            settings.MaxSpeedPercent = 50;
            var e = Assert.Throws<UvcException>(() => UvcClipWriter.Open(Path.Combine(_dir, "slow.mp4"), settings));
            Assert.AreEqual(Native.UvcResult.E_INVALIDARG, e.HResult32);
            settings.MaxSpeedPercent = 0;
            settings.Flags = (UvcEncoderFlags)0x40;  // unknown flag
            e = Assert.Throws<UvcException>(() => UvcClipWriter.Open(Path.Combine(_dir, "flag.mp4"), settings));
            Assert.AreEqual(Native.UvcResult.E_INVALIDARG, e.HResult32);
        }

        [Test]
        public void RecorderPassesTheEncoderOptionsThrough()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            using var ring = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            Feed(ring, t0, 60);  // 2 s of history
            var settings = Settings;
            settings.Flags = UvcEncoderFlags.SoftwareOnly;
            settings.MaxSpeedPercent = 300;
            var src = new UvcClipSource { Ring = ring, Path = Path.Combine(_dir, "paced.mp4"), Settings = settings, Name = "paced" };
            var clock = Stopwatch.StartNew();
            using var rec = UvcClipRecorder.Start(new[] { src }, t0 + Ticks(1.5), 1.5, 0.4);
            Assert.IsTrue(rec.Wait(20000));
            var f = rec.Result.Files[0];
            Assert.IsTrue(f.Succeeded, f.Error);
            Assert.IsFalse(f.Encoder.IsHardware, f.Encoder.ToString());
            Assert.IsFalse(string.IsNullOrEmpty(f.Encoder.Name));
            Assert.That(f.Frames, Is.InRange(56, 58));       // 1.9 s at 30 fps
            Assert.GreaterOrEqual(clock.Elapsed.TotalSeconds, 0.55, "300% of 1.9 s takes at least 0.63 s");
            Assert.IsFalse(ring.IsPinned);
        }

        // Writes `count` frames at `fps` from `startQpc`.
        private void FeedAt(UvcFrameRing ring, long startQpc, int count, double fps)
        {
            for (int i = 0; i < count; i++)
            {
                Fill(i);
                ring.Write((IntPtr)_frame, FrameBytes, startQpc + Ticks(i / fps), i);
            }
        }

        private UvcClipSource Camera(UvcFrameRing ring, string name) =>
            new UvcClipSource { Ring = ring, Name = name };

        [Test]
        public void WriterStitchesTilesIntoOneFrame()
        {
            string path = Path.Combine(_dir, "grid-writer.mp4");
            using (var w = OpenOrIgnore(path))
            {
                for (int i = 0; i < 10; i++)
                {
                    Fill(i);
                    var tiles = new[]
                    {
                        new UvcGridTile((IntPtr)_frame, FrameBytes), default,  // cell 1 black
                        new UvcGridTile((IntPtr)_frame, FrameBytes),
                    };
                    w.WriteGrid(tiles, 1000 + Ticks(i / 30.0));
                }
                Assert.Throws<ArgumentOutOfRangeException>(() => w.WriteGrid(new UvcGridTile[0], 1_000_000_000));
                Assert.Throws<ArgumentOutOfRangeException>(() => w.WriteGrid(new UvcGridTile[5], 1_000_000_000));
                var e = Assert.Throws<UvcException>(() =>
                    w.WriteGrid(new[] { new UvcGridTile((IntPtr)_frame, FrameBytes - 1) }, 1_000_000_000));
                Assert.AreEqual(Native.UvcResult.E_INVALIDARG, e.HResult32);
                w.Finish();
                Assert.AreEqual(10, w.FramesWritten);
            }
            Assert.IsTrue(File.Exists(path));
        }

        [Test]
        public void GridCellsAreRowMajorWithVUp()
        {
            Assert.AreEqual(new UnityEngine.Rect(0, 0.5f, 0.5f, 0.5f), UvcGrid.CellUvRect(0));
            Assert.AreEqual(new UnityEngine.Rect(0.5f, 0.5f, 0.5f, 0.5f), UvcGrid.CellUvRect(1));
            Assert.AreEqual(new UnityEngine.Rect(0, 0, 0.5f, 0.5f), UvcGrid.CellUvRect(2));
            Assert.AreEqual(new UnityEngine.Rect(0.5f, 0, 0.5f, 0.5f), UvcGrid.CellUvRect(3));
            Assert.Throws<ArgumentOutOfRangeException>(() => UvcGrid.CellUvRect(4));
            Assert.IsTrue(UvcGrid.SizeOk(1920, 1080));
            Assert.IsFalse(UvcGrid.SizeOk(1922, 1080));
        }

        [Test]
        public void RecordsSeveralCamerasIntoOneStitchedFile()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            using var a = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            using var b = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            using var c = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            FeedAt(a, t0, 90, Fps);
            FeedAt(b, t0 + Ticks(0.010), 90, Fps);  // 10 ms after a
            FeedAt(c, t0 + Ticks(0.005), 45, 15);   // half the rate
            long impact = t0 + Ticks(2.0);
            string path = Path.Combine(_dir, "grid.mp4");
            using var rec = UvcClipRecorder.StartGrid(new[] { Camera(a, "a"), Camera(b, "b"), Camera(c, "c") },
                                                      path, Settings, impact, 1.0, 0.5);
            Assert.IsTrue(rec.Wait(20000), "recorder did not finish");
            var r = rec.Result;
            Assert.AreEqual(1, r.Files.Count);
            var f = r.Files[0];
            Assert.IsTrue(f.Succeeded, f.Error);
            Assert.AreEqual(path, f.Path);
            Assert.IsTrue(File.Exists(path));
            Assert.That(f.Frames, Is.InRange(44, 46));  // camera a's 1.5 s at 30 fps
            Assert.AreEqual(3, f.GridCameras.Count);
            var ca = f.GridCameras[0];
            var cb = f.GridCameras[1];
            var cc = f.GridCameras[2];
            Assert.AreEqual(("a", 0, f.Frames, 0, 0), (ca.Name, ca.Cell, ca.Frames, ca.Repeated, ca.Black));
            Assert.AreEqual(0, ca.MaxOffsetSeconds);
            Assert.AreEqual((1, f.Frames, 0, 0), (cb.Cell, cb.Frames, cb.Repeated, cb.Black));
            Assert.That(cb.MaxOffsetSeconds, Is.EqualTo(0.010).Within(0.002));
            Assert.AreEqual(f.Frames, cc.Frames + cc.Repeated);  // each frame shown about twice
            Assert.That(cc.Repeated, Is.InRange(f.Frames / 2 - 2, f.Frames / 2 + 2));
            Assert.AreEqual(0, cc.Black);
            Assert.AreEqual(0, cc.FrameIdGaps);
            Assert.That(cc.MaxOffsetSeconds, Is.LessThanOrEqualTo(1.0 / 30 + 0.002));
            Assert.IsFalse(a.IsPinned || b.IsPinned || c.IsPinned);
        }

        [Test]
        public void ACameraWithoutFramesIsBlack()
        {
            using (OpenOrIgnore(Path.Combine(_dir, "probe.mp4"))) { }
            using var a = new UvcFrameRing(UvcFrameRing.CapacityFor(4, Fps), FrameBytes);
            using var silent = new UvcFrameRing(8, FrameBytes);
            long t0 = UvcClock.Now - Ticks(10);
            FeedAt(a, t0, 60, Fps);
            var clock = Stopwatch.StartNew();
            using var rec = UvcClipRecorder.StartGrid(new[] { Camera(a, "a"), Camera(silent, "silent") },
                                                      Path.Combine(_dir, "black.mp4"), Settings, t0 + Ticks(1.0),
                                                      0.5, 0.5);
            Assert.IsTrue(rec.Wait(20000));
            var f = rec.Result.Files[0];
            Assert.IsTrue(f.Succeeded, f.Error);
            Assert.AreEqual(f.Frames, f.GridCameras[1].Black);
            Assert.AreEqual(0, f.GridCameras[1].Frames);
            Assert.Less(clock.Elapsed.TotalSeconds, 5, "it waits for a silent camera once, not per frame");
        }

        [Test]
        public void StartGridValidatesItsArguments()
        {
            using var ring = new UvcFrameRing(8, FrameBytes);
            using var small = new UvcFrameRing(8, FrameBytes - 1);
            var cam = Camera(ring, "a");
            string path = Path.Combine(_dir, "g.mp4");
            Assert.Throws<ArgumentException>(() => UvcClipRecorder.StartGrid(new[] { cam }, "", Settings, 0, 1, 1));
            Assert.Throws<ArgumentException>(() =>
                UvcClipRecorder.StartGrid(new[] { cam, cam, cam, cam, cam }, path, Settings, 0, 1, 1));
            Assert.Throws<ArgumentException>(() =>
                UvcClipRecorder.StartGrid(new[] { Camera(small, "small") }, path, Settings, 0, 1, 1));
            var odd = Settings;
            odd.Width = 66;  // even, not a multiple of 4
            Assert.Throws<ArgumentException>(() => UvcClipRecorder.StartGrid(new[] { cam }, path, odd, 0, 1, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => UvcClipRecorder.StartGrid(new[] { cam }, path, Settings, 0, 0, 0));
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
