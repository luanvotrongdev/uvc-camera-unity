using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Lulu.UvcCamera
{
    /// <summary>One camera of a clip: where its frames are and where its MP4 goes.</summary>
    public sealed class UvcClipSource
    {
        /// <summary>The camera's frame history (NV12 frames of <see cref="Settings"/>' size).</summary>
        public UvcFrameRing Ring;
        /// <summary>Output file; overwritten if it exists.</summary>
        public string Path;
        public UvcClipWriterSettings Settings;
        /// <summary>A label for results and errors, e.g. the camera's role.</summary>
        public string Name;
    }

    /// <summary>The result for one camera of a clip.</summary>
    public sealed class UvcClipFile
    {
        public string Name { get; internal set; }
        /// <summary>The MP4; null if none was written.</summary>
        public string Path { get; internal set; }
        public int Frames { get; internal set; }
        /// <summary>Frames missing inside the clip (frame-id gaps): dropped by the camera or the ring.</summary>
        public long FrameIdGaps { get; internal set; }
        /// <summary>Capture time of the file's first frame (its time 0 in the MP4) minus the
        /// clip origin (impact − pre), in seconds. Use it to line cameras up on one timeline.</summary>
        public double FirstFrameOffsetSeconds { get; internal set; }
        /// <summary>The same for the last frame.</summary>
        public double LastFrameOffsetSeconds { get; internal set; }
        /// <summary>True if the post-roll ended early because no new frame came in time (the
        /// camera stopped or fell behind).</summary>
        public bool Truncated { get; internal set; }
        /// <summary>Why no file was written, or null.</summary>
        public string Error { get; internal set; }
        /// <summary>The encoder that wrote the file (or tried to); default if none was opened.</summary>
        public UvcEncoderInfo Encoder { get; internal set; }
        /// <summary>For a stitched clip (<see cref="UvcClipRecorder.StartGrid"/>): one entry
        /// per camera, in cell order; null for a one-camera file.</summary>
        public IReadOnlyList<UvcGridCamera> GridCameras { get; internal set; }
        public bool Succeeded => Path != null && Error == null;
    }

    /// <summary>How one camera fared in a stitched clip (<see cref="UvcClipRecorder.StartGrid"/>).</summary>
    public sealed class UvcGridCamera
    {
        public string Name { get; internal set; }
        /// <summary>Its cell in the grid (<see cref="UvcGrid.CellUvRect"/>).</summary>
        public int Cell { get; internal set; }
        /// <summary>Distinct camera frames used.</summary>
        public int Frames { get; internal set; }
        /// <summary>Clip frames that showed the same camera frame as the clip frame before
        /// (this camera ran slower than camera 0, or dropped frames).</summary>
        public int Repeated { get; internal set; }
        /// <summary>Clip frames where the cell was black: no frame of this camera within
        /// <see cref="UvcClipRecorder.GridMaxOffsetSeconds"/> of camera 0's.</summary>
        public int Black { get; internal set; }
        /// <summary>Frame-id gaps between the frames used (camera 0: dropped frames).</summary>
        public long FrameIdGaps { get; internal set; }
        /// <summary>Largest |capture time − camera 0's capture time| of a frame used, in seconds.</summary>
        public double MaxOffsetSeconds { get; internal set; }
    }

    /// <summary>What <see cref="UvcClipRecorder"/> produced.</summary>
    public sealed class UvcClipResult
    {
        public long ImpactQpc { get; internal set; }
        /// <summary>impact − pre: time 0 of the clip's timeline.</summary>
        public long OriginQpc { get; internal set; }
        public double PreSeconds { get; internal set; }
        public double PostSeconds { get; internal set; }
        public bool Cancelled { get; internal set; }
        /// <summary>One entry per source, in order; one entry for a stitched clip.</summary>
        public IReadOnlyList<UvcClipFile> Files { get; internal set; }

        /// <summary>True if at least one file was written and the clip was not cancelled.</summary>
        public bool Succeeded
        {
            get
            {
                if (Cancelled || Files == null) return false;
                foreach (var f in Files)
                {
                    if (f.Succeeded) return true;
                }
                return false;
            }
        }
    }

    /// <summary>
    /// Encodes the frames from <c>impact − pre</c> to <c>impact + post</c> of every source
    /// into one MP4 per camera. Start it as soon as the impact is known: each camera gets its
    /// own worker thread, which pins the ring at <c>impact − pre</c>, encodes the history at
    /// once and then follows the camera through the post-roll, stopping at the first frame
    /// later than <c>impact + post</c>. If no new frame arrives for
    /// <c>timeoutSeconds</c>, that camera's file ends early (<see cref="UvcClipFile.Truncated"/>).
    /// <para>
    /// Poll <see cref="Progress"/> and <see cref="IsDone"/> from any thread; <see cref="Result"/>
    /// is set once done. <see cref="Cancel"/> (or Dispose) stops the workers and deletes the
    /// files. Keep the rings alive until it is done: they are pinned while it reads them, so
    /// their writer drops new frames rather than overwrite unread ones.
    /// </para>
    /// <para>
    /// <see cref="StartGrid"/> instead stitches up to four cameras into one MP4 (a 2x2 grid of
    /// half-size frames) with one encoder and one worker thread.
    /// </para>
    /// </summary>
    public sealed class UvcClipRecorder : IDisposable
    {
        private readonly UvcClipSource[] _sources;
        private readonly UvcClipFile[] _files;
        private readonly double[] _progress;
        private readonly Thread[] _threads;
        private readonly long _originQpc;
        private readonly long _endQpc;
        private readonly long _timeoutTicks;
        private int _running;
        private volatile bool _cancel;
        private UvcClipResult _result;
        private readonly string _gridPath;  // StartGrid only
        private readonly UvcClipWriterSettings _gridSettings;

        private UvcClipRecorder(IReadOnlyList<UvcClipSource> sources, int workers, long impactQpc, double pre,
                                double post, double timeoutSeconds)
        {
            _sources = new UvcClipSource[sources.Count];
            for (int i = 0; i < sources.Count; i++) _sources[i] = sources[i];
            _files = new UvcClipFile[workers];
            _progress = new double[workers];
            _threads = new Thread[workers];
            ImpactQpc = impactQpc;
            PreSeconds = pre;
            PostSeconds = post;
            _originQpc = impactQpc - SecondsToTicks(pre);
            _endQpc = impactQpc + SecondsToTicks(post);
            _timeoutTicks = SecondsToTicks(timeoutSeconds);
        }

        /// <summary>
        /// Starts recording. <paramref name="impactQpc"/> is on the <see cref="UvcClock"/> (for
        /// "now", <see cref="UvcClock.Now"/>). <paramref name="timeoutSeconds"/>: how long to
        /// wait for a camera's next frame before ending its file early (0 = 2 s).
        /// </summary>
        public static UvcClipRecorder Start(IReadOnlyList<UvcClipSource> sources, long impactQpc,
                                            double preSeconds, double postSeconds, double timeoutSeconds = 0)
        {
            CheckWindow(sources, preSeconds, postSeconds);
            foreach (var s in sources)
            {
                if (string.IsNullOrEmpty(s.Path)) throw new ArgumentException("source without a path", nameof(sources));
            }
            var r = new UvcClipRecorder(sources, sources.Count, impactQpc, preSeconds, postSeconds,
                                        timeoutSeconds > 0 ? timeoutSeconds : 2);
            r._running = r._sources.Length;
            for (int i = 0; i < r._sources.Length; i++)
            {
                int index = i;
                r._threads[i] = new Thread(() => r.Run(index))
                {
                    IsBackground = true,
                    Name = $"UvcClipRecorder {r._sources[i].Name ?? i.ToString()}",
                };
            }
            foreach (var t in r._threads) t.Start();
            return r;
        }

        /// <summary>
        /// A camera frame further than this from camera 0's frame is not used in a stitched
        /// clip: its cell is black (<see cref="UvcGridCamera.Black"/>). Also the longest a
        /// stitched clip waits in the post-roll for another camera's next frame.
        /// </summary>
        public const double GridMaxOffsetSeconds = 0.25;

        /// <summary>
        /// Starts recording one stitched MP4 of up to four cameras: camera i is scaled to half
        /// size into cell i of a 2x2 grid (<see cref="UvcGrid"/>), so a single encoder writes
        /// every camera. <paramref name="settings"/> is the grid's (and each camera's) size and
        /// rate; both sizes must be multiples of 4, and every ring must hold NV12 frames of that
        /// size. Each source's Path and Settings are ignored.
        /// <para>
        /// Camera 0 sets the clip's frames and their times: for each of its frames in the
        /// window, every other cell shows that camera's frame captured nearest in time (black if
        /// none is within <see cref="GridMaxOffsetSeconds"/>). The result has one
        /// <see cref="UvcClipFile"/> whose <see cref="UvcClipFile.GridCameras"/> reports each
        /// camera. The other arguments are those of <see cref="Start"/>; the timeout applies to
        /// camera 0.
        /// </para>
        /// </summary>
        public static UvcClipRecorder StartGrid(IReadOnlyList<UvcClipSource> cameras, string path,
                                                UvcClipWriterSettings settings, long impactQpc, double preSeconds,
                                                double postSeconds, double timeoutSeconds = 0)
        {
            CheckWindow(cameras, preSeconds, postSeconds);
            if (cameras.Count > UvcGrid.MaxCells) throw new ArgumentException("at most 4 cameras", nameof(cameras));
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is empty", nameof(path));
            if (!UvcGrid.SizeOk(settings.Width, settings.Height))
            {
                throw new ArgumentException("grid width and height must be multiples of 4", nameof(settings));
            }
            if (settings.FpsNumerator <= 0 || settings.FpsDenominator <= 0)
            {
                throw new ArgumentException("grid fps must be positive", nameof(settings));
            }
            int frameBytes = settings.Width * settings.Height * 3 / 2;
            foreach (var c in cameras)
            {
                if (c.Ring.FrameBytes < frameBytes)
                {
                    throw new ArgumentException($"ring of {c.Name ?? "a camera"} holds {c.Ring.FrameBytes} bytes " +
                                                $"per frame; the grid size needs {frameBytes}", nameof(cameras));
                }
            }
            var r = new UvcClipRecorder(cameras, 1, impactQpc, preSeconds, postSeconds,
                                        timeoutSeconds > 0 ? timeoutSeconds : 2, path, settings);
            r._running = 1;
            r._threads[0] = new Thread(r.RunGrid) { IsBackground = true, Name = "UvcClipRecorder grid" };
            r._threads[0].Start();
            return r;
        }

        private UvcClipRecorder(IReadOnlyList<UvcClipSource> cameras, int workers, long impactQpc, double pre,
                                double post, double timeoutSeconds, string gridPath, UvcClipWriterSettings gridSettings)
            : this(cameras, workers, impactQpc, pre, post, timeoutSeconds)
        {
            _gridPath = gridPath;
            _gridSettings = gridSettings;
        }

        private static void CheckWindow(IReadOnlyList<UvcClipSource> sources, double pre, double post)
        {
            if (sources == null || sources.Count == 0) throw new ArgumentException("no sources", nameof(sources));
            if (!(pre >= 0) || !(post >= 0) || pre + post <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pre), "pre and post must be >= 0, and not both 0");
            }
            foreach (var s in sources)
            {
                if (s == null || s.Ring == null) throw new ArgumentException("source without a ring", nameof(sources));
            }
        }

        public long ImpactQpc { get; }
        public double PreSeconds { get; }
        public double PostSeconds { get; }

        /// <summary>0 to 1: how far the slowest camera has got through the clip window.</summary>
        public float Progress
        {
            get
            {
                double min = 1;
                lock (_progress)
                {
                    foreach (double p in _progress) min = Math.Min(min, p);
                }
                return (float)min;
            }
        }

        public bool IsDone => Volatile.Read(ref _result) != null;

        /// <summary>Set once <see cref="IsDone"/>; null before.</summary>
        public UvcClipResult Result => Volatile.Read(ref _result);

        /// <summary>Waits until done (or the timeout passes). Returns <see cref="IsDone"/>.</summary>
        public bool Wait(int millisecondsTimeout = Timeout.Infinite)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var t in _threads)
            {
                int left = millisecondsTimeout < 0
                    ? Timeout.Infinite
                    : (int)Math.Max(0, millisecondsTimeout - clock.ElapsedMilliseconds);
                if (!t.Join(left)) break;
            }
            return IsDone;
        }

        /// <summary>Stops every worker; files not yet finished are deleted.</summary>
        public void Cancel() => _cancel = true;

        /// <summary>Cancels if still running and waits for the workers.</summary>
        public void Dispose()
        {
            if (!IsDone) _cancel = true;
            foreach (var t in _threads) t?.Join();
        }

        private void Run(int index)
        {
            var source = _sources[index];
            var file = new UvcClipFile { Name = source.Name };
            UvcClipWriter writer = null;
            UvcFrameRingReader reader = null;
            try
            {
                reader = source.Ring.Pin(_originQpc);
                long lastFrameId = -1;
                long firstQpc = 0, lastQpc = 0;
                long lastProgressAt = UvcClock.Now;
                int seen = 0;                     // frames read, inside the window or not
                long seenFirst = 0, seenLast = 0;
                while (!_cancel)
                {
                    if (!reader.TryRead(out var f))
                    {
                        if (UvcClock.Now - lastProgressAt > _timeoutTicks)
                        {
                            file.Truncated = true;
                            break;
                        }
                        Thread.Sleep(2);
                        continue;
                    }
                    lastProgressAt = UvcClock.Now;
                    if (seen++ == 0) seenFirst = f.QpcTimestamp;
                    seenLast = f.QpcTimestamp;
                    if (f.QpcTimestamp > _endQpc) break;  // past the window: done
                    if (f.QpcTimestamp < _originQpc) continue;
                    if (writer == null)
                    {
                        writer = UvcClipWriter.Open(source.Path, source.Settings);
                        file.Encoder = writer.Encoder;
                        firstQpc = f.QpcTimestamp;
                    }
                    else if (f.FrameId > lastFrameId + 1)
                    {
                        file.FrameIdGaps += f.FrameId - lastFrameId - 1;
                    }
                    writer.Write(f.Data, f.ByteCount, f.QpcTimestamp);  // copies before returning
                    lastFrameId = f.FrameId;
                    lastQpc = f.QpcTimestamp;
                    file.Frames++;
                    SetProgress(index, (double)(lastQpc - _originQpc) / Math.Max(1, _endQpc - _originQpc));
                }
                reader.Dispose();
                reader = null;
                if (_cancel) return;
                if (writer == null)
                {
                    file.Error = seen == 0
                        ? $"no frames in the clip window (the camera delivered none for {UvcClock.ToSeconds(_timeoutTicks):0.#} s)"
                        : $"no frames in the clip window: read {seen}, captured {UvcClock.ToSeconds(seenFirst - _originQpc):0.000} s " +
                          $"to {UvcClock.ToSeconds(seenLast - _originQpc):0.000} s from its start " +
                          $"(window {UvcClock.ToSeconds(_endQpc - _originQpc):0.000} s)";
                    return;
                }
                writer.Finish();
                file.Path = source.Path;
                file.FirstFrameOffsetSeconds = UvcClock.ToSeconds(firstQpc - _originQpc);
                file.LastFrameOffsetSeconds = UvcClock.ToSeconds(lastQpc - _originQpc);
            }
            catch (Exception e)
            {
                file.Error = e.Message;
                file.Path = null;
            }
            finally
            {
                reader?.Dispose();
                writer?.Dispose();  // deletes the file unless Finish succeeded
                if (_cancel || file.Error != null)
                {
                    file.Path = null;
                    TryDelete(source.Path, writer);
                }
                SetProgress(index, 1);
                _files[index] = file;
                if (Interlocked.Decrement(ref _running) == 0) Complete();
            }
        }

        // One camera of a stitched clip, on the grid worker.
        private sealed class GridCell
        {
            public UvcFrameRingReader Reader;
            public UvcRingFrame Current;  // the last frame read; valid until the next TryRead
            public bool HasCurrent;
            public bool Stalled;          // a wait for its next frame timed out: don't wait again
            public long LastUsedSequence = -1;
            public long LastUsedFrameId = -1;
            public long MaxOffsetTicks;
            public UvcGridCamera Stats;
        }

        private void RunGrid()
        {
            var file = new UvcClipFile { Name = "grid" };
            var cells = new GridCell[_sources.Length];
            UvcClipWriter writer = null;
            var tiles = new UvcGridTile[_sources.Length];
            long maxOffset = SecondsToTicks(GridMaxOffsetSeconds);
            long period = (long)((double)UvcClock.Frequency * _gridSettings.FpsDenominator / _gridSettings.FpsNumerator);
            int frameBytes = _gridSettings.Width * _gridSettings.Height * 3 / 2;
            try
            {
                for (int i = 0; i < cells.Length; i++)
                {
                    cells[i] = new GridCell
                    {
                        // The others start one frame early so the clip's first frame can pair
                        // with a frame captured just before the origin.
                        Reader = _sources[i].Ring.Pin(i == 0 ? _originQpc : _originQpc - period),
                        Stats = new UvcGridCamera { Name = _sources[i].Name, Cell = i },
                    };
                }
                var master = cells[0];
                long firstQpc = 0, lastQpc = 0;
                long lastProgressAt = UvcClock.Now;
                int seen = 0;
                while (!_cancel)
                {
                    if (!master.Reader.TryRead(out var f))
                    {
                        if (UvcClock.Now - lastProgressAt > _timeoutTicks)
                        {
                            file.Truncated = true;
                            break;
                        }
                        Thread.Sleep(2);
                        continue;
                    }
                    lastProgressAt = UvcClock.Now;
                    seen++;
                    if (f.QpcTimestamp > _endQpc) break;
                    if (f.QpcTimestamp < _originQpc) continue;
                    long t = f.QpcTimestamp;
                    master.Current = f;
                    master.HasCurrent = true;
                    for (int i = 0; i < cells.Length; i++)
                    {
                        var c = cells[i];
                        if (i > 0) SeekNearest(c, t, maxOffset);
                        long offset = c.HasCurrent ? Math.Abs(c.Current.QpcTimestamp - t) : long.MaxValue;
                        if (!c.HasCurrent || offset > maxOffset || c.Current.ByteCount < frameBytes)
                        {
                            tiles[i] = default;
                            c.Stats.Black++;
                            continue;
                        }
                        tiles[i] = new UvcGridTile(c.Current.Data, c.Current.ByteCount);
                        if (c.Current.Sequence == c.LastUsedSequence)
                        {
                            c.Stats.Repeated++;
                            continue;
                        }
                        if (c.LastUsedFrameId >= 0 && c.Current.FrameId > c.LastUsedFrameId + 1)
                        {
                            c.Stats.FrameIdGaps += c.Current.FrameId - c.LastUsedFrameId - 1;
                        }
                        c.LastUsedSequence = c.Current.Sequence;
                        c.LastUsedFrameId = c.Current.FrameId;
                        c.MaxOffsetTicks = Math.Max(c.MaxOffsetTicks, offset);
                        c.Stats.Frames++;
                    }
                    if (writer == null)
                    {
                        writer = UvcClipWriter.Open(_gridPath, _gridSettings);
                        file.Encoder = writer.Encoder;
                        firstQpc = t;
                    }
                    writer.WriteGrid(tiles, t);  // copies before returning
                    lastQpc = t;
                    file.Frames++;
                    SetProgress(0, (double)(lastQpc - _originQpc) / Math.Max(1, _endQpc - _originQpc));
                }
                foreach (var c in cells) c.Stats.MaxOffsetSeconds = UvcClock.ToSeconds(c.MaxOffsetTicks);
                file.FrameIdGaps = master.Stats.FrameIdGaps;
                var stats = new UvcGridCamera[cells.Length];
                for (int i = 0; i < cells.Length; i++) stats[i] = cells[i].Stats;
                file.GridCameras = stats;
                ReleaseReaders(cells);
                if (_cancel) return;
                if (writer == null)
                {
                    file.Error = seen == 0
                        ? $"no frames in the clip window (camera 0 delivered none for {UvcClock.ToSeconds(_timeoutTicks):0.#} s)"
                        : $"no frames of camera 0 in the clip window (read {seen})";
                    return;
                }
                writer.Finish();
                file.Path = _gridPath;
                file.FirstFrameOffsetSeconds = UvcClock.ToSeconds(firstQpc - _originQpc);
                file.LastFrameOffsetSeconds = UvcClock.ToSeconds(lastQpc - _originQpc);
            }
            catch (Exception e)
            {
                file.Error = e.Message;
                file.Path = null;
            }
            finally
            {
                ReleaseReaders(cells);
                writer?.Dispose();  // deletes the file unless Finish succeeded
                if (_cancel || file.Error != null)
                {
                    file.Path = null;
                    TryDelete(_gridPath, writer);
                }
                SetProgress(0, 1);
                _files[0] = file;
                if (Interlocked.Decrement(ref _running) == 0) Complete();
            }
        }

        // Moves c.Current to the camera's frame captured nearest to t. Frames come in time
        // order, so it advances while the next frame is at least as close. If the next frame is
        // not written yet and every frame so far is earlier than t, a closer one may still come:
        // wait for it up to maxWait (once; a camera that keeps us waiting is not waited for
        // again until it delivers).
        private void SeekNearest(GridCell c, long t, long maxWait)
        {
            long deadline = c.Stalled ? 0 : UvcClock.Now + maxWait;
            while (!_cancel)
            {
                if (c.Reader.TryPeekTimestamp(out long next))
                {
                    c.Stalled = false;
                    if (c.HasCurrent && Math.Abs(next - t) > Math.Abs(c.Current.QpcTimestamp - t)) return;
                    c.HasCurrent = c.Reader.TryRead(out c.Current);  // releases the previous one
                    continue;
                }
                if (c.HasCurrent && c.Current.QpcTimestamp >= t) return;  // later ones are farther
                if (UvcClock.Now >= deadline)
                {
                    c.Stalled = true;
                    return;
                }
                Thread.Sleep(1);
            }
        }

        private static void ReleaseReaders(GridCell[] cells)
        {
            foreach (var c in cells)
            {
                if (c == null) continue;
                c.Reader?.Dispose();
                c.Reader = null;
                c.HasCurrent = false;
            }
        }

        private static void TryDelete(string path, UvcClipWriter writer)
        {
            // A finished file of a cancelled clip; unfinished ones the encoder already removed.
            if (writer == null || !writer.Finished) return;
            try
            {
                File.Delete(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void Complete()
        {
            if (_cancel)
            {
                // Files other cameras finished before the cancel: a cancelled clip leaves none.
                foreach (var f in _files)
                {
                    if (f.Path == null) continue;
                    try
                    {
                        File.Delete(f.Path);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    f.Path = null;
                }
            }
            Volatile.Write(ref _result, new UvcClipResult
            {
                ImpactQpc = ImpactQpc,
                OriginQpc = _originQpc,
                PreSeconds = PreSeconds,
                PostSeconds = PostSeconds,
                Cancelled = _cancel,
                Files = (UvcClipFile[])_files.Clone(),
            });
        }

        private void SetProgress(int index, double value)
        {
            lock (_progress) _progress[index] = Math.Max(0, Math.Min(1, value));
        }

        private static long SecondsToTicks(double seconds) => (long)(seconds * UvcClock.Frequency);
    }
}
