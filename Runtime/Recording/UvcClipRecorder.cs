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
        public bool Succeeded => Path != null && Error == null;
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
        /// <summary>One entry per source, in order.</summary>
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

        private UvcClipRecorder(IReadOnlyList<UvcClipSource> sources, long impactQpc, double pre, double post,
                                double timeoutSeconds)
        {
            _sources = new UvcClipSource[sources.Count];
            for (int i = 0; i < sources.Count; i++) _sources[i] = sources[i];
            _files = new UvcClipFile[_sources.Length];
            _progress = new double[_sources.Length];
            _threads = new Thread[_sources.Length];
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
            if (sources == null || sources.Count == 0) throw new ArgumentException("no sources", nameof(sources));
            if (!(preSeconds >= 0) || !(postSeconds >= 0) || preSeconds + postSeconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(preSeconds), "pre and post must be >= 0, and not both 0");
            }
            foreach (var s in sources)
            {
                if (s == null || s.Ring == null) throw new ArgumentException("source without a ring", nameof(sources));
                if (string.IsNullOrEmpty(s.Path)) throw new ArgumentException("source without a path", nameof(sources));
            }
            var r = new UvcClipRecorder(sources, impactQpc, preSeconds, postSeconds, timeoutSeconds > 0 ? timeoutSeconds : 2);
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
