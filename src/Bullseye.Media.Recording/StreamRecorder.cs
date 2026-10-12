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
/// (<see cref="BeginSession"/>); parameter sets that differ from the segment's; a step between two
/// frames that is backward, zero, or forward beyond the tolerance (see
/// <see cref="StreamRecorderOptions.JumpTolerance"/>); and a step longer than
/// <see cref="StreamRecorderOptions.MaxSampleDuration"/>. A changed parameter set does not
/// interrupt the stream, so there the old segment runs exactly up to the new one. After any other
/// break, frames up to the next keyframe cannot be decoded from a new file and are dropped.
/// </para>
/// <para>
/// Dropped frames are counted, never hidden: frames before the first keyframe, frames after a
/// break, a group of pictures the writer refuses or that grows past
/// <see cref="StreamRecorderOptions.MaxGopBytes"/>, and a lone keyframe whose length nothing tells.
/// </para>
/// <para>
/// A storage failure costs the segment it happened on: it is logged at Error (at most one line per
/// <see cref="StreamRecorderOptions.FailureLogInterval"/> of stream time), the frames of that
/// segment that are not stored yet are dropped, and the next keyframe begins a fresh segment.
/// Only <see cref="SegmentStoreException"/> is treated so; anything else a store throws is a bug and is not caught.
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
    private readonly long _segmentTicks;
    private readonly long _maxSampleTicks;
    private readonly long _jumpToleranceTicks;
    private readonly long _jumpFactor;
    private readonly long _maxGopBytes;
    private readonly long _failureLogTicks;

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

    // The step before the newest one: what a jump is measured against.
    private long _previousStep;

    // The newest step that was not a break: how long a frame lasts when nothing else tells.
    private long _frameInterval;

    private MediaTime? _lastFailureLogged;
    private long _failuresNotLogged;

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
        _failureLogTicks = Ticks(options.FailureLogInterval);
    }

    public string CameraId { get; }

    public StreamRole Stream { get; }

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
    /// with what it has and the session's first keyframe starts a new one. Also the way to tell
    /// the recorder that frames were lost on their way to it.
    /// </summary>
    public void BeginSession(VideoCodec codec)
    {
        EndSegment();
        _codec = codec;
        _configuration = null;
        _lastTime = null;
        _previousStep = 0;
        _frameInterval = 0;
        _awaitingKeyframe = true;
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

        if (_lastTime is { } last)
        {
            NoteStep(unit.Time.Ticks - last.Ticks);
        }

        _lastTime = unit.Time;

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
    /// stream stops for good; a later session starts a new segment as after any break.
    /// </summary>
    public void Complete()
    {
        EndSegment();
        _lastTime = null;
        _awaitingKeyframe = true;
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
        else if (_previousStep > 0 && step > _jumpToleranceTicks && step > _jumpFactor * _previousStep)
        {
            reason = "time jumped forward";
        }

        if (reason is null)
        {
            _frameInterval = step;
        }
        else
        {
            if (_segmentStart is not null)
            {
                RecorderLog.Break(_logger, CameraId, _streamName, reason, step / 90.0);
            }

            EndSegment();
            _awaitingKeyframe = true;
        }

        if (step > 0)
        {
            // Also after a jump: a stream that slows down for good is cut once, not at every frame.
            _previousStep = step;
        }
    }

    /// <summary>Ends the segment at a break: the frames in hand are written without reaching across it.</summary>
    private void EndSegment()
    {
        WritePending(next: null);
        CompleteSegment();
    }

    /// <summary>Writes the frames in hand as one fragment. When this returns, none are in hand.</summary>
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

        if (next is null && units.Count == 1 && _fragmentsInSegment == 0)
        {
            // A keyframe on its own at the start of a segment: neither a following frame nor an earlier
            // one in the file tells how long it lasts. The stream's last ordinary step does, when there is one.
            if (_frameInterval <= 0)
            {
                Drop(units.Count);
                AbandonSegment();
                return;
            }

            next = new MediaTime(units[0].Time.Ticks + _frameInterval);
        }

        try
        {
            ReadOnlyMemory<byte> fragment;
            try
            {
                fragment = Mux(units, next);
            }
            catch (CodecConfigurationChangedException changed) when (_fragmentsInSegment > 0)
            {
                // The parameter sets changed at this group of pictures. Nothing was lost, so the old
                // segment ends where this group starts and the group opens the new one.
                CompleteSegment();
                _configuration = changed.NewConfiguration;
                _segmentStart = units[0].Time;
                fragment = Mux(units, next);
            }

            Store(units, fragment);
        }
        catch (SegmentStoreException error)
        {
            Drop(units.Count);
            StorageFailed(error);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or CodecConfigurationChangedException)
        {
            // What the writer will not take: a keyframe without parameter sets, a broken SPS, a frame that is no frame.
            Drop(units.Count);
            RecorderLog.GroupDropped(_logger, CameraId, _streamName, units.Count, error.Message);
            CompleteSegment();
            _awaitingKeyframe = true;
        }
    }

    private ReadOnlyMemory<byte> Mux(List<AccessUnit> units, MediaTime? next)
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

        return _writer.WriteFragment(units, next);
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
        if (_segment is { } segment)
        {
            _segment = null;
            try
            {
                segment.Complete();
                Interlocked.Increment(ref _segmentsCompleted);
                RecorderLog.SegmentCompleted(_logger, CameraId, _streamName, _segmentStartUtc, _fragmentsInSegment);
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

        _writer = null;
        _segmentStart = null;
        _fragmentsInSegment = 0;
    }

    /// <summary>Gives up the open segment without completing it. What the store already has of it stays.</summary>
    private void AbandonSegment()
    {
        _segment?.Dispose();
        _segment = null;
        _writer = null;
        _segmentStart = null;
        _fragmentsInSegment = 0;
        _awaitingKeyframe = true;
    }

    private void StorageFailed(SegmentStoreException error)
    {
        Interlocked.Increment(ref _storageFailures);
        AbandonSegment();

        // Rate-limited on the stream's own time, so a disk that stays full does not fill the log as well.
        MediaTime now = _lastTime ?? default;
        if (_lastFailureLogged is { } logged && now.Ticks >= logged.Ticks && now.Ticks - logged.Ticks < _failureLogTicks)
        {
            _failuresNotLogged++;
            return;
        }

        RecorderLog.StorageFailed(_logger, error, CameraId, _streamName, error.Failure, _failuresNotLogged);
        _lastFailureLogged = now;
        _failuresNotLogged = 0;
    }

    private void DropPending(int extraFrames, string reason)
    {
        int frames = _pending.Count + extraFrames;
        _pending = [];
        _pendingBytes = 0;
        Drop(frames);
        RecorderLog.GroupDropped(_logger, CameraId, _streamName, frames, reason);
        CompleteSegment();
        _awaitingKeyframe = true;
    }

    private void Drop(int frames) => Interlocked.Add(ref _framesDropped, frames);
}
