using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host.Replay;
using Bullseye.Contracts.Ai;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host.Tier2;

/// <summary>What a second look came to: the state and reason of its answer, the tracks it found, the time the detector spent on it and on how many frames.</summary>
/// <param name="ResumeFromUnixMs">A job stopped early: where the next run goes on from, on the job's timeline; 0 for its start.</param>
/// <param name="Paced">The time its frames waited for their turn at the pace (<see cref="BackgroundPacing"/>).</param>
/// <param name="PacePaused">It gave way because its pace stayed paused: the live cameras left it no room.</param>
public sealed record RecheckOutcome(string State, string Reason, IReadOnlyList<TrackChange> Found, TimeSpan InDetector, int Frames = 0, long ResumeFromUnixMs = 0)
{
    public TimeSpan Paced { get; init; }

    public bool PacePaused { get; init; }

    /// <summary>It gave way with nothing done because its time ran out while its pace held it back, not because it hung.</summary>
    public bool RanOut { get; init; }

    /// <summary>The detector model its frames ran on, from its first frame; null when none ran.</summary>
    public DetectorIdentity? RanOn { get; init; }
}

/// <summary>
/// The second look at frames the detector skipped (<c>detection.recheck_skipped</c>): the job's window of the recording, read with the job's grant, through
/// the camera's own pipeline (tracker, zones, object masks, least score and size), as an analysis replay runs it (<see cref="ReplayJob"/>). It does not
/// depend on where the AI host runs: the footage comes through the recorded reads and the tracks go back in the answer.
/// <list type="bullet">
/// <item>The detector runs on every <see cref="MaxFps"/>-th of a second at most (or the camera's own rate, if lower), with no wake needed: the frames skipped
/// had passed the camera's gate already.</item>
/// <item>Its frames wait below every live camera and below an analysis replay (<see cref="DetectionPriority.Recheck"/>), and are never counted as the
/// camera's. Its decoding runs at the lowest priority there is.</item>
/// <item>It runs beside the live cameras, paced (<see cref="BackgroundPacing"/>): its frames go to the detector only as fast as the live frames let them
/// without being skipped, and a pace that stays paused gives way.</item>
/// <item>Its reads go in the media core's background lane, so they take no read from anyone.</item>
/// <item>Asked often whether it must give way (<c>mustYield</c>): it then stops and answers <c>yielded</c> with what it saw and where to go on from. So does a job
/// that ran out of time having got somewhere, or whose answer has grown as large as one may be.</item>
/// <item>A detector model switched while it runs stops it: it answers <c>yielded</c> with nothing and no place to go on from, so its whole window runs
/// again on the new model, and no answer mixes two models.</item>
/// </list>
/// </summary>
public sealed class RecheckRunner
{
    /// <summary>The job class.</summary>
    public const string Klass = "recheck";

    /// <summary>What a job's <c>read_stream</c> says for the sub stream, and an answer's <c>stream_read</c>.</summary>
    public const string SubStream = "sub";

    /// <summary>The most frames a second the detector sees: enough for the tracker's three hits within a second, and a fixed cost per minute.</summary>
    public const int MaxFps = 3;

    /// <summary>The longest window a job may ask for: a span and its padding, well inside a job's read grant.</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromSeconds(45);

    /// <summary>The size of the tracks at which a job stops and leaves the rest of its window for the next run.</summary>
    public const int EnoughBytes = 1024 * 1024;

    /// <summary>The size past which a track goes without its picture: the answer stays under the link's 4 MiB, the tracks open at a stop included.</summary>
    public const int MostBytes = 2 * 1024 * 1024;

    /// <summary>How far before where it stopped a job goes on from: the tracker needs a few looks, and what is seen twice is one track at the control host.</summary>
    public static readonly TimeSpan ResumeOverlap = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(100);

    private readonly InferenceWorker _worker;
    private readonly IRecordedReader? _reader;
    private readonly Func<string, IDecoder>? _decoders;
    private readonly Func<BestFrameEncoder?> _encoders;
    private readonly Func<int> _analysisWidth;
    private readonly Func<string, StreamFormat?> _liveFormat;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ComputingJobs? _computing;
    private readonly BackgroundPacing? _pacing;

