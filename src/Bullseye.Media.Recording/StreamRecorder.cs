using System.Globalization;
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
/// Jumps: a forward step is a jump when it is longer than the larger of
/// <see cref="StreamRecorderOptions.JumpTolerance"/> (5 s) and
/// <see cref="StreamRecorderOptions.JumpGopFactor"/> (2.5) times the measured group of pictures, at most
/// <see cref="StreamRecorderOptions.JumpGopCap"/> (10 s), and also longer than
/// <see cref="StreamRecorderOptions.JumpFactor"/> times the stream's pace. Shorter pauses are the stream's own (a smart
/// codec sends nothing for a few seconds of a still picture): the segment goes on and the frame before the pause lasts across it.
/// The pace is the step
/// between frames that the stream has shown twice in a row: one long step never becomes the pace,
/// so it is cut, and so is the next one however long; only when a step repeats is it taken as the
/// stream's new pace, after which a stream that has slowed down for good is no longer cut. The pace
/// outlives sessions and lost frames, so the first step after a reconnect is judged like any other.
/// Only before the recorder has seen any step at all is there no pace: that one step is accepted up
/// to the maximum sample duration, because a camera may really send one frame every 16 s, and it
/// stands in as the pace until two steps agree.
/// </para>
/// <para>
/// Gaps: a pause that is no break, and lasts at least <see cref="StreamRecorderOptions.GapThreshold"/> (1 s) or twice the
/// stream's frame interval when that is more, is told to the index as a <see cref="DropCause.Stall"/> from where the last
/// frame ends to the next frame (at most <see cref="StreamRecorderOptions.MaxGapsPerSegment"/> per segment; past that the two nearest are merged;
/// a pause that is the stream's own routine, as a smart codec's, is no stall). The file is not touched: it holds the pause as one long frame. Coverage cuts the gap out of this
/// stream's ranges only, so playback can fill the hole from the other stream. Record the truth, adapt when showing it.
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
/// Audio (D3, D9): a segment that opens while <see cref="RecordAudio"/> is on and the session has audio
/// (<see cref="BeginAudio"/>) gets a second track, the camera's audio in the camera's codec. Its fragments
/// (<see cref="SegmentAudioMux"/>) are appended between the video's, each just before the video fragment that follows
/// it in time, and the segment's last ones after its last video fragment. Holes are filled with silent frames before
/// they are written. The video fragments are the same bytes either way; with the flag off, or no audio, a segment is
/// byte for byte what it was before audio could be recorded. Audio never costs video: a frame or a fragment the audio
/// writer refuses is dropped and counted (<see cref="AudioCounters"/>), and the video goes on. A change of the flag
/// applies from the next segment.
/// </para>
/// <para>
/// Reports: with a <see cref="SegmentEvents"/> the recorder says what it did to the store (segment opened, grown,
/// closed; footage dropped), after the store step it speaks of is done. Delivery is behind the recording, on a
/// pool thread, and a receiver that throws or blocks cannot change a byte of what is recorded: see <see cref="SegmentEvents"/>.
/// </para>
/// <para>
/// Threading: every method is called from one thread at a time. <see cref="Counters"/> may be read from any thread,
/// and <see cref="SegmentLength"/> may be set from any thread.
/// </para>
/// </summary>
public sealed class StreamRecorder
{
    private readonly ISegmentStore _store;
    private readonly ILogger _logger;
    private readonly string _streamName;
    private readonly TimeSpan _maxSampleDuration;
    private long _segmentTicks;
    private readonly SegmentReporter? _report;
    private readonly long _maxSampleTicks;
    private readonly long _jumpToleranceTicks;
    private readonly long _jumpFactor;
    private readonly double _jumpGopFactor;
    private readonly long _jumpGopCapTicks;
    private readonly long _maxGopBytes;
    private readonly long _logIntervalTicks;
    private readonly long _gapThresholdTicks;
    private readonly int _maxGaps;

    // The gaps of the open segment, not told yet (stream ticks): told when the segment ends, at most _maxGaps of them.
    private readonly List<PendingGap> _gaps = [];

    // The long pauses (at least the gap threshold) seen in the last two minutes, marked or not, to tell a stream's
    // routine pauses from a stall.
    private readonly List<LongStep> _longSteps = [];

    private sealed class PendingGap(long start, long end)
    {
        public long Start { get; } = start;

        public long End { get; set; } = end;
    }

    private sealed class LongStep(long at, long length, bool routine)
    {
        public long At { get; } = at;

        public long Length { get; } = length;

        /// <summary>Another long pause lay within the 15 s before this one ended.</summary>
        public bool Routine { get; } = routine;
    }

    private const long RoutineWindowTicks = 120L * MediaTime.ClockRate;
    private const long RoutineNearTicks = 15L * MediaTime.ClockRate;

