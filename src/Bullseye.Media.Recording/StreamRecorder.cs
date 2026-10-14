using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Recording;

/// <summary>
/// Turns the video frames of ONE stream into segments in a store. Pure logic: no sockets, no
/// files and no clock; every time it uses is the timeline time of an access unit.
/// <para>
/// Fragments: one per group of pictures. A fragment is handed to the store when the keyframe
/// of the next group arrives, because only then is the length of its last frame known; that frame
/// lasts until the first frame of the next fragment. Where nothing follows (a break, or
/// <see cref="Complete"/>), the last frame repeats the length of the frame before it.
/// </para>
/// <para>
/// Segments: a new one starts at the first keyframe at or after
/// <see cref="StreamRecorderOptions.SegmentLength"/>. A segment is named by the timeline time of
/// its first frame, and it is begun in the store together with its first fragment, so the store
/// never holds a segment with a header and nothing else for longer than one call.
/// </para>
/// <para>
/// Breaks: the recorder ends the segment, and starts a new one at the next keyframe, on each of
/// these, and never stretches a frame across one: a new ingest session
/// (<see cref="BeginSession"/>); frames lost on their way here (<see cref="FramesLost"/>);
/// parameter sets that differ from the segment's; a step between two frames that is backward,
/// zero, or a jump forward; and a step longer than
/// <see cref="StreamRecorderOptions.MaxSampleDuration"/>. A changed parameter set does not
/// interrupt the stream, so there the old segment runs exactly up to the new one. After any other
/// break, frames up to the next keyframe cannot be decoded from a new file and are dropped.
/// </para>
/// <para>
/// Jumps: a forward step is a jump when it is longer than
/// <see cref="StreamRecorderOptions.JumpTolerance"/> and also longer than
/// <see cref="StreamRecorderOptions.JumpFactor"/> times the stream's pace. The pace is the step
/// between frames that the stream has shown twice in a row: one long step never becomes the pace,
/// so it is cut, and so is the next one however long; only when a step repeats is it taken as the
/// stream's new pace, after which a stream that has slowed down for good is no longer cut. The pace
/// outlives sessions and lost frames, so the first step after a reconnect is judged like any other.
/// Only before the recorder has seen any step at all is there no pace: that one step is accepted up
/// to the maximum sample duration, because a camera may really send one frame every 16 s, and it
/// stands in as the pace until two steps agree.
/// </para>
/// <para>
/// Dropped frames are counted, never hidden: frames before the first keyframe, frames after a
/// break, a group of pictures the writer refuses or that grows past
/// <see cref="StreamRecorderOptions.MaxGopBytes"/>, a lone keyframe whose length nothing tells,
/// and frames in hand when the store throws.
/// </para>
/// <para>
/// A storage failure costs the segment it happened on: it is logged at Error, the frames of that
/// segment that are not stored yet are dropped, and the next keyframe begins a fresh segment.
/// Only <see cref="SegmentStoreException"/> is treated so; anything else a store throws, an
/// ArgumentException included, is a bug: it is not caught, the frames in hand are counted as
/// dropped and the recorder starts over at the next keyframe if it is used again.
/// Both the Error lines and the Warning lines for refused groups of pictures are limited to one per
/// <see cref="StreamRecorderOptions.FailureLogInterval"/> of stream time, each with the number left out.
/// </para>
/// <para>
/// Audio is not recorded: the MP4 writer has no audio track yet, so the recorder is given video only.
/// </para>
/// <para>
/// Threading: every method is called from one thread at a time. <see cref="Counters"/> may be read from any thread.
/// </para>
/// </summary>
public sealed class StreamRecorder
{
    private readonly ISegmentStore _store;
    private readonly ILogger _logger;
    private readonly string _streamName;
    private readonly TimeSpan _maxSampleDuration;
    private long _segmentTicks;
    private readonly long _maxSampleTicks;
    private readonly long _jumpToleranceTicks;
    private readonly long _jumpFactor;
    private readonly long _maxGopBytes;
    private readonly long _logIntervalTicks;

    private List<AccessUnit> _pending = [];
    private long _pendingBytes;
    private VideoCodec? _codec;
    private CodecConfiguration? _configuration;
    private FragmentedMp4Writer? _writer;
    private ISegmentWriter? _segment;
    private MediaTime? _segmentStart;
    private DateTimeOffset _segmentStartUtc;
    private int _fragmentsInSegment;
    private bool _awaitingKeyframe = true;

    private MediaTime? _lastTime;

    // The stream's pace: the step between frames it has shown twice in a row. 0 before the first step ever.
    private long _pace;