    /// <param name="reader">The recorded reads; null when the feed is off (every job is refused <c>unavailable</c>).</param>
    /// <param name="decoders">Makes a decoder for an <c>analysis.hw_decode</c> value; null without FFmpeg (the same).</param>
    /// <param name="encoders">Makes the job's best-frame encoder; it may give none, and the tracks then come without a picture.</param>
    /// <param name="analysisWidth">The width live analysis decodes at now.</param>
    /// <param name="liveFormat">The format a camera's live sub stream runs at, null when it is not running.</param>
    /// <param name="computing">Counts the moments a second look really computes; none counted without it.</param>
    /// <param name="pacing">The pace its frames go to the detector at; without it, as fast as the detector takes them.</param>
    public RecheckRunner(InferenceWorker worker, IRecordedReader? reader, Func<string, IDecoder>? decoders, Func<BestFrameEncoder?> encoders, Func<int> analysisWidth,
        Func<string, StreamFormat?> liveFormat, TimeProvider time, ILogger logger, ComputingJobs? computing = null, BackgroundPacing? pacing = null)
    {
        _computing = computing;
        _pacing = pacing;
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
        _reader = reader;
        _decoders = decoders;
        _encoders = encoders ?? throw new ArgumentNullException(nameof(encoders));
        _analysisWidth = analysisWidth ?? throw new ArgumentNullException(nameof(analysisWidth));
        _liveFormat = liveFormat ?? throw new ArgumentNullException(nameof(liveFormat));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The camera's analysis as a second look runs it: at once awake, at the bounded rate, with no weak tracks, no lookback and no motion measured. Its PTZ
    /// is off, so its zones apply, unless the frames were skipped while the camera was away (<paramref name="away"/>): it is then a PTZ camera away from
    /// home, its zones paused, as it was live.
    /// </summary>
    public static CameraAnalysis Sampled(CameraAnalysis camera, bool away = false)
    {
        ArgumentNullException.ThrowIfNull(camera);
        CameraAnalysis sampled = camera.Clone();
        sampled.Detector = true;
        sampled.WakeAlways = true;
        sampled.WakeMotion = false;
        sampled.WakeCameraEvents = false;
        sampled.WakeSound = false;
        sampled.MeasureMotion = false;
        sampled.Ptz = away && camera.Ptz;
        sampled.WeakFloor = 0;
        sampled.MotionLookbackSeconds = 0;
        sampled.RateFps = Math.Min(camera.RateFps <= 0 ? MaxFps : camera.RateFps, MaxFps);
        return sampled;
    }

    /// <summary>Runs the job to its answer. Every way it can end is the answer; only the caller's own cancellation is thrown.</summary>
    /// <param name="bound">The longest it may take: it stops then, inside the control host's call and its read grant.</param>
    /// <param name="hangAfter">How much of that, not counting the time its frames waited for their pace, a job that got nowhere must have spent to fail on time
    /// rather than give way.</param>
    public async Task<RecheckOutcome> RunAsync(Tier2Job job, string hwDecode, Func<bool> mustYield, TimeSpan bound, TimeSpan hangAfter, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(mustYield);
        if (job.RecheckCamera is not { } camera)
        {
            return Ended(Tier2States.Refused, Tier2Reasons.Invalid);
        }

        if (_reader is null || _decoders is null || _worker.Status.Model.Length == 0)
        {
            return Ended(Tier2States.Refused, Tier2Reasons.Unavailable);
        }

        bool away = job.RecheckAway && camera.Ptz;
        CameraAnalysis sampled = Sampled(camera, away);
        if (AnalysisRuntime.Parse(sampled, out string? problem) is not { } settings)
        {
            AiLog.Tier2JobFailed(_logger, job.JobId, job.Module, Tier2Reasons.Invalid, problem ?? string.Empty);
            return Ended(Tier2States.Refused, Tier2Reasons.Invalid);
        }

        bool sub = job.ReadStream == SubStream;
        int live = _analysisWidth();
        int width = sub ? live : _liveFormat(job.CameraId) is { Width: > 0 } format ? Math.Min(live, format.Width) : live;

        // The main stream shows a moment later than the sub stream, on whose timeline the job and every track are.
        long offset = sub ? 0 : job.SubToMainOffsetMs;
        var request = new ReplayRequest
        {
            ReplayId = job.JobId,
            Camera = sampled,
            HwDecode = hwDecode,
            PrerollFromUnixMs = job.FromUnixMs + offset,
            FromUnixMs = job.FromUnixMs + offset,
            ToUnixMs = job.ToUnixMs + offset,
            Stream = sub ? ReplayJob.Sub : ReplayJob.MainScaled,
            Grant = job.ReadGrant,
        };

        // It waits for its first turn before it opens anything (PR 551 re-review: background work never holds a decoder while it waits). No turn
        // within the wait: it gives way having done nothing, which the control host counts.
        using BackgroundPacing.Session? pace = _pacing?.Begin();
        if (pace is not null && !await pace.NextTurnAsync(() => false, throughPause: true, hangAfter / 2, cancellation).ConfigureAwait(false))
        {
            return new RecheckOutcome(Tier2States.Refused, Tier2Reasons.Yielded, [], TimeSpan.Zero) { Paced = pace.Paced, PacePaused = true };
        }

        bool firstTurnTaken = pace is not null;
        bool paused = false;
        using BestFrameEncoder? encoder = _encoders();
        var sink = new FoundTracks(encoder, $"recheck:{job.JobId}:{job.FromUnixMs}", -offset);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

        // Its frames wait out their turns while the pace runs (PR 551 fourth check); a paused pace is a wait, so it stops there, keeping what it saw, and the
        // control host asks it again from where it got to (its 2 s overlap).
        async Task TurnAsync(CancellationToken token)
        {
            if (firstTurnTaken)
            {
                firstTurnTaken = false;
                return;
            }

            if (!await pace!.NextTurnAsync(() => false, throughPause: false, TimeSpan.MaxValue, token).ConfigureAwait(false))
            {
                paused = true;
                await stop.CancelAsync().ConfigureAwait(false);
                throw new OperationCanceledException(token);
            }
        }

        using var replay = new ReplayJob(
            request, settings, _reader, _decoders(hwDecode), _worker, width, sub ? RecordedRole.Sub : RecordedRole.Main, _time, _logger,
            sink: sink, priority: DetectionPriority.Recheck, onDecodingThread: () => BackgroundPriority.LowerCurrentThread(), computing: _computing,
            turn: pace is null ? null : TurnAsync)
        {
            Away = away,
            StopOnModelSwitch = true,
            Picture = _liveFormat(job.CameraId)?.Picture,
        };
        ReplayEnd? end = null;
        _worker.RecheckStarted();
        bool stopped = false, timedOut = false, hung = false;
        try
        {
            Task run = replay.RunAsync(
                batch =>
                {
                    end = batch.End ?? end;
                    return Task.CompletedTask;
                },
                stop.Token);

            long started = _time.GetTimestamp();
            while (!run.IsCompleted)
            {
                try
                {
                    await run.WaitAsync(LookEvery, _time, cancellation).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    pace?.Tick();
                    TimeSpan elapsed = _time.GetElapsedTime(started);
                    timedOut = elapsed >= bound;

                    // Only a job that hangs (a read or a decoder that never comes back) fails on time: the time its frames waited for their pace, which slows
                    // it on purpose, does not count (2026-11-29: paced jobs that got nowhere failed on time, and after three tries their moments were given up).
                    hung = timedOut && elapsed - (pace?.Paced ?? TimeSpan.Zero) >= hangAfter;

                    stopped = timedOut || sink.Enough || mustYield();
                    if (stopped)
                    {
                        await stop.CancelAsync().ConfigureAwait(false);
                        break;
                    }
                }
            }

            await run.ConfigureAwait(false);
        }
        finally
        {
            _worker.RecheckEnded();
        }

        cancellation.ThrowIfCancellationRequested();
        TimeSpan paced = pace?.Paced ?? TimeSpan.Zero;
        if (replay.ModelSwitched)
        {
            // The detector model was switched under it: an answer from two models is never kept. It gives way with nothing, and its whole window
            // goes again, on the new model, with no attempt counted.
            return new RecheckOutcome(Tier2States.Refused, Tier2Reasons.Yielded, [], replay.Inferring, replay.Inferences) { Paced = paced, RanOn = replay.RanOn };
        }

        return Outcome(job, replay, sink, end, stopped || paused, timedOut, hung, offset) with { Paced = paced, PacePaused = paused, RanOn = replay.RanOn };
    }

    private static RecheckOutcome Outcome(Tier2Job job, ReplayJob replay, FoundTracks sink, ReplayEnd? end, bool stopped, bool timedOut, bool hung, long offset)
    {
        TimeSpan inDetector = replay.Inferring;
        if (stopped)
        {
            long resume = replay.Reached is { } reached ? reached.ToUnixTimeMilliseconds() - offset - (long)ResumeOverlap.TotalMilliseconds : 0;
            if (resume <= job.FromUnixMs)
            {
                // It got nowhere: nothing to keep, and the same window next time.
                return hung
                    ? new RecheckOutcome(Tier2States.Failed, Tier2Reasons.Timeout, [], inDetector, replay.Inferences)
                    : new RecheckOutcome(Tier2States.Refused, Tier2Reasons.Yielded, [], inDetector, replay.Inferences) { RanOut = timedOut };
            }

            replay.EndTracks();
            return new RecheckOutcome(Tier2States.Refused, Tier2Reasons.Yielded, sink.Found, inDetector, replay.Inferences, resume);
        }

        (string state, string reason) = Answer(end, replay.UnitsRead);
        return new RecheckOutcome(state, reason, state == Tier2States.Done ? sink.Found : [], inDetector, replay.Inferences);
    }

    private static RecheckOutcome Ended(string state, string reason) => new(state, reason, [], TimeSpan.Zero);

    /// <summary>The replay's end as a tier-2 answer. Footage partly gone is still a look at what was there.</summary>
    private static (string State, string Reason) Answer(ReplayEnd? end, int units) => end switch
    {
        null => (Tier2States.Failed, Tier2Reasons.ModuleFailed),
        { State: ReplayStates.Done } when units > 0 => (Tier2States.Done, string.Empty),
        { State: ReplayStates.Done, Reason.Length: 0 } => (Tier2States.NoFootage, Tier2Reasons.Empty),
        { Reason: "gone" or "start_gone" or "not_written" } => (Tier2States.NoFootage, end.Reason),
        { Reason: ReplayReasons.ReadBusy } => (Tier2States.Refused, Tier2Reasons.ReadBusy),
        { Reason: "not_allowed" } => (Tier2States.Refused, Tier2Reasons.ReadNotAllowed),
        { Reason: ReplayReasons.Unavailable } => (Tier2States.Refused, Tier2Reasons.Unavailable),
        { Reason: ReplayReasons.Decoder } => (Tier2States.Failed, Tier2Reasons.Decoder),
        _ => (Tier2States.Failed, Tier2Reasons.ModuleFailed),
    };

    /// <summary>
    /// Keeps the job's tracks as they ended, each with the last best frame it was given and its times moved onto the job's timeline, within what one answer
    /// may carry; its motion goes nowhere.
    /// </summary>
    private sealed class FoundTracks(BestFrameEncoder? encoder, string prefix, long shiftMs) : IPipelineSink
    {
        private readonly Dictionary<long, byte[]> _best = [];
        private readonly List<TrackChange> _found = [];
        private int _bytes;

        public IReadOnlyList<TrackChange> Found => _found;

        /// <summary>The job has as much as it should answer with. Read from another thread.</summary>
        public bool Enough => Volatile.Read(ref _bytes) >= EnoughBytes;

        public void Motion(string cameraId, Bullseye.Ai.Domain.Motion.MotionChange change)
        {
        }

        public void Track(TrackReport report)
        {
            if (report.BestFrameJpeg.Length > 0)
            {
                _best[report.Number] = report.BestFrameJpeg;
            }

            if (report.Phase != TrackReportPhase.Ended || report.Weak)
            {
                return;
            }

            TrackChange change = CameraRunner.ToWire(report, prefix);
            if (change.BestFrameJpeg.IsEmpty && _best.TryGetValue(report.Number, out byte[]? jpeg))
            {
                change.BestFrameJpeg = Google.Protobuf.ByteString.CopyFrom(jpeg);
            }

            _best.Remove(report.Number);
            if (_bytes + change.CalculateSize() > MostBytes)
            {
                change.BestFrameJpeg = Google.Protobuf.ByteString.Empty;
                if (_bytes + change.CalculateSize() > MostBytes)
                {
                    return;
                }
            }

            Shift(change);
            Volatile.Write(ref _bytes, _bytes + change.CalculateSize());
            _found.Add(change);
        }

        private void Shift(TrackChange change)
        {
            change.StartUnixMs += shiftMs;
            change.EndUnixMs += change.EndUnixMs > 0 ? shiftMs : 0;
            change.BestFrameAtUnixMs += change.BestFrameAtUnixMs > 0 ? shiftMs : 0;
            foreach (ZoneVisit visit in change.Zones)
            {
                visit.InUnixMs += visit.InUnixMs > 0 ? shiftMs : 0;
                visit.OutUnixMs += visit.OutUnixMs > 0 ? shiftMs : 0;
            }
        }

        public byte[] EncodeBestFrame(DecodedFrame frame) => encoder?.Encode(frame) ?? [];
    }
}