    private List<AccessUnit> _pending = [];
    private long _pendingBytes;
    private VideoCodec? _codec;
    private CodecConfiguration? _configuration;
    private FragmentedMp4Writer? _writer;
    private ISegmentWriter? _segment;
    private MediaTime? _segmentStart;
    private DateTimeOffset _segmentStartUtc;
    private SegmentId _segmentId;
    private MediaTime _segmentOrigin;
    private long _segmentBytes;
    private int _fragmentsInSegment;
    private bool _awaitingKeyframe = true;

    private MediaTime? _lastTime;

    // The stream's pace: the step between frames it has shown twice in a row. 0 before the first step ever.
    private long _pace;

    // The newest step, jump or not: when the next one is like it, that is the pace.
    private long _lastStep;

    // The measured group of pictures: the time between the last two keyframes with no break between them. 0 until two are seen.
    private long _gop;
    private MediaTime? _lastKeyframe;

    // Keyframe groups in a row the writer refused because their parameter sets do not parse as the session's codec, and when a new session was last asked for.
    private int _codecRefusals;
    private long _lastRestartAskedAt;
    private bool _restartEverAsked;
    private readonly int _restartAfter;
    private readonly TimeSpan _restartCooldown;
    private readonly TimeProvider _time;

    private LogLimit _storageFailureLog;
    private LogLimit _groupDroppedLog;
    private LogLimit _audioDroppedLog;

    // Audio: the flag (read when a segment opens), the session's format, the frames held before a segment with audio
    // opens, and the open segment's audio track.
    private int _recordAudio;
    private int _audioSegmentOpen;
    private AudioFormat? _audioFormat;
    private string? _audioRefusedFormat;
    private List<AudioUnit> _audioWaiting = [];
    private SegmentAudioMux? _mux;
    private readonly List<AudioFragmentPlace> _audioPlaces = [];
    private SegmentAudioInfo? _audioInfo;
    private long _lastFragmentOffset;
    private long _lastFragmentTicks;
    private long _audioFramesWritten;
    private long _audioFramesFilled;
    private long _audioFramesDropped;

    // The span the last segment with audio covered, from its start to where its audio was written: a frame of it that arrives
    // after that segment ended is the camera's audio lost, and counted as dropped (D5).
    private long _lateFrom;
    private long _lateBefore;

    private long _segmentsCompleted;
    private long _fragmentsWritten;
    private long _framesWritten;
    private long _framesDropped;
    private long _storageFailures;
    private long _bytesWritten;

    // A stretch of frames that reached the recorder and were lost to it, not reported yet: its first frame and its last so far.
    private MediaTime? _dropFrom;
    private MediaTime _dropLast;
    private DropCause _dropCause;
    private long _dropToldUpTo;