    // The newest step, jump or not: when the next one is like it, that is the pace.
    private long _lastStep;

    private LogLimit _storageFailureLog;
    private LogLimit _groupDroppedLog;

    private long _segmentsCompleted;
    private long _fragmentsWritten;
    private long _framesWritten;
    private long _framesDropped;
    private long _storageFailures;
    private long _bytesWritten;

    public StreamRecorder(string cameraId, StreamRole stream, ISegmentStore store, StreamRecorderOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        if (!SegmentPath.IsValidCameraId(cameraId))
        {
            throw new ArgumentException($"Invalid camera id '{cameraId}'.", nameof(cameraId));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.SegmentLength, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxSampleDuration, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.JumpTolerance, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.JumpFactor, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxGopBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.FailureLogInterval, TimeSpan.Zero, nameof(options));

        CameraId = cameraId;
        Stream = stream;
        _store = store;
        _logger = logger;
        _streamName = stream == StreamRole.Main ? "main" : "sub";
        _maxSampleDuration = options.MaxSampleDuration;
        _segmentTicks = Ticks(options.SegmentLength);
        _maxSampleTicks = Ticks(options.MaxSampleDuration);
        _jumpToleranceTicks = Ticks(options.JumpTolerance);
        _jumpFactor = options.JumpFactor;
        _maxGopBytes = options.MaxGopBytes;
        _logIntervalTicks = Ticks(options.FailureLogInterval);
    }

    public string CameraId { get; }

    public StreamRole Stream { get; }

