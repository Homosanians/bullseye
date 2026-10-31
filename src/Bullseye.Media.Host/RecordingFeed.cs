using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// Hands one stream's sessions and frames from its receive thread to the thread that writes.
/// The ingest driver's callbacks must return at once and must never throw (a callback that
/// throws ends the stream for good), so nothing here touches the store or the recorder on the
/// calling thread: each call queues a piece of work and returns.
/// <para>
/// Receiving never waits for the disk. A frame is queued only when it gets its bytes from the
/// <see cref="WriteQueueBudget"/> every stream's queue shares, and gives them back once it is written.
/// When the writer falls behind and the budget refuses a frame, a drop begins: that frame and every
/// one after it is dropped and counted, up to the next keyframe the budget takes, where the stream is
/// recorded again in a new segment. A group of pictures is never thinned out: one missing frame would
/// spoil the rest of it. The head of the group before the first refused frame was queued and is
/// written: it starts at its keyframe, so it plays, and ends the segment before the drop.
/// </para>
/// <para>
/// Every drop is handed to the recorder as a stretch of <see cref="DropCause.WriterBehind"/>, which it reports
/// with its segments (<see cref="SegmentEvents.Dropped"/>), so the index and the timeline know it as "disk too slow".
/// The recorder is told when the drop begins, once a minute of stream time while it lasts, and when it ends;
/// a drop ends at the keyframe that fits, at a new session and when the stream stops or stops being recorded,
/// so camera-away time is never counted as dropped. The drop is logged at Warning when it begins and, with the
/// frames it cost, when it ends; at most one drop per stream per minute of stream time is logged, and the
/// next line says how many were not. Lines are written from the thread pool, never from the receive thread.
/// A frame larger than the budget could ever hold (<see cref="WriteQueueRefusal.NeverFits"/>) is not a
/// slow disk: that drop is logged as a configuration problem instead.
/// </para>
/// <para>
/// Audio (D5) goes through the same queue and the same budget, and gives way first: a frame is queued only while the
/// budget is at most half used (<see cref="WriteQueueBudget.TryReserveAudio"/>), so the queues refuse audio well before any
/// video frame, whatever the priority; and while a drop of video lasts, its audio is dropped with it. Every audio frame
/// dropped is counted (<see cref="AudioFramesDropped"/>) and the count is logged at most once a minute of stream time.
/// Audio never begins, ends or extends a drop of video.
/// </para>
/// <para>
/// Threading: <see cref="BeginSession"/>, <see cref="Append"/> and <see cref="Complete"/> are called
/// from one thread at a time: the receive thread, or whoever changes or closes the stream, which
/// <see cref="StreamPipeline"/> keeps apart with a lock. They take the budget's short lock and queue
/// work; they never wait, log or write. The queued work runs on the writing thread.
/// The counters and <see cref="SlowDisk"/> may be read from any thread.
/// </para>
/// </summary>
public sealed class RecordingFeed
{
    /// <summary>How much stream time passes between two notes to the recorder of a drop that lasts, and between two drops of one stream that are logged.</summary>
    public static readonly TimeSpan TellInterval = TimeSpan.FromMinutes(1);

    private static readonly long TellTicks = (long)(TellInterval.TotalSeconds * MediaTime.ClockRate);

    /// <summary>How much stream time without a drop ends an episode of a slow disk (<see cref="SlowDiskState.SlowSince"/>).</summary>
    public static readonly TimeSpan SlowEpisodeGap = TimeSpan.FromMinutes(5);

    private static readonly long SlowEpisodeGapTicks = (long)(SlowEpisodeGap.TotalSeconds * MediaTime.ClockRate);

    private readonly Func<Action, bool> _post;
    private readonly WriteQueueBudget _budget;
    private readonly ILogger _logger;
    private readonly string _camera;
    private readonly StreamRole _role;
    private readonly string _stream;

    // The drop in progress, if any. Touched only by the one thread that calls in at a time.
    private bool _dropping;
    private MediaTime _dropFrom;
    private MediaTime _dropLast;
    private MediaTime _dropToldUpTo;
    private long _dropFrames;
    private bool _dropNeverFits;
    private bool _dropLogged;
    private bool _dropTooSmallSaid;

    // The stream's groups of pictures, measured as they arrive: the one in progress and the last whole one.
    private long _groupBytes;
    private long _lastGroupBytes;