    public StreamRecorder(string cameraId, StreamRole stream, ISegmentStore store, StreamRecorderOptions options, ILogger logger, SegmentEvents? events = null)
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
        ArgumentOutOfRangeException.ThrowIfLessThan(options.JumpGopFactor, 1.0, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.JumpGopCap, TimeSpan.Zero, nameof(options));
        if (!double.IsFinite(options.JumpGopFactor))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.JumpGopFactor, "JumpGopFactor must be finite.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxGopBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.FailureLogInterval, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.GapThreshold, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxGapsPerSegment, 1, nameof(options));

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
        _jumpGopFactor = options.JumpGopFactor;
        _jumpGopCapTicks = Ticks(options.JumpGopCap);
        _maxGopBytes = options.MaxGopBytes;
        _logIntervalTicks = Ticks(options.FailureLogInterval);
        _gapThresholdTicks = Ticks(options.GapThreshold);
        _maxGaps = options.MaxGapsPerSegment;
        _restartAfter = Math.Max(1, options.RestartAfterRefusedGroups);
        _restartCooldown = options.RestartCooldown;
        _time = options.Time;
        _report = events is null ? null : new SegmentReporter(events, logger, cameraId, stream);
    }

    /// <summary>
    /// Called, from the thread that feeds the recorder, when the camera evidently sends another codec than the session was
    /// started with: the parameter sets of consecutive keyframe groups do not parse as the session's codec. The caller has the
    /// ingest connect again (a new session reads the codec again); at most once per <see cref="StreamRecorderOptions.RestartCooldown"/>.
    /// </summary>
    public Action? SessionRestartWanted { get; set; }

    public string CameraId { get; }

    public StreamRole Stream { get; }

    /// <summary>
    /// A new segment starts at the first keyframe at or after this long into the current one. It may be
    /// changed while recording, from any thread; the change applies from the next keyframe on.
    /// </summary>
    public TimeSpan SegmentLength
    {
        get
        {
            long ticks = Volatile.Read(ref _segmentTicks);
            return TimeSpan.FromTicks(ticks >= long.MaxValue / 1000 ? long.MaxValue : ticks * 1000 / 9);
        }

        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            Volatile.Write(ref _segmentTicks, Ticks(value));
        }
    }

    /// <summary>
    /// Whether a segment that opens from now on records the session's audio (<c>recording.audio</c>). May be set from any
    /// thread; the segment open now keeps what it opened with.
    /// </summary>
    public bool RecordAudio
    {
        get => Volatile.Read(ref _recordAudio) != 0;
        set => Volatile.Write(ref _recordAudio, value ? 1 : 0);
    }

    /// <summary>True while audio frames are of use: <see cref="RecordAudio"/> is on, or the open segment has an audio track. May be read from any thread.</summary>
    public bool WantsAudio => RecordAudio || Volatile.Read(ref _audioSegmentOpen) != 0;

    /// <summary>True while the segment being written has an audio track: what <c>recording.audio</c> does now. May be read from any thread.</summary>
    public bool RecordsAudio => Volatile.Read(ref _audioSegmentOpen) != 0;

    /// <summary>What the recorder did with audio. May be read from any thread.</summary>
    public AudioRecorderCounters AudioCounters => new(
        Volatile.Read(ref _audioFramesWritten),
        Volatile.Read(ref _audioFramesFilled),
        Volatile.Read(ref _audioFramesDropped));

    /// <summary>
    /// The audio of the session that began (<see cref="BeginSession"/>), or null for none. Frames held for the session
    /// before are let go. A segment opens with an audio track only when there is a format and <see cref="RecordAudio"/> is on.
    /// </summary>
    public void BeginAudio(AudioFormat? format)
    {
        _audioFormat = format;
        _audioWaiting.Clear();

        // A new session's timeline: the last segment's span says nothing of its frames.
        _lateFrom = 0;
        _lateBefore = 0;
    }

    /// <summary>
    /// Takes the session's next audio frame, in the order received. It is held until the video passes it; a frame no segment
    /// will take (with no audio session, or audio not recorded) is let go.
    /// </summary>
    public void AppendAudio(AudioUnit unit)
    {
        ArgumentNullException.ThrowIfNull(unit);
        if (_audioFormat is null || unit.Samples <= 0)
        {
            return;
        }

        if (_mux is { } mux)
        {
            int lost = mux.Add(unit);
            if (lost > 0)
            {
                AudioDropped(lost);
            }

            return;
        }

        if (unit.Time.Ticks >= _lateFrom && unit.Time.Ticks < _lateBefore)
        {
            AudioDropped(1);
            return;
        }

        if (!RecordAudio)
        {
            return;
        }

        // Held for the segment that opens next; the oldest go first, and they were before that segment anyway.
        if (_audioWaiting.Count >= SegmentAudioMux.MaxPending)
        {
            _audioWaiting.RemoveAt(0);
        }

        _audioWaiting.Add(unit);
    }

    /// <summary>
    /// A task that completes when every report made so far has been handed to the <see cref="SegmentEvents"/>
    /// (or threw there). Completed at once when there are no events. Reporting runs behind the recording, so
    /// a host that stops waits for this, with its own time limit, before it closes the index. Never needed
    /// for the recording itself.
    /// </summary>
    public Task ReportsDelivered() => _report?.Delivered() ?? Task.CompletedTask;

    /// <summary>
    /// True once a report other than a growth was left out because the receiver stayed too far behind: what it
    /// knows of the segments cannot be trusted until it is reconciled with the files. Stays true until
    /// <see cref="TakeReportsLost"/>. Always false without events.
    /// </summary>
    public bool ReportsLost => _report?.ReportsLost ?? false;

    /// <summary>Says whether <see cref="ReportsLost"/> was true, and clears it; the host reconciles when this returns true.</summary>
    public bool TakeReportsLost() => _report?.TakeReportsLost() ?? false;

    private StallMark? _lastStall;

    /// <summary>The last stall marked as a gap (it is kept even when the gap was merged into another); null when there has been none. May be read from any thread.</summary>
    public StallMark? LastStall => Volatile.Read(ref _lastStall);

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
            _lastKeyframe = null;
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
            _lastKeyframe = null;
            _awaitingKeyframe = true;
        }
    }

    /// <summary>
    /// Tells the recorder that the frames of the session from <paramref name="first"/> to <paramref name="last"/>
    /// were dropped on their way here for <paramref name="cause"/> (the host's write queue had no room for them):
    /// as <see cref="FramesLost()"/>, and the stretch is reported as dropped (<see cref="SegmentEvents.Dropped"/>),
    /// from <paramref name="first"/> to where the next stored footage begins, or one frame past its last frame when
    /// a break or <see cref="Complete"/> comes first. Told again with the same cause while the recorder still waits
    /// for its keyframe, it is the same stretch, now reaching to the later <paramref name="last"/>: the host may say
    /// so while the drop lasts, so that a long one is told once a minute of stream time. The frames are not counted
    /// in <see cref="Counters"/>: whoever dropped them counts them.
    /// </summary>
    public void FramesLost(MediaTime first, MediaTime last, DropCause cause)
    {
        bool sameStretch = _dropFrom is not null && _dropCause == cause && _awaitingKeyframe && _pending.Count == 0 && _segment is null;
        if (!sameStretch)
        {
            FramesLost();
        }

        if (_codec is null)
        {
            // Before any session nothing was lost of one.
            return;
        }

        if (_dropFrom is null)
        {
            _dropFrom = first;
            _dropCause = cause;
            _dropToldUpTo = first.Ticks;
            _dropLast = first;
        }

        if (last.Ticks > _dropLast.Ticks)
        {
            _dropLast = last;
        }

        TellOpenDrop();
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
            NoteStep(last, unit.Time.Ticks - last.Ticks);
        }

        if (unit.IsKeyframe)
        {
            if (_lastKeyframe is { } previousKey && unit.Time.Ticks > previousKey.Ticks)
            {
                _gop = unit.Time.Ticks - previousKey.Ticks;
            }

            _lastKeyframe = unit.Time;

            // The group of pictures before this keyframe is whole now; its last frame lasts until here.
            WritePending(unit.Time);
            if (_segmentStart is { } start && unit.Time.Ticks - start.Ticks >= Volatile.Read(ref _segmentTicks))
            {
                CompleteSegment();
            }

            _segmentStart ??= unit.Time;
            _awaitingKeyframe = false;
        }
        else if (_awaitingKeyframe)
        {
            Interlocked.Increment(ref _framesDropped);
            if (_dropFrom is not null)
            {
                // Still the stretch that a storage failure or a refused group began.
                _dropLast = unit.Time;
                TellOpenDrop();
            }

            return;
        }

        if (_pendingBytes + unit.Data.Length > _maxGopBytes)
        {
            DropPending(unit.Time, $"the group of pictures passed {_maxGopBytes} bytes without a keyframe");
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
            _lastKeyframe = null;
            _awaitingKeyframe = true;
        }
    }

    private const long OpenDropTellTicks = 60L * MediaTime.ClockRate;

    private static long Ticks(TimeSpan span) => span.Ticks >= long.MaxValue / 9 ? long.MaxValue : span.Ticks * 9 / 1000;

    /// <summary>Looks at the step from the frame before to this one, and ends the segment when the step is a break.</summary>
    private void NoteStep(MediaTime before, long step)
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
        else if (_pace > 0 && step > JumpThreshold() && step > _jumpFactor * _pace)
        {
            reason = "time jumped forward";
        }

        if (reason is not null)
        {
            // Keyframes on either side of a break are not one group of pictures.
            _lastKeyframe = null;

            if (_segmentStart is not null)
            {
                RecorderLog.Break(_logger, CameraId, _streamName, reason, step / 90.0);
            }

            // Still with the pace from before this step: a lone keyframe ended here lasts one ordinary frame.
            EndSegment();
            _awaitingKeyframe = true;
        }

        // Judged against the pace the stream has shown: with no pace yet (the first step of a recorder) a step proves nothing.
        if (reason is null && _gapThresholdTicks > 0 && _pace > 0 && _segmentStart is not null && !_awaitingKeyframe && step >= Math.Max(_gapThresholdTicks, 2 * _pace))
        {
            NoteLongStep(before.Ticks + Math.Min(_pace, step), before.Ticks + step, step);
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

    /// <summary>
    /// A pause that is no break and lasts at least the gap threshold (and twice the frame interval): the stream said nothing
    /// from <paramref name="start"/> to <paramref name="end"/> (stream ticks) and then went on in the same segment. It is
    /// judged once, when it ends, against the stream's own past, and never revisited. It is a stall, and a gap in this
    /// stream's coverage, unless it is routine for the stream: a pause is routine when another long pause ended within the 15 s
    /// before it, and it is no stall when it is not longer than 1.5 times the longest routine pause of the last two minutes
    /// (the pauses of a smart codec's bursts). The file is untouched either way. Gaps are told when the segment ends, at most
    /// <see cref="StreamRecorderOptions.MaxGapsPerSegment"/> of them: past that the two nearest are merged.
    /// <para>
    /// Trade-offs, accepted: a pause with no long pause before it is marked, so a bursty stream's first pause after the start
    /// or after more than two minutes of quiet is marked; two real stalls of about 1.2 s within 15 s of each other count as
    /// routine, so the second is not marked; and on a bursty stream whose pauses run from 2 s to 3.6 s, a 3.6 s pause after
    /// 2 s pauses may be marked.
    /// </para>
    /// </summary>
    private void NoteLongStep(long start, long end, long step)
    {
        if (_report is null || end <= start)
        {
            return;
        }

        _longSteps.RemoveAll(each => each.At > end || each.At < end - RoutineWindowTicks);
        bool routine = _longSteps.Any(each => end - each.At <= RoutineNearTicks);
        long routineMax = _longSteps.Where(each => each.Routine).Select(each => each.Length).DefaultIfEmpty(0).Max();
        if (routine)
        {
            // The pauses just before it are the stream's own, whether they were judged routine themselves yet.
            routineMax = Math.Max(routineMax, _longSteps.Where(each => end - each.At <= RoutineNearTicks).Max(each => each.Length));
        }

        if (!routine || step > routineMax + (routineMax / 2))
        {
            _gaps.Add(new PendingGap(start, end));
            Volatile.Write(ref _lastStall, new StallMark(new MediaTime(start).ToUtc(), TimeSpan.FromTicks((end - start) * TimeSpan.TicksPerSecond / MediaTime.ClockRate)));
            if (_gaps.Count > _maxGaps)
            {
                MergeNearestGaps();
            }
        }

        _longSteps.Add(new LongStep(end, step, routine));
    }

    /// <summary>Merges the two gaps of the segment that lie nearest to each other: the footage between them counts as gap, and nothing else does.</summary>
    private void MergeNearestGaps()
    {
        int nearest = 0;
        for (int i = 1; i + 1 < _gaps.Count; i++)
        {
            if (_gaps[i + 1].Start - _gaps[i].End < _gaps[nearest + 1].Start - _gaps[nearest].End)
            {
                nearest = i;
            }
        }

        _gaps[nearest].End = _gaps[nearest + 1].End;
        _gaps.RemoveAt(nearest + 1);
    }

    /// <summary>Tells the gaps of the segment that ends, and forgets them.</summary>
    private void FlushGaps()
    {
        List<PendingGap> told = [.. _gaps];
        _gaps.Clear();
        if (_report is null)
        {
            return;
        }

        foreach (PendingGap gap in told)
        {
            DateTimeOffset from = FileName(new SegmentId(CameraId, Stream, new MediaTime(gap.Start).ToUtc())).StartUtc;
            DateTimeOffset to = FileName(new SegmentId(CameraId, Stream, new MediaTime(gap.End).ToUtc())).StartUtc;
            if (to > from)
            {
                _report.Dropped(new DropRange(CameraId, Stream, from, to, DropCause.Stall));
            }
        }
    }

    /// <summary>
    /// The longest forward step that is a pause in the stream and not a break: the larger of the tolerance and
    /// <see cref="StreamRecorderOptions.JumpGopFactor"/> times the group of pictures measured so far. A camera with a
    /// smart codec sends nothing while nothing moves, up to about a group of pictures, and then goes on.
    /// </summary>
    private long JumpThreshold()
    {
        double byGop = _gop * _jumpGopFactor;
        long gopTicks = byGop >= _jumpGopCapTicks ? _jumpGopCapTicks : (long)byGop;
        return Math.Max(_jumpToleranceTicks, gopTicks);
    }

    /// <summary>Ends the segment at a break: the frames in hand are written without reaching across it.</summary>
    private void EndSegment()
    {
        try
        {
            WritePending(next: null);
            CompleteSegment();
        }
        finally
        {
            // Nothing was stored after the lost frames: the stretch ends where the last of them did.
            FlushDrop(storedAt: null);
        }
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
                    Drop(units, DropReason.NoLength);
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
                Drop(units, DropReason.WriterRefused);
                if (_groupDroppedLog.Passes(_lastTime, _logIntervalTicks, out long suppressed))
                {
                    RecorderLog.GroupDropped(_logger, CameraId, _streamName, units.Count, refused.Message, suppressed);
                }

                CompleteSegment();
                _awaitingKeyframe = true;
                CodecRefused(units);
                return;
            }

            _codecRefusals = 0;

            // Outside every catch for the writer's exceptions: what the store throws is the store's.
            try
            {
                Store(units, fragment);
                accounted = true;
            }
            catch (SegmentStoreException error)
            {
                accounted = true;
                Drop(units, DropReason.StoreFailed);
                StorageFailed(error);
            }
        }
        finally
        {
            if (!accounted)
            {
                // Something that is neither a refused frame nor a storage failure is on its way out: a bug.
                // The frames are gone all the same, and the next keyframe starts over.
                Drop(units, DropReason.Unexpected);
                AbandonSegment();
            }
        }
    }

    /// <summary>
    /// A keyframe group was refused. When its parameter sets do not parse as the session's codec but do as the
    /// other one, the camera has changed its codec under the session; after a few groups in a row a new session is asked for.
    /// </summary>
    private void CodecRefused(List<AccessUnit> units)
    {
        if (units.Count == 0 || !units[0].IsKeyframe || !SaysAnotherCodec(units[0].Data))
        {
            // A refusal for any other reason breaks the run: "in a row" means in a row.
            _codecRefusals = 0;
            return;
        }

        if (++_codecRefusals < _restartAfter || SessionRestartWanted is not { } ask)
        {
            return;
        }

        long now = _time.GetTimestamp();
        if (_restartEverAsked && _time.GetElapsedTime(_lastRestartAskedAt, now) < _restartCooldown)
        {
            return;
        }

        _restartEverAsked = true;
        _lastRestartAskedAt = now;
        RecorderLog.SessionRestartAsked(_logger, CameraId, _streamName, _codecRefusals);
        _codecRefusals = 0;
        ask();
    }

    /// <summary>True when the parameter sets in <paramref name="data"/> parse as the codec the session is not.</summary>
    private bool SaysAnotherCodec(ReadOnlyMemory<byte> data)
    {
        if (_codec is not { } codec)
        {
            return false;
        }

        try
        {
            _ = CodecConfiguration.FromAnnexB(codec == VideoCodec.H264 ? VideoCodec.H265 : VideoCodec.H264, data);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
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
                catch (ArgumentException) when (_configuration is not null && !SaysAnotherCodec(units[0].Data))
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
            SegmentAudioMux? mux = OpenAudio(units[0].Time);
            ReadOnlyMemory<byte> header = mux is null ? _writer!.CreateInitSegment() : MuxedInitSegment.Create(_writer!.Configuration, mux.Configuration);
            _segmentStartUtc = _segmentStart!.Value.ToUtc();
            _segmentId = FileName(new SegmentId(CameraId, Stream, _segmentStartUtc));
            _segment = _store.Begin(_segmentId, header);

            // Begin returned: the header is in the file and the file has its name. Only now is the segment real.
            _segmentOrigin = units[0].Time;
            _segmentBytes = header.Length;
            bytes += header.Length;
            _report?.Opened(_segmentId, header.Length);
            StartAudio(mux);
        }

        // The audio before this fragment comes first in the file (D3). The first fragment of a segment has none before it.
        AppendAudioBefore(units[0].Time);

        long offset = _segmentBytes;
        _segment.Append(fragment);

        // Append returned: the fragment is the store's.
        _segmentBytes += fragment.Length;
        _fragmentsInSegment++;
        _lastFragmentOffset = offset;
        _lastFragmentTicks = units[0].Time.Ticks - _segmentOrigin.Ticks;
        Interlocked.Increment(ref _fragmentsWritten);
        Interlocked.Add(ref _framesWritten, units.Count);
        Interlocked.Add(ref _bytesWritten, bytes);
        _report?.Grown(_segmentId, new SegmentGrowth(
            _segmentBytes,
            _writer!.End!.Value.Ticks - _segmentOrigin.Ticks,
            offset,
            _lastFragmentTicks,
            _fragmentsInSegment - 1)
        { Audio = _audioInfo });
        FlushDrop(storedAt: units[0].Time);
    }

    /// <summary>
    /// The audio track of a segment about to open at <paramref name="origin"/>: null when audio is not recorded, the session
    /// has none, or its format cannot be written (said once per format, and the segment is recorded without it).
    /// </summary>
    private SegmentAudioMux? OpenAudio(MediaTime origin)
    {
        if (!RecordAudio || _audioFormat is not { } format)
        {
            return null;
        }

        try
        {
            return new SegmentAudioMux(format, origin);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            string said = string.Create(CultureInfo.InvariantCulture, $"{format.Codec}/{format.SampleRate}/{format.Channels}");
            if (!string.Equals(_audioRefusedFormat, said, StringComparison.Ordinal))
            {
                _audioRefusedFormat = said;
                RecorderLog.AudioNotRecordable(_logger, CameraId, _streamName, format.Codec, error.Message);
            }

            return null;
        }
    }

    /// <summary>The segment opened with an audio track: the frames held since its first video frame are its first audio.</summary>
    private void StartAudio(SegmentAudioMux? mux)
    {
        if (mux is null)
        {
            // A segment without audio: what was held was before it, and of use to no segment.
            _audioWaiting.Clear();
            return;
        }

        _mux = mux;
        _audioPlaces.Clear();
        _audioInfo = null;
        Volatile.Write(ref _audioSegmentOpen, 1);
        foreach (AudioUnit unit in _audioWaiting)
        {
            // Frames before the segment belong to no segment: what came before was written without audio, or is a gap.
            if (unit.Time.Ticks >= _segmentOrigin.Ticks)
            {
                mux.Add(unit);
            }
        }

        _audioWaiting = [];
    }

    /// <summary>
    /// Appends the audio fragments of every frame held that starts before <paramref name="until"/>, holes filled. True when
    /// any was appended. A store failure is the segment's, as for video; anything the audio writer refuses costs audio only.
    /// </summary>
    private bool AppendAudioBefore(MediaTime until)
    {
        if (_mux is not { } mux || _segment is not { } segment)
        {
            return false;
        }

        long filledBefore = mux.FramesFilled;
        IReadOnlyList<MuxedAudioFragment> fragments;
        int dropped;
        try
        {
            fragments = mux.Take(until, out dropped);
        }
#pragma warning disable CA1031 // Audio never costs video: any fault of the audio code costs the segment's audio, and nothing else.
        catch (Exception error) when (error is not SegmentStoreException)
#pragma warning restore CA1031
        {
            if (!GiveUpAudio(mux, error))
            {
                return false;
            }

            // The rest of the segment is silence, from where the last fragment written ended up to this video fragment.
            try
            {
                fragments = mux.Take(until, out dropped);
            }
#pragma warning disable CA1031 // As above: even the silence failing costs the audio, and nothing else.
            catch (Exception again) when (again is not SegmentStoreException)
#pragma warning restore CA1031
            {
                GiveUpAudio(mux, again);
                return false;
            }
        }

        if (dropped > 0)
        {
            AudioDropped(dropped);
        }

        foreach (MuxedAudioFragment audio in fragments)
        {
            long offset = _segmentBytes;
            segment.Append(audio.Bytes);
            _segmentBytes += audio.Bytes.Length;
            Interlocked.Add(ref _bytesWritten, audio.Bytes.Length);
            Interlocked.Add(ref _audioFramesWritten, audio.Frames);
            _audioPlaces.Add(new AudioFragmentPlace(offset, audio.Bytes.Length, Milliseconds(audio.StartTicks), Milliseconds(audio.DurationTicks)));
        }

        Interlocked.Add(ref _audioFramesFilled, mux.FramesFilled - filledBefore);
        if (fragments.Count == 0 && _audioInfo is not null)
        {
            return false;
        }

        _audioInfo = new SegmentAudioInfo(
            mux.Format,
            [.. _audioPlaces],
            [.. mux.Filled.Select(span => (Milliseconds(span.Start), Milliseconds(span.Duration)))],
            null);
        return fragments.Count > 0;
    }

    /// <summary>
    /// The segment ends: its last audio, up to where its video ends, is appended and reported, and the frames held past
    /// that wait for the next segment. A store failure here abandons the segment, as one on its video would.
    /// </summary>
    private void FinishAudio()
    {
        if (_mux is null)
        {
            ReleaseAudio();
            return;
        }

        try
        {
            if (_segment is not null && _writer?.End is { } end && AppendAudioBefore(end))
            {
                _report?.Grown(_segmentId, new SegmentGrowth(
                    _segmentBytes,
                    end.Ticks - _segmentOrigin.Ticks,
                    _lastFragmentOffset,
                    _lastFragmentTicks,
                    Math.Max(0, _fragmentsInSegment - 1))
                { Audio = _audioInfo, AudioOnly = true });
            }
        }
        catch (SegmentStoreException error)
        {
            StorageFailed(error);
        }
        finally
        {
            ReleaseAudio();
        }
    }

    /// <summary>The segment's audio track is done with; frames held past it wait for the next segment.</summary>
    private void ReleaseAudio()
    {
        _audioPlaces.Clear();
        _audioInfo = null;
        Volatile.Write(ref _audioSegmentOpen, 0);
        if (_mux is not { } mux)
        {
            return;
        }

        _mux = null;
        _lateFrom = _segmentOrigin.Ticks;
        _lateBefore = mux.WrittenTo;
        _audioWaiting = mux.Release();
    }

    /// <summary>
    /// The audio code failed in a way nobody foresaw: the segment goes on with its video, and with the audio fragments
    /// already written, and records no more of the camera's audio. Its track is filled with silence to the end, in step with
    /// each video fragment, so the pass view has no hole (D9); the next segment records audio again. The frames it held
    /// are counted as dropped, and it is said once. True while the silence goes on; false when the silence failed too, and
    /// the segment's track simply ends.
    /// </summary>
    private bool GiveUpAudio(SegmentAudioMux mux, Exception error)
    {
        if (mux.SilenceOnly)
        {
            _mux = null;
            AudioDropped(Math.Max(1, mux.Release().Count));
            RecorderLog.AudioSilenceFailed(_logger, error, CameraId, _streamName, _segmentStartUtc);
            return false;
        }

        int held = mux.FillOnly();
        AudioDropped(Math.Max(1, held));
        RecorderLog.AudioFailed(_logger, error, CameraId, _streamName, _segmentStartUtc);
        return true;
    }

    private void AudioDropped(int frames)
    {
        Interlocked.Add(ref _audioFramesDropped, frames);
        if (_audioDroppedLog.Passes(_lastTime, _logIntervalTicks, out long suppressed))
        {
            RecorderLog.AudioDropped(_logger, CameraId, _streamName, frames, suppressed);
        }
    }

    private static int Milliseconds(long ticks) => (int)Math.Clamp(ticks / (MediaTime.ClockRate / 1000), 0, int.MaxValue);

    /// <summary>The id as the store names the file: to the millisecond.</summary>
    private static SegmentId FileName(SegmentId id) =>
        id with { StartUtc = DateTimeOffset.FromUnixTimeMilliseconds(id.StartUtc.ToUnixTimeMilliseconds()) };

    private void CompleteSegment()
    {
        FinishAudio();
        FlushGaps();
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

        bool completed = false;
        try
        {
            segment.Complete();
            completed = true;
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
            _report?.Closed(_segmentId, completed);
        }
    }

    /// <summary>Gives up the open segment without completing it. What the store already has of it stays.</summary>
    private void AbandonSegment()
    {
        ReleaseAudio();
        FlushGaps();
        ISegmentWriter? segment = _segment;
        _segment = null;
        _writer = null;
        _segmentStart = null;
        _fragmentsInSegment = 0;
        _awaitingKeyframe = true;
        if (segment is not null)
        {
            segment.Dispose();
            _report?.Closed(_segmentId, false);
        }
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

    private void DropPending(MediaTime frameInHand, string reason)
    {
        int frames = _pending.Count + 1;
        MediaTime first = _pending.Count > 0 ? _pending[0].Time : frameInHand;
        _pending = [];
        _pendingBytes = 0;

        // The keyframe that began this group is not the start of a measurable group of pictures.
        _lastKeyframe = null;
        Drop(frames, first, frameInHand, DropCause.GroupOversize);
        if (_groupDroppedLog.Passes(_lastTime, _logIntervalTicks, out long suppressed))
        {
            RecorderLog.GroupDropped(_logger, CameraId, _streamName, frames, reason, suppressed);
        }

        CompleteSegment();
        _awaitingKeyframe = true;
    }

    /// <summary>Why the recorder lost frames it had, in its own terms.</summary>
    private enum DropReason
    {
        /// <summary>A keyframe on its own at the start of a segment, and no pace to say how long it lasts.</summary>
        NoLength,

        /// <summary>The MP4 writer refused the group.</summary>
        WriterRefused,

        /// <summary>The store threw a <see cref="SegmentStoreException"/>.</summary>
        StoreFailed,

        /// <summary>The store threw something else: a bug of the store's; the frames are lost all the same.</summary>
        Unexpected,
    }

    /// <summary>The one place where the recorder's reasons become the causes the index stores.</summary>
    private static DropCause CauseOf(DropReason reason) => reason switch
    {
        DropReason.NoLength => DropCause.LoneKeyframe,
        DropReason.WriterRefused => DropCause.GroupRefused,
        DropReason.StoreFailed => DropCause.StorageFailure,
        DropReason.Unexpected => DropCause.StorageFailure,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    private void Drop(List<AccessUnit> units, DropReason reason) => Drop(units.Count, units[0].Time, units[^1].Time, CauseOf(reason));

    /// <summary>Counts frames the recorder received and lost, and adds them to the stretch of lost footage in progress.</summary>
    private void Drop(int frames, MediaTime first, MediaTime last, DropCause cause)
    {
        Interlocked.Add(ref _framesDropped, frames);
        if (_dropFrom is not null && cause != _dropCause)
        {
            // Another cause starts another drop, from where this one's frames begin.
            FlushDrop(storedAt: first);
        }

        if (_dropFrom is null)
        {
            _dropFrom = first;
            _dropCause = cause;
            _dropToldUpTo = first.Ticks;
        }

        _dropLast = last;
        TellOpenDrop();
    }

    /// <summary>Tells of a stretch that is still going on once a minute of stream time, so that it is not all lost with the process.</summary>
    private void TellOpenDrop()
    {
        if (_dropFrom is { } from && _report is not null && _dropLast.Ticks - _dropToldUpTo >= OpenDropTellTicks)
        {
            _dropToldUpTo = _dropLast.Ticks;
            Tell(from, _dropLast.Ticks + _pace);
        }
    }

    private void Tell(MediaTime from, long end)
    {
        if (_report is null)
        {
            return;
        }

        // A lone keyframe with no pace to measure it by has no length: it is told as the shortest stretch there is.
        DateTimeOffset start = FileName(new SegmentId(CameraId, Stream, from.ToUtc())).StartUtc;
        DateTimeOffset stop = FileName(new SegmentId(CameraId, Stream, new MediaTime(end).ToUtc())).StartUtc;
        _report.Dropped(new DropRange(CameraId, Stream, start, stop > start ? stop : start.AddMilliseconds(1), _dropCause));
    }

    /// <summary>
    /// Reports the stretch of lost frames, when there is one. It ends where the next stored footage
    /// begins (<paramref name="storedAt"/>) or, when nothing was stored after it, one frame after its last
    /// lost frame. Those are the bounds of the gap in the files: the footage before it ends exactly where
    /// the first lost frame was due (the writer lets a fragment last until the next one's first frame).
    /// </summary>
    private void FlushDrop(MediaTime? storedAt)
    {
        if (_dropFrom is not { } from)
        {
            return;
        }

        _dropFrom = null;
        Tell(from, storedAt?.Ticks ?? _dropLast.Ticks + _pace);
    }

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