    /// <summary>
    /// A new segment starts at the first keyframe at or after this long into the current one. It
    /// may be changed while recording, from the thread that calls the recorder; the change applies at the next keyframe.
    /// </summary>
    public TimeSpan SegmentLength
    {
        get => TimeSpan.FromTicks(_segmentTicks >= long.MaxValue / 1000 ? long.MaxValue : _segmentTicks * 1000 / 9);
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            _segmentTicks = Ticks(value);
        }
    }

    public RecorderCounters Counters => new(
        Volatile.Read(ref _segmentsCompleted),
        Volatile.Read(ref _fragmentsWritten),
        Volatile.Read(ref _framesWritten),
        Volatile.Read(ref _framesDropped),
        Volatile.Read(ref _storageFailures),
        Volatile.Read(ref _bytesWritten));

    /// <summary>
    /// Marks the start of an ingest session: the first, and every one after a reconnect. Frames
    /// before and after do not join up and the codec may have changed, so the open segment ends
    /// with what it has, the parameter sets seen so far are forgotten, and the session's first
    /// keyframe starts a new segment. The stream's pace is kept: it is the same camera.
    /// </summary>
    public void BeginSession(VideoCodec codec)
    {
        try
        {
            EndSegment();
        }
        finally
        {
            // Also when the store throws something unexpected: the next frames belong to the new session all the same.
            _codec = codec;
            _configuration = null;
            _lastTime = null;
            _awaitingKeyframe = true;
        }
    }

    /// <summary>
    /// Tells the recorder that frames of the session never reached it. The open segment ends with
    /// what it has and the next keyframe starts a new one, so the hole shows as a gap. The session
    /// goes on: its codec, its parameter sets and the stream's pace are kept. Before any session this does nothing.
    /// </summary>
    public void FramesLost()
    {
        try
        {
            EndSegment();
        }
        finally
        {
            _lastTime = null;
            _awaitingKeyframe = true;
        }
    }

    /// <summary>Takes the next video frame of the session, in the order received.</summary>
    /// <exception cref="InvalidOperationException">No session was begun.</exception>
    public void Append(AccessUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (_codec is null)
        {
            throw new InvalidOperationException("BeginSession must be called before the first frame.");
        }

        MediaTime? before = _lastTime;
        _lastTime = unit.Time;
        if (before is { } last)
        {
            NoteStep(unit.Time.Ticks - last.Ticks);
        }

        if (unit.IsKeyframe)
        {
            // The group of pictures before this keyframe is whole now; its last frame lasts until here.
            WritePending(unit.Time);
            if (_segmentStart is { } start && unit.Time.Ticks - start.Ticks >= _segmentTicks)
            {
                CompleteSegment();
            }

            _segmentStart ??= unit.Time;
            _awaitingKeyframe = false;
        }
        else if (_awaitingKeyframe)
        {
            Interlocked.Increment(ref _framesDropped);
            return;
        }

        if (_pendingBytes + unit.Data.Length > _maxGopBytes)
        {
            DropPending(extraFrames: 1, $"the group of pictures passed {_maxGopBytes} bytes without a keyframe");
            return;
        }

        _pending.Add(unit);
        _pendingBytes += unit.Data.Length;
    }

    /// <summary>
    /// Writes the group of pictures in progress and completes the open segment. Called when the
    /// stream stops, for good or until a camera comes back; a later session starts a new segment as after any break.
    /// </summary>
    public void Complete()
    {
        try
        {
            EndSegment();
        }
        finally
        {
            _lastTime = null;
            _awaitingKeyframe = true;
        }
    }

    private static long Ticks(TimeSpan span) => span.Ticks >= long.MaxValue / 9 ? long.MaxValue : span.Ticks * 9 / 1000;

    /// <summary>Looks at the step from the frame before to this one, and ends the segment when the step is a break.</summary>
    private void NoteStep(long step)
    {
        string? reason = null;
        if (step <= 0)
        {
            reason = "time did not move forward";
        }
        else if (step > _maxSampleTicks)
        {
            reason = "the step is longer than a frame may last in a file";
        }
        else if (_pace > 0 && step > _jumpToleranceTicks && step > _jumpFactor * _pace)
        {
            reason = "time jumped forward";
        }

        if (reason is not null)
        {
            if (_segmentStart is not null)
            {
                RecorderLog.Break(_logger, CameraId, _streamName, reason, step / 90.0);
            }

            // Still with the pace from before this step: a lone keyframe ended here lasts one ordinary frame.
            EndSegment();
            _awaitingKeyframe = true;
        }

        if (step <= 0 || step > _maxSampleTicks)
        {
            return;
        }

        // Judged first, learned from second: the step that repeats a jump is itself still cut.
        if (_pace == 0 || (_lastStep > 0 && step <= _jumpFactor * _lastStep && _lastStep <= _jumpFactor * step))
        {
            _pace = step;
        }

        _lastStep = step;
    }

    /// <summary>Ends the segment at a break: the frames in hand are written without reaching across it.</summary>
    private void EndSegment()
    {
        WritePending(next: null);
        CompleteSegment();
    }

    /// <summary>Writes the frames in hand as one fragment. When this returns or throws, none are in hand and each is counted as written or dropped.</summary>
    /// <param name="next">The time of the frame that follows without a break, when there is one.</param>
    private void WritePending(MediaTime? next)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        List<AccessUnit> units = _pending;
        _pending = [];
        _pendingBytes = 0;
        bool accounted = false;
        try
        {
            if (next is null && units.Count == 1 && _fragmentsInSegment == 0)
            {
                // A keyframe on its own at the start of a segment: neither a following frame nor an earlier
                // one in the file tells how long it lasts. The stream's pace does, once there is one.
                if (_pace <= 0)
                {
                    accounted = true;
                    Drop(units.Count);
                    AbandonSegment();
                    return;
                }

                next = new MediaTime(units[0].Time.Ticks + _pace);
            }

            Exception? refused = TryMux(units, next, out ReadOnlyMemory<byte> fragment, out CodecConfigurationChangedException? changed);
            if (changed is not null)
            {
                // The parameter sets changed at this group of pictures. Nothing was lost, so the old
                // segment ends where this group starts and the group opens the new one.
                CompleteSegment();
                _configuration = changed.NewConfiguration;
                _segmentStart = units[0].Time;
                refused = TryMux(units, next, out fragment, out changed) ?? changed;
            }

            if (refused is not null)
            {
                // What the writer will not take: a keyframe without parameter sets, a broken SPS, a frame that is no frame.
                accounted = true;
                Drop(units.Count);
                if (_groupDroppedLog.Passes(_lastTime, _logIntervalTicks, out long suppressed))
                {
                    RecorderLog.GroupDropped(_logger, CameraId, _streamName, units.Count, refused.Message, suppressed);
                }

                CompleteSegment();
                _awaitingKeyframe = true;
                return;
            }

            // Outside every catch for the writer's exceptions: what the store throws is the store's.
            try
            {
                Store(units, fragment);
                accounted = true;
            }
            catch (SegmentStoreException error)
            {
                accounted = true;
                Drop(units.Count);
                StorageFailed(error);
            }
        }
        finally
        {
            if (!accounted)
            {
                // Something that is neither a refused frame nor a storage failure is on its way out: a bug.
                // The frames are gone all the same, and the next keyframe starts over.
                Drop(units.Count);
                AbandonSegment();
            }
        }
    }

    /// <summary>
    /// Has the writer make the fragment. Returns what the writer refused the frames with, or null.
    /// A parameter-set change against a segment that already holds fragments is reported apart: it is not a refusal.
    /// </summary>
    private Exception? TryMux(
        List<AccessUnit> units,
        MediaTime? next,
        out ReadOnlyMemory<byte> fragment,
        out CodecConfigurationChangedException? changed)
    {
        fragment = default;
        changed = null;
        try
        {
            if (_writer is null)
            {
                CodecConfiguration configuration;
                try
                {
                    configuration = CodecConfiguration.FromAnnexB(_codec!.Value, units[0].Data);
                }
                catch (ArgumentException) when (_configuration is not null)
                {
                    // A keyframe without its parameter sets: the ones this session already showed still hold.
                    configuration = _configuration;
                }

                _configuration = configuration;
                _writer = new FragmentedMp4Writer(configuration, _maxSampleDuration);
                _fragmentsInSegment = 0;
            }

            fragment = _writer.WriteFragment(units, next);
            return null;
        }
        catch (CodecConfigurationChangedException error) when (_fragmentsInSegment > 0)
        {
            changed = error;
            return null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or CodecConfigurationChangedException)
        {
            return error;
        }
    }

    private void Store(List<AccessUnit> units, ReadOnlyMemory<byte> fragment)
    {
        long bytes = fragment.Length;
        if (_segment is null)
        {
            ReadOnlyMemory<byte> header = _writer!.CreateInitSegment();
            _segmentStartUtc = _segmentStart!.Value.ToUtc();
            _segment = _store.Begin(new SegmentId(CameraId, Stream, _segmentStartUtc), header);
            bytes += header.Length;
        }

        _segment.Append(fragment);
        _fragmentsInSegment++;
        Interlocked.Increment(ref _fragmentsWritten);
        Interlocked.Add(ref _framesWritten, units.Count);
        Interlocked.Add(ref _bytesWritten, bytes);
    }

    private void CompleteSegment()
    {
        ISegmentWriter? segment = _segment;
        int fragments = _fragmentsInSegment;
        _segment = null;
        _writer = null;
        _segmentStart = null;
        _fragmentsInSegment = 0;
        if (segment is null)
        {
            return;
        }

        try
        {
            segment.Complete();
            Interlocked.Increment(ref _segmentsCompleted);
            RecorderLog.SegmentCompleted(_logger, CameraId, _streamName, _segmentStartUtc, fragments);
        }
        catch (SegmentStoreException error)
        {
            StorageFailed(error);
        }
        finally
        {
            segment.Dispose();
        }
    }

    /// <summary>Gives up the open segment without completing it. What the store already has of it stays.</summary>
    private void AbandonSegment()
    {
        ISegmentWriter? segment = _segment;
        _segment = null;
        _writer = null;
        _segmentStart = null;
        _fragmentsInSegment = 0;
        _awaitingKeyframe = true;
        segment?.Dispose();
    }

    private void StorageFailed(SegmentStoreException error)
    {
        Interlocked.Increment(ref _storageFailures);
        AbandonSegment();

        // Limited on the stream's own time, so a disk that stays full does not fill the log as well.
        if (_storageFailureLog.Passes(_lastTime, _logIntervalTicks, out long suppressed))
        {
            RecorderLog.StorageFailed(_logger, error, CameraId, _streamName, error.Failure, suppressed);
        }
    }

    private void DropPending(int extraFrames, string reason)
    {
        int frames = _pending.Count + extraFrames;
        _pending = [];
        _pendingBytes = 0;
        Drop(frames);
        if (_groupDroppedLog.Passes(_lastTime, _logIntervalTicks, out long suppressed))
        {
            RecorderLog.GroupDropped(_logger, CameraId, _streamName, frames, reason, suppressed);
        }

        CompleteSegment();
        _awaitingKeyframe = true;
    }

    private void Drop(int frames) => Interlocked.Add(ref _framesDropped, frames);

    /// <summary>Lets one line through per interval of stream time and counts the ones it held back.</summary>
    private struct LogLimit
    {
        private MediaTime? _logged;
        private long _suppressed;

        public bool Passes(MediaTime? now, long intervalTicks, out long suppressed)
        {
            long ticks = (now ?? default).Ticks;
            if (_logged is { } logged && ticks >= logged.Ticks && ticks - logged.Ticks < intervalTicks)
            {
                _suppressed++;
                suppressed = 0;
                return false;
            }

            suppressed = _suppressed;
            _logged = new MediaTime(ticks);
            _suppressed = 0;
            return true;
        }
    }
}