    // Which drops are logged: one per TellInterval of stream time, and how many were not since the last that was.
    private MediaTime? _lastLogged;
    private long _unloggedDrops;
    private long _unloggedFrames;

    private long _queuedBytes;
    private long _audioFramesDropped;
    private long _audioDropsUnlogged;
    private MediaTime? _audioLogged;
    private long _framesDropped;
    private long _framesDroppedSlowDisk;
    private long _framesDroppedTooLarge;
    private long _framesDroppedWriterStopped;
    private long _dropsReported;
    private long _dropsBegun;
    private long _droppingSinceTicks;
    private long _lastDropEndedTicks;
    private long _slowSinceTicks;
    private long _faults;

    /// <param name="recorder">The stream's recorder. Only the queued work touches it.</param>
    /// <param name="post">Queues work for the writing thread; false when that thread takes no more.</param>
    /// <param name="budget">The memory every stream's queue shares. A frame is queued only when it gets its bytes from here.</param>
    /// <param name="logger">Lines about this stream.</param>
    public RecordingFeed(StreamRecorder recorder, Func<Action, bool> post, WriteQueueBudget budget, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(recorder);
        ArgumentNullException.ThrowIfNull(post);
        ArgumentNullException.ThrowIfNull(budget);
        ArgumentNullException.ThrowIfNull(logger);
        Recorder = recorder;
        _post = post;
        _budget = budget;
        _logger = logger;
        _camera = recorder.CameraId;
        _role = recorder.Stream;
        _stream = recorder.Stream == StreamRole.Main ? "main" : "sub";
    }

    /// <summary>A feed with a budget of its own, as before the budget was shared. For tests of one stream.</summary>
    /// <param name="recorder">The stream's recorder. Only the queued work touches it.</param>
    /// <param name="post">Queues work for the writing thread; false when that thread takes no more.</param>
    /// <param name="maxQueuedBytes">The most frame bytes that may wait for the writing thread.</param>
    /// <param name="logger">Lines about this stream.</param>
    public RecordingFeed(StreamRecorder recorder, Func<Action, bool> post, long maxQueuedBytes, ILogger logger)
        : this(recorder, post, new WriteQueueBudget(maxQueuedBytes > 0 ? maxQueuedBytes : throw new ArgumentOutOfRangeException(nameof(maxQueuedBytes)), WriteQueuePriority.Equal), logger)
    {
    }

    public StreamRecorder Recorder { get; }

    /// <summary>Bytes of frames queued and not written yet. They are this stream's part of the budget's used bytes.</summary>
    public long QueuedBytes => Interlocked.Read(ref _queuedBytes);

    /// <summary>
    /// Frames that never got into the recorder, whatever the reason: the budget refused them (<see cref="SlowDisk"/>
    /// says how many), the writer had stopped, or the recorder threw while taking one.
    /// </summary>
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>Audio frames that never got into the recorder: the budget refused them, they went with a dropped group of pictures, or the writer had stopped.</summary>
    public long AudioFramesDropped => Interlocked.Read(ref _audioFramesDropped);

    /// <summary>How many drops have ended and were handed to the recorder to report.</summary>
    public long DropsReported => Interlocked.Read(ref _dropsReported);

    /// <summary>How many times the recorder threw something that was not a storage failure.</summary>
    public long Faults => Interlocked.Read(ref _faults);

    /// <summary>What the budget cost this stream: whether it is dropping now, since when, and how much it dropped.</summary>
    public SlowDiskState SlowDisk
    {
        get
        {
            long since = Interlocked.Read(ref _droppingSinceTicks);
            long ended = Interlocked.Read(ref _lastDropEndedTicks);
            return new SlowDiskState(
                since != 0,
                since != 0 ? new MediaTime(since).ToUtc() : null,
                ended != 0 ? new MediaTime(ended).ToUtc() : null,
                DropsReported,
                Interlocked.Read(ref _framesDroppedSlowDisk),
                Interlocked.Read(ref _framesDroppedTooLarge),
                Interlocked.Read(ref _framesDroppedWriterStopped),
                Interlocked.Read(ref _dropsBegun),
                Interlocked.Read(ref _slowSinceTicks) is not 0 and long slow ? new MediaTime(slow).ToUtc() : null);
        }
    }

