using System;
using System.Threading;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Lulu.UvcCamera.Tests.Editor
{
    // UvcFrameRing with synthetic frames: each frame's bytes are its frame id, so a read
    // shows which frame a slot really holds.
    public unsafe class UvcFrameRingTests
    {
        private const int FrameBytes = 64;
        private byte* _src;

        [SetUp]
        public void Alloc() => _src = (byte*)UnsafeUtility.Malloc(FrameBytes * 2, 16, Allocator.Persistent);

        [TearDown]
        public void Free() => UnsafeUtility.Free(_src, Allocator.Persistent);

        private bool Write(UvcFrameRing ring, long id, long qpc = -1, int bytes = FrameBytes)
        {
            UnsafeUtility.MemSet(_src, (byte)id, bytes);
            return ring.Write((IntPtr)_src, bytes, qpc < 0 ? id * 100 : qpc, id);
        }

        private static byte FirstByte(in UvcRingFrame f) => *(byte*)f.Data;

        [Test]
        public void CapacityAndEstimate()
        {
            Assert.AreEqual(213, UvcFrameRing.CapacityFor(6, 30));  // 6 s at 30 fps: 198 + 15
            Assert.AreEqual(213L * 1000, UvcFrameRing.EstimateBytes(1000, 6, 30));
            Assert.Throws<ArgumentOutOfRangeException>(() => UvcFrameRing.CapacityFor(0, 30));
            Assert.Throws<ArgumentOutOfRangeException>(() => new UvcFrameRing(1, 10));
        }

        [Test]
        public void PinReadsFramesFromTheStartTimeInOrder()
        {
            using var ring = new UvcFrameRing(8, FrameBytes);
            for (int id = 0; id < 5; id++) Assert.IsTrue(Write(ring, id));
            using (var reader = ring.Pin(200))  // frames 2, 3, 4
            {
                for (int id = 2; id < 5; id++)
                {
                    Assert.IsTrue(reader.TryRead(out var f));
                    Assert.AreEqual(id, f.FrameId);
                    Assert.AreEqual(id * 100, f.QpcTimestamp);
                    Assert.AreEqual(FrameBytes, f.ByteCount);
                    Assert.AreEqual(id, FirstByte(f));
                }
                Assert.IsFalse(reader.TryRead(out _));
                Assert.IsTrue(Write(ring, 5));  // written after the pin: read next
                Assert.IsTrue(reader.TryRead(out var later));
                Assert.AreEqual(5, later.FrameId);
            }
            Assert.IsFalse(ring.IsPinned);
        }

        [Test]
        public void PinAfterTheNewestFrameWaitsForTheNextOne()
        {
            using var ring = new UvcFrameRing(4, FrameBytes);
            Write(ring, 0);
            using var reader = ring.Pin(10_000);
            Assert.IsFalse(reader.TryRead(out _));
            Write(ring, 1, qpc: 20_000);
            Assert.IsTrue(reader.TryRead(out var f));
            Assert.AreEqual(1, f.FrameId);
        }

        [Test]
        public void WrapsAroundKeepingTheNewestFrames()
        {
            using var ring = new UvcFrameRing(4, FrameBytes);
            for (int id = 0; id < 10; id++) Assert.IsTrue(Write(ring, id));
            Assert.AreEqual(10, ring.FramesWritten);
            Assert.IsTrue(ring.TryGetNewestTimestamp(out long newest));
            Assert.AreEqual(900, newest);
            using var reader = ring.Pin(0);  // the oldest readable frame: 7 (6 may be mid-write)
            Assert.IsTrue(reader.TryRead(out var f));
            Assert.AreEqual(7, f.FrameId);
            Assert.AreEqual(7, FirstByte(f));
        }

        [Test]
        public void WriterDropsRatherThanOverwritePinnedFrames()
        {
            using var ring = new UvcFrameRing(4, FrameBytes);
            for (int id = 0; id < 3; id++) Write(ring, id);
            using var reader = ring.Pin(0);  // pins frame 0 on
            Assert.IsTrue(Write(ring, 3));   // slot 3 was empty
            Assert.IsFalse(Write(ring, 4));  // would overwrite frame 0
            Assert.AreEqual(1, ring.DroppedWhilePinned);

            Assert.IsTrue(reader.TryRead(out var f0));
            Assert.AreEqual(0, FirstByte(f0));
            Assert.IsFalse(Write(ring, 4));  // frame 0 is still being read
            Assert.IsTrue(reader.TryRead(out var f1));  // releases frame 0
            Assert.AreEqual(1, f1.FrameId);
            Assert.IsTrue(Write(ring, 5));   // now it may go
            Assert.AreEqual(1, FirstByte(f1));  // frame 1 untouched
            Assert.AreEqual(2, ring.DroppedWhilePinned);
        }

        [Test]
        public void DropsFramesLargerThanASlot()
        {
            using var ring = new UvcFrameRing(4, FrameBytes);
            Assert.IsFalse(Write(ring, 0, bytes: FrameBytes + 1));
            Assert.AreEqual(1, ring.DroppedTooLarge);
            Assert.AreEqual(0, ring.FramesWritten);
        }

        [Test]
        public void OneReaderAtATime()
        {
            using var ring = new UvcFrameRing(4, FrameBytes);
            var reader = ring.Pin(0);
            Assert.Throws<InvalidOperationException>(() => ring.Pin(0));
            reader.Dispose();
            reader.Dispose();  // idempotent
            Assert.Throws<ObjectDisposedException>(() => reader.TryRead(out _));
            using var again = ring.Pin(0);
        }

        [Test]
        public void DisposeWhilePinnedFreesWhenTheReaderIsDone()
        {
            var ring = new UvcFrameRing(4, FrameBytes);
            Write(ring, 0);
            var reader = ring.Pin(0);
            ring.Dispose();
            Assert.IsTrue(ring.IsDisposed);
            Assert.IsFalse(Write(ring, 1));       // no more writes
            Assert.IsTrue(reader.TryRead(out var f));  // the pinned memory is still valid
            Assert.AreEqual(0, FirstByte(f));
            reader.Dispose();                     // frees it
            Assert.Throws<ObjectDisposedException>(() => ring.Pin(0));
        }

        [Test]
        public void ConcurrentWriterAndReaderSeeEveryFrameIntactOrCountedDropped()
        {
            using var ring = new UvcFrameRing(16, FrameBytes);
            const int total = 20000;
            long read = 0, corrupt = 0, lastId = -1, outOfOrder = 0;
            var reader = ring.Pin(0);
            var done = false;
            var thread = new Thread(() =>
            {
                while (!Volatile.Read(ref done) || reader.NextSequence < ring.FramesWritten)
                {
                    if (!reader.TryRead(out var f)) continue;
                    byte* p = (byte*)f.Data;
                    for (int i = 0; i < f.ByteCount; i++)
                    {
                        if (p[i] != (byte)f.FrameId) { corrupt++; break; }
                    }
                    if (f.FrameId <= lastId) outOfOrder++;
                    lastId = f.FrameId;
                    read++;
                }
            });
            thread.Start();
            byte* src = (byte*)UnsafeUtility.Malloc(FrameBytes, 16, Allocator.Persistent);
            try
            {
                for (int id = 0; id < total; id++)
                {
                    UnsafeUtility.MemSet(src, (byte)id, FrameBytes);
                    ring.Write((IntPtr)src, FrameBytes, id, id);
                }
            }
            finally
            {
                UnsafeUtility.Free(src, Allocator.Persistent);
            }
            Volatile.Write(ref done, true);
            Assert.IsTrue(thread.Join(10000));
            reader.Dispose();
            Assert.AreEqual(0, corrupt, "a slot was overwritten while the reader held it");
            Assert.AreEqual(0, outOfOrder);
            Assert.AreEqual(total, read + ring.DroppedWhilePinned);
        }
    }
}
