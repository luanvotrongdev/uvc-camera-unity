using System;

namespace Lulu.UvcCamera
{
    /// <summary>
    /// Pairs frames from several cameras by capture time (<see cref="UvcFrame.QpcTimestamp"/>,
    /// a clock shared by all cameras). Each call to <see cref="TryGetSet"/> returns at most one
    /// set: a frame of camera 0 (the reference) and, for every other camera, its frame within
    /// <see cref="Tolerance"/> of it.
    /// <para>
    /// The cameras free-run, so the frame of another camera nearest to a reference frame can be
    /// up to half a frame period away; the default tolerance is half the period at the given rate
    /// (about ±17 ms at 30 fps, accepted in docs/PLAN.md). With that tolerance the frame within
    /// it is the nearest one. Two non-reference cameras of one set can be up to two tolerances
    /// apart (one period). A frame that can no longer be in any set is released and counted in
    /// <see cref="Unmatched"/>: another camera's frame older than the reference by more than the
    /// tolerance, or a reference frame some camera has already passed by more than the tolerance.
    /// </para>
    /// <para>
    /// It holds at most one borrowed frame per camera between calls, so it never starves a
    /// camera's pool. Not thread-safe: use it from one thread (any thread). It takes frames
    /// with <c>TryAcquireNext</c>, so it must be the only consumer of these cameras. If one
    /// camera stops delivering (Lost), no more sets are produced and the others' queues fill
    /// up; dispose it and build a new one with the cameras that are still running.
    /// </para>
    /// No managed memory is allocated per call.
    /// </summary>
    public sealed class UvcFrameSync : IDisposable
    {
        private readonly ICameraSource[] _cameras;
        private readonly UvcFrame[] _heads;
        private readonly long[] _unmatched;
        private readonly double[] _lastOffset;
        private readonly long _toleranceTicks;
        private bool _disposed;

        /// <param name="cameras">Cameras to pair, in the order sets are returned. At least one.</param>
        /// <param name="fps">Frame rate of the cameras; sets the default tolerance (half a period).</param>
        /// <param name="toleranceSeconds">Overrides the tolerance; 0 = half a period at <paramref name="fps"/>.</param>
        public UvcFrameSync(ICameraSource[] cameras, double fps = 30, double toleranceSeconds = 0)
        {
            if (cameras == null || cameras.Length == 0) throw new ArgumentException("no cameras", nameof(cameras));
            foreach (var c in cameras)
            {
                if (c == null) throw new ArgumentException("null camera", nameof(cameras));
            }
            if (toleranceSeconds <= 0)
            {
                if (!(fps > 0)) throw new ArgumentOutOfRangeException(nameof(fps));
                toleranceSeconds = 0.5 / fps;
            }
            _cameras = (ICameraSource[])cameras.Clone();
            _heads = new UvcFrame[cameras.Length];
            _unmatched = new long[cameras.Length];
            _lastOffset = new double[cameras.Length];
            _toleranceTicks = Math.Max(1, (long)(toleranceSeconds * UvcClock.Frequency));
            Tolerance = toleranceSeconds;
        }

        public int CameraCount => _cameras.Length;

        /// <summary>Largest allowed distance, in seconds, between a frame and camera 0's frame of its set.</summary>
        public double Tolerance { get; }

        /// <summary>Sets returned so far.</summary>
        public long SetsMatched { get; private set; }

        /// <summary>Frames of camera <paramref name="camera"/> released without a set.</summary>
        public long Unmatched(int camera) => _unmatched[camera];

        /// <summary>Capture-time distance, in seconds, between the earliest and latest frame of the last set.</summary>
        public double LastSpread { get; private set; }

        /// <summary>For the last set: frame time of <paramref name="camera"/> minus that of camera 0, in seconds.</summary>
        public double LastOffset(int camera) => _lastOffset[camera];

        /// <summary>
        /// Fills <paramref name="set"/> (length <see cref="CameraCount"/>, in camera order) with one
        /// matching frame per camera and returns true; the caller now owns them and must dispose
        /// each one. Returns false (and leaves <paramref name="set"/> alone) when a camera has no
        /// frame yet; call again later.
        /// </summary>
        public bool TryGetSet(UvcFrame[] set)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UvcFrameSync));
            if (set == null || set.Length < _cameras.Length) throw new ArgumentException("set is too short", nameof(set));
            int n = _cameras.Length;
            for (;;)
            {
                for (int i = 0; i < n; i++)
                {
                    if (!_heads[i].IsValid && !_cameras[i].TryAcquireNext(out _heads[i])) return false;
                }
                long reference = _heads[0].QpcTimestamp;
                // Another camera's frame too old for this reference is too old for every later
                // one too: release it.
                bool released = false;
                for (int i = 1; i < n; i++)
                {
                    if (_heads[i].QpcTimestamp < reference - _toleranceTicks)
                    {
                        Release(i);
                        released = true;
                    }
                }
                if (released) continue;
                // A camera already past this reference frame: it has no partner there.
                for (int i = 1; i < n; i++)
                {
                    if (_heads[i].QpcTimestamp > reference + _toleranceTicks)
                    {
                        Release(0);
                        released = true;
                        break;
                    }
                }
                if (released) continue;

                long earliest = long.MaxValue, latest = long.MinValue;
                for (int i = 0; i < n; i++)
                {
                    earliest = Math.Min(earliest, _heads[i].QpcTimestamp);
                    latest = Math.Max(latest, _heads[i].QpcTimestamp);
                }
                for (int i = 0; i < n; i++)
                {
                    _lastOffset[i] = UvcClock.ToSeconds(_heads[i].QpcTimestamp - reference);
                    set[i] = _heads[i];
                    _heads[i] = default;
                }
                LastSpread = UvcClock.ToSeconds(latest - earliest);
                SetsMatched++;
                return true;
            }
        }

        private void Release(int camera)
        {
            _heads[camera].Dispose();
            _heads[camera] = default;
            _unmatched[camera]++;
        }

        /// <summary>Releases the frames it still holds. Does not close the cameras.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = 0; i < _heads.Length; i++)
            {
                _heads[i].Dispose();
                _heads[i] = default;
            }
        }
    }
}