    /// <summary>A new ingest session begins: a drop in progress ends, the recorder ends its segment and waits for the session's keyframe.</summary>
    public void BeginSession(VideoCodec codec)
    {
        EndDrop(resumedAt: null);

        // A group is measured within one session: the old session's unfinished one says nothing about the new one.
        _groupBytes = 0;
        _lastGroupBytes = 0;
        _post(() => Guarded(() => Recorder.BeginSession(codec), framesInHand: 0));
    }

    public void Append(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        int bytes = unit.Data.Length;

        // The size of the stream's last whole group of pictures, keyframe to keyframe, dropped frames included.
        if (unit.IsKeyframe)
        {
            _lastGroupBytes = _groupBytes;
            _groupBytes = 0;
        }

        _groupBytes += bytes;

        // During a drop only a keyframe may end it; anything else is dropped without asking the budget.
        if (_dropping && !unit.IsKeyframe)
        {
            Dropped(unit);
            return;
        }

        // A keyframe ends a drop only when the queues have drained well: see MayResume. Otherwise a disk that is
        // steadily too slow would let one keyframe in, run out of room in the middle of its group, and begin a new
        // drop, a segment and a drop row for every group.
        if (_dropping && !MayResume(bytes, out bool neverFits))
        {
            Dropped(unit, neverFits);
            return;
        }

        // A frame of no bytes holds no memory and asks for none.
        WriteQueueReservation? reservation = null;
        if (bytes > 0 && !_budget.TryReserve(_role, bytes, out reservation, out WriteQueueRefusal refusal))
        {
            if (_dropping)
            {
                Dropped(unit, refusal == WriteQueueRefusal.NeverFits);
            }
            else
            {
                BeginDrop(unit, refusal);
            }

            return;
        }

        // Frames are missing before this keyframe: the recorder must not join it to what it has.
        // The session itself goes on, so the recorder keeps its parameter sets and its pace.
        EndDrop(resumedAt: unit.Time);

        Interlocked.Add(ref _queuedBytes, bytes);
        bool queued = _post(() =>
        {
            try
            {
                Guarded(() => Recorder.Append(unit), framesInHand: 1);
            }
            finally
            {
                Interlocked.Add(ref _queuedBytes, -bytes);
                reservation?.Release();
            }
        });

        if (!queued)
        {
            Interlocked.Add(ref _queuedBytes, -bytes);
            reservation?.Release();
            Interlocked.Increment(ref _framesDropped);
            Interlocked.Increment(ref _framesDroppedWriterStopped);
        }
    }

    /// <summary>The audio of the session that began (null for none), for the recorder; called after <see cref="BeginSession"/>.</summary>
    public void BeginAudio(AudioFormat? format) => _post(() => Guarded(() => Recorder.BeginAudio(format), framesInHand: 0));

    /// <summary>
    /// One audio frame of the session. Queued only when the budget gives audio room and no drop of video is in progress;
    /// otherwise dropped and counted. Never touches the video's drop.
    /// </summary>
    public void AppendAudio(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        int bytes = unit.Data.Length;
        WriteQueueReservation? reservation = null;
        if (_dropping || (bytes > 0 && !_budget.TryReserveAudio(_role, bytes, out reservation)))
        {
            DropAudio(unit);
            return;
        }

        Interlocked.Add(ref _queuedBytes, bytes);
        bool queued = _post(() =>
        {
            try
            {
                Recorder.AppendAudio(unit);
            }
#pragma warning disable CA1031 // Audio must never cost video: a fault here costs this frame and nothing else.
            catch (Exception)
#pragma warning restore CA1031
            {
                Interlocked.Increment(ref _audioFramesDropped);
            }
            finally
            {
                Interlocked.Add(ref _queuedBytes, -bytes);
                reservation?.Release();
            }
        });

        if (!queued)
        {
            Interlocked.Add(ref _queuedBytes, -bytes);
            reservation?.Release();
            DropAudio(unit);
        }
    }

    /// <summary>Counts an audio frame that did not get in, and logs the count at most once a minute of stream time.</summary>
    private void DropAudio(AudioUnit unit)
    {
        long total = Interlocked.Increment(ref _audioFramesDropped);
        _audioDropsUnlogged++;
        if (_audioLogged is { } logged && unit.Time.Ticks >= logged.Ticks && unit.Time.Ticks - logged.Ticks < TellTicks)
        {
            return;
        }

        _audioLogged = unit.Time;
        long frames = _audioDropsUnlogged;
        _audioDropsUnlogged = 0;
        string camera = _camera;
        string stream = _stream;
        Say(logger => HostLog.AudioDropped(logger, camera, stream, frames, total));
    }

