using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Lulu.UvcCamera
{
    /// <summary>One frame held by a <see cref="UvcFrameRing"/>, as a reader sees it.</summary>
    public readonly struct UvcRingFrame
    {
        /// <summary>Position in the ring's write order: 0 for the first frame written, +1 per frame.</summary>
        public readonly long Sequence;
        /// <summary>Capture time in <see cref="UvcClock"/> ticks.</summary>
        public readonly long QpcTimestamp;
        /// <summary>The camera's frame id; a gap means the camera or the ring dropped frames.</summary>
        public readonly long FrameId;
        public readonly int ByteCount;
        /// <summary>The frame's bytes inside the ring. Valid until the reader's next
        /// <see cref="UvcFrameRingReader.TryRead"/> or Dispose.</summary>
        public readonly IntPtr Data;

        internal UvcRingFrame(long sequence, long qpc, long frameId, int byteCount, IntPtr data)
        {
            Sequence = sequence;
            QpcTimestamp = qpc;
            FrameId = frameId;
            ByteCount = byteCount;
            Data = data;
        }
    }

    /// <summary>
    /// A rolling history of the last <see cref="Capacity"/> frames of one camera, copied into
    /// memory allocated once up front (no allocation per frame). One thread writes (usually
    /// the main thread, from <see cref="UvcCameraTexture.FrameReceived"/>); one reader at a
    /// time, on any thread, pins the frames from a start time on and reads them in order
    /// (<see cref="Pin"/>), for example to encode a clip.
    /// <para>
    /// The writer never overwrites a pinned frame: when the slot it needs is still pinned, it
    /// drops the new frame instead (<see cref="DroppedWhilePinned"/>). Size the ring so the
    /// reader keeps up (<see cref="CapacityFor"/>). Disposing while a reader is pinned is
    /// safe: the memory is freed when the reader is disposed.
    /// </para>
    /// </summary>
    public sealed unsafe class UvcFrameRing : IDisposable
    {
        private readonly object _lock = new object();
        private byte* _memory;
        private readonly long[] _qpc;
        private readonly long[] _frameId;
        private readonly int[] _bytes;
        private long _written;          // frames published; the next frame gets this sequence
        private long _pinnedFrom = -1;  // the reader holds every sequence >= this; -1 = no reader
        private bool _writing;          // a Write is copying outside the lock
        private int _users;             // readers and writes in progress (memory in use)
        private bool _disposed;

        /// <param name="capacity">Frames kept, at least 2.</param>
        /// <param name="frameBytes">Size of one slot; frames larger than this are dropped.</param>
        public UvcFrameRing(int capacity, int frameBytes)
        {
            if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (frameBytes <= 0) throw new ArgumentOutOfRangeException(nameof(frameBytes));
            Capacity = capacity;
            FrameBytes = frameBytes;
            BytesAllocated = (long)capacity * frameBytes;
            _memory = (byte*)UnsafeUtility.Malloc(BytesAllocated, 16, Allocator.Persistent);
            if (_memory == null) throw new OutOfMemoryException($"UvcFrameRing: {BytesAllocated} bytes");
            _qpc = new long[capacity];
            _frameId = new long[capacity];
            _bytes = new int[capacity];
        }

        /// <summary>
        /// Slots needed to keep <paramref name="seconds"/> of history at <paramref name="fps"/>,
        /// with 10% and 15 frames of slack so a reader that falls a little behind loses nothing.
        /// </summary>
        public static int CapacityFor(double seconds, double fps)
        {
            if (!(seconds > 0) || !(fps > 0)) throw new ArgumentOutOfRangeException(nameof(seconds));
            return (int)Math.Ceiling(seconds * fps * 1.1 - 1e-6) + 15;  // 6 * 30 * 1.1 is 198.00000000000003
        }

        /// <summary>Memory a ring of <see cref="CapacityFor"/> slots of <paramref name="frameBytes"/> takes.</summary>
        public static long EstimateBytes(int frameBytes, double seconds, double fps) =>
            (long)CapacityFor(seconds, fps) * frameBytes;

        public int Capacity { get; }
        public int FrameBytes { get; }
        public long BytesAllocated { get; }

        /// <summary>Frames written so far (the next frame's <see cref="UvcRingFrame.Sequence"/>).</summary>
        public long FramesWritten { get { lock (_lock) return _written; } }

        /// <summary>Frames not written because the slot they needed was pinned by the reader.</summary>
        public long DroppedWhilePinned { get { lock (_lock) return _droppedPinned; } }
        private long _droppedPinned;

        /// <summary>Frames not written because they were larger than <see cref="FrameBytes"/>.</summary>
        public long DroppedTooLarge { get { lock (_lock) return _droppedLarge; } }
        private long _droppedLarge;

        /// <summary>True while a reader is pinned.</summary>
        public bool IsPinned { get { lock (_lock) return _pinnedFrom >= 0; } }

        public bool IsDisposed { get { lock (_lock) return _disposed; } }

        /// <summary>Capture time of the newest frame, or false if none was written.</summary>
        public bool TryGetNewestTimestamp(out long qpcTimestamp)
        {
            lock (_lock)
            {
                if (_written == 0 || _disposed)
                {
                    qpcTimestamp = 0;
                    return false;
                }
                qpcTimestamp = _qpc[(int)((_written - 1) % Capacity)];
                return true;
            }
        }

        /// <summary>Copies one camera frame into the ring. Returns false if it was dropped.</summary>
        public bool Write(in UvcFrame frame) =>
            Write(frame.DataPointer, frame.ByteCount, frame.QpcTimestamp, frame.FrameId);

        /// <summary>
        /// Copies <paramref name="byteCount"/> bytes into the next slot. Returns false (and
        /// counts it) if the frame is too large or its slot is pinned, and false after Dispose.
        /// One writer at a time: a second concurrent writer throws.
        /// </summary>
        public bool Write(IntPtr data, int byteCount, long qpcTimestamp, long frameId)
        {
            if (data == IntPtr.Zero) throw new ArgumentNullException(nameof(data));
            if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
            long seq;
            byte* slot;
            lock (_lock)
            {
                if (_disposed) return false;
                if (_writing) throw new InvalidOperationException("UvcFrameRing has one writer at a time.");
                if (byteCount > FrameBytes)
                {
                    _droppedLarge++;
                    return false;
                }
                seq = _written;
                // The slot for `seq` held sequence seq - Capacity; the reader may still need it.
                if (_pinnedFrom >= 0 && seq - Capacity >= _pinnedFrom)
                {
                    _droppedPinned++;
                    return false;
                }
                _writing = true;
                _users++;
                slot = _memory + (seq % Capacity) * (long)FrameBytes;
            }
            try
            {
                UnsafeUtility.MemCpy(slot, (void*)data, byteCount);
            }
            finally
            {
                lock (_lock)
                {
                    int i = (int)(seq % Capacity);
                    _qpc[i] = qpcTimestamp;
                    _frameId[i] = frameId;
                    _bytes[i] = byteCount;
                    _written = seq + 1;
                    _writing = false;
                    ReleaseUserLocked();
                }
            }
            return true;
        }

        /// <summary>
        /// Pins the frames captured at or after <paramref name="fromQpc"/> (the oldest such
        /// frame still in the ring; if none is there yet, the next one written) and returns a
        /// reader over them. One reader at a time (throws if one is pinned). Dispose the reader
        /// to unpin.
        /// </summary>
        public UvcFrameRingReader Pin(long fromQpc)
        {
            lock (_lock)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(UvcFrameRing));
                if (_pinnedFrom >= 0) throw new InvalidOperationException("UvcFrameRing has one reader at a time.");
                // The oldest slot may be the one a Write is overwriting right now: skip it.
                long oldest = Math.Max(0, _written + 1 - Capacity);
                long start = _written;
                for (long s = oldest; s < _written; s++)
                {
                    if (_qpc[(int)(s % Capacity)] >= fromQpc)
                    {
                        start = s;
                        break;
                    }
                }
                _pinnedFrom = start;
                _users++;
                return new UvcFrameRingReader(this, start);
            }
        }

        // Reader side, called by UvcFrameRingReader.
        internal bool TryRead(ref long next, out UvcRingFrame frame)
        {
            lock (_lock)
            {
                _pinnedFrom = next;  // frames before `next` were used: release them
                if (next >= _written)
                {
                    frame = default;
                    return false;
                }
                int i = (int)(next % Capacity);
                frame = new UvcRingFrame(next, _qpc[i], _frameId[i], _bytes[i],
                                         (IntPtr)(_memory + (long)i * FrameBytes));
                next++;
                return true;
            }
        }

        // The capture time of sequence `next` if it was written; changes nothing.
        internal bool TryPeek(long next, out long qpcTimestamp)
        {
            lock (_lock)
            {
                if (next >= _written)
                {
                    qpcTimestamp = 0;
                    return false;
                }
                qpcTimestamp = _qpc[(int)(next % Capacity)];
                return true;
            }
        }

        internal void Unpin()
        {
            lock (_lock)
            {
                _pinnedFrom = -1;
                ReleaseUserLocked();
            }
        }

        private void ReleaseUserLocked()
        {
            _users--;
            if (_disposed && _users == 0) FreeLocked();
        }

        private void FreeLocked()
        {
            if (_memory == null) return;
            UnsafeUtility.Free(_memory, Allocator.Persistent);
            _memory = null;
        }

        /// <summary>Frees the memory now, or when the pinned reader and a write in progress finish.</summary>
        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_users == 0) FreeLocked();
            }
        }
    }

    /// <summary>
    /// Reads the frames a <see cref="UvcFrameRing"/> pinned, in order, on any one thread. A
    /// frame returned by <see cref="TryRead"/> stays valid (the writer cannot overwrite it)
    /// until the next TryRead or Dispose. Dispose unpins.
    /// </summary>
    public sealed class UvcFrameRingReader : IDisposable
    {
        private UvcFrameRing _ring;
        private long _next;

        internal UvcFrameRingReader(UvcFrameRing ring, long start)
        {
            _ring = ring;
            _next = start;
        }

        /// <summary>Sequence of the next frame <see cref="TryRead"/> returns.</summary>
        public long NextSequence => _next;

        /// <summary>
        /// The next frame, or false if the writer has not written it yet (call again later).
        /// Releases the frame returned by the previous call.
        /// </summary>
        public bool TryRead(out UvcRingFrame frame)
        {
            if (_ring == null) throw new ObjectDisposedException(nameof(UvcFrameRingReader));
            return _ring.TryRead(ref _next, out frame);
        }

        /// <summary>
        /// Capture time of the frame the next <see cref="TryRead"/> would return, or false if
        /// it is not written yet. Releases nothing: the frame from the last TryRead stays valid.
        /// </summary>
        public bool TryPeekTimestamp(out long qpcTimestamp)
        {
            if (_ring == null) throw new ObjectDisposedException(nameof(UvcFrameRingReader));
            return _ring.TryPeek(_next, out qpcTimestamp);
        }

        public void Dispose()
        {
            var ring = _ring;
            _ring = null;
            ring?.Unpin();
        }
    }
}