    /// <summary>The stream stops, for good, until the camera is back, or until it is recorded again: a drop in progress ends, and the recorder writes what it holds and completes its segment.</summary>
    public void Complete()
    {
        EndDrop(resumedAt: null);
        _post(() => Guarded(Recorder.Complete, framesInHand: 0));
    }

    /// <summary>The configuration problem, once per drop: this frame can never fit in the budget.</summary>
    private void SayTooSmall(AccessUnit unit)
    {
        _dropTooSmallSaid = true;
        string camera = _camera;
        string stream = _stream;
        long frameBytes = unit.Data.Length;
        long totalBytes = _budget.TotalBytes;
        long smallest = WriteQueueBudget.SmallestBytesFor(frameBytes);
        Say(logger => HostLog.BudgetTooSmall(logger, camera, stream, frameBytes, totalBytes, smallest));
    }

    private void BeginDrop(AccessUnit unit, WriteQueueRefusal refusal)
    {
        // A drop that begins after SlowEpisodeGap without one begins an episode of a slow disk.
        long ended = Interlocked.Read(ref _lastDropEndedTicks);
        if (Interlocked.Read(ref _slowSinceTicks) == 0 || unit.Time.Ticks < ended || unit.Time.Ticks - ended >= SlowEpisodeGapTicks)
        {
            Interlocked.Exchange(ref _slowSinceTicks, Math.Max(1, unit.Time.Ticks));
        }

        _dropTooSmallSaid = false;
        _dropping = true;
        _dropFrom = unit.Time;
        _dropLast = unit.Time;
        _dropToldUpTo = unit.Time;
        _dropFrames = 0;
        _dropNeverFits = refusal == WriteQueueRefusal.NeverFits;
        Interlocked.Increment(ref _dropsBegun);
        Interlocked.Exchange(ref _droppingSinceTicks, Math.Max(1, unit.Time.Ticks));
        CountDropped();

        // The recorder ends its segment with what it was given before this frame, at once, not when the drop ends.
        TellRecorder();

        _dropLogged = _lastLogged is not { } logged || unit.Time.Ticks < logged.Ticks || unit.Time.Ticks - logged.Ticks >= TellTicks;
        if (!_dropLogged)
        {
            return;
        }

        _lastLogged = unit.Time;
        long unloggedDrops = _unloggedDrops;
        long unloggedFrames = _unloggedFrames;
        _unloggedDrops = 0;
        _unloggedFrames = 0;
        string camera = _camera;
        string stream = _stream;
        DateTimeOffset from = unit.Time.ToUtc();
        WriteQueueUsage usage = _budget.Snapshot();
        if (_dropNeverFits)
        {
            SayTooSmall(unit);
        }
        else
        {
            Say(logger => HostLog.DiskTooSlow(logger, camera, stream, from, usage.UsedBytes, usage.TotalBytes, unloggedDrops, unloggedFrames));
        }
    }

    /// <summary>
    /// Whether a keyframe of <paramref name="bytes"/> may end the drop: the stream's class holds no more than half of
    /// what it may hold, and there is room for the keyframe and a group as large as the stream's last one (or for half
    /// its share, when a group is larger than that). Then several whole groups are written before the room can run out
    /// again, and a disk that is steadily too slow costs a drop every few groups, of whole groups, instead of one per group.
    /// </summary>
    /// <param name="bytes">The keyframe's size.</param>
    /// <param name="neverFits">The keyframe is larger than the class may ever hold.</param>
    private bool MayResume(long bytes, out bool neverFits)
    {
        WriteQueueUsage usage = _budget.Snapshot();
        long share = WriteQueueBudget.ShareFor(usage, _role);
        long held = _role == StreamRole.Main ? usage.MainBytes : usage.SubBytes;
        neverFits = bytes > share;
        if (neverFits)
        {
            return false;
        }

        long room = Math.Min(usage.TotalBytes - usage.UsedBytes, share - held);
        long wanted = Math.Max(bytes, Math.Min(bytes + _lastGroupBytes, share / 2));
        return held <= share / 2 && room >= wanted;
    }

    /// <param name="unit">A frame of the drop in progress.</param>
    /// <param name="neverFits">For a keyframe the budget refused: whether it can never fit. Decides, per keyframe, which count the drop's frames go to from here.</param>
    private void Dropped(AccessUnit unit, bool? neverFits = null)
    {
        if (neverFits is { } tooLarge && tooLarge != _dropNeverFits)
        {
            _dropNeverFits = tooLarge;
            if (tooLarge && !_dropTooSmallSaid)
            {
                SayTooSmall(unit);
            }
        }

        _dropLast = unit.Time;
        CountDropped();
        if (unit.Time.Ticks - _dropToldUpTo.Ticks >= TellTicks)
        {
            // A long drop is told while it lasts, so that it is not all lost with the process.
            TellRecorder();
        }
    }

    private void CountDropped()
    {
        _dropFrames++;
        Interlocked.Increment(ref _framesDropped);
        if (_dropNeverFits)
        {
            Interlocked.Increment(ref _framesDroppedTooLarge);
        }
        else
        {
            Interlocked.Increment(ref _framesDroppedSlowDisk);
        }
    }

    /// <summary>Has the recorder know the drop up to its last frame so far.</summary>
    private void TellRecorder()
    {
        MediaTime from = _dropFrom;
        MediaTime last = _dropLast;
        _dropToldUpTo = last;
        _post(() => Guarded(() => Recorder.FramesLost(from, last, DropCause.WriterBehind), framesInHand: 0));
    }

    /// <param name="resumedAt">The keyframe that fits; null when the drop ends because the session or the recording does.</param>
    private void EndDrop(MediaTime? resumedAt)
    {
        if (!_dropping)
        {
            return;
        }

        _dropping = false;
        if (_dropLast.Ticks > _dropToldUpTo.Ticks)
        {
            TellRecorder();
        }

        MediaTime end = resumedAt ?? _dropLast;
        Interlocked.Exchange(ref _lastDropEndedTicks, Math.Max(1, end.Ticks));
        Interlocked.Exchange(ref _droppingSinceTicks, 0);
        Interlocked.Increment(ref _dropsReported);
        if (!_dropLogged)
        {
            _unloggedDrops++;
            _unloggedFrames += _dropFrames;
            return;
        }

        string camera = _camera;
        string stream = _stream;
        long frames = _dropFrames;
        DateTimeOffset from = _dropFrom.ToUtc();
        DateTimeOffset to = end.ToUtc();
        bool resumed = resumedAt is not null;
        if (_dropNeverFits)
        {
            Say(logger => HostLog.TooLargeDropEnded(logger, camera, stream, frames, from, to));
        }
        else if (resumed)
        {
            Say(logger => HostLog.DiskTooSlowEnded(logger, camera, stream, frames, from, to));
        }
        else
        {
            Say(logger => HostLog.DiskTooSlowEndedWithSession(logger, camera, stream, frames, from, to));
        }
    }

    /// <summary>
    /// Writes a line from the thread pool: a log provider may write to a console or a file and wait for it, and the
    /// receive thread must not, nor the writing thread, which is what is slow. A sink that throws costs the line only.
    /// </summary>
    private void Say(Action<ILogger> line) => ThreadPool.UnsafeQueueUserWorkItem(
        static state =>
        {
            try
            {
                state.Line(state.Logger);
            }
#pragma warning disable CA1031 // There is nobody to tell that telling failed.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        },
        (Line: line, Logger: _logger),
        preferLocal: false);

    /// <param name="work">What to do with the recorder.</param>
    /// <param name="framesInHand">How many frames the work is handing to the recorder; they are counted as dropped when it throws.</param>
    private void Guarded(Action work, int framesInHand)
    {
        try
        {
            work();
        }
#pragma warning disable CA1031 // A bug in recording one stream must cost that stream a segment, not stop the writing thread.
        catch (Exception error)
#pragma warning restore CA1031
        {
            // The recorder counted the frames it held; the one it was being given never got in.
            Interlocked.Add(ref _framesDropped, framesInHand);
            long faults = Interlocked.Increment(ref _faults);
            if (faults == 1 || faults % 1000 == 0)
            {
                HostLog.RecorderFault(_logger, error, _camera, _stream, faults);
            }

            Reset();
        }
    }

    /// <summary>After a fault the recorder may hold half of something; starting over at the next keyframe is always sound.</summary>
    private void Reset()
    {
        try
        {
            Recorder.FramesLost();
        }
#pragma warning disable CA1031 // Already reported once above; the next keyframe tries again.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
