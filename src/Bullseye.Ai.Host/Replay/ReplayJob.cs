using System.Threading.Channels;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;
using Bullseye.Ai.Domain.Feed;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Host.Tier2;
using Bullseye.Contracts.Ai;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// One analysis replay: a span of one camera's recording through the camera's tier 0 and tier 1 code as live runs it. The span is
/// read with the request's range grant and decoded by the same <see cref="CameraDecoding"/> as live (its gate, its seek back); a
/// fresh <see cref="CameraPipelineDriver"/> with the request's settings and its own track numbers from 1 decides which units are
/// decoded and what goes to the detector. The camera events' wakes are applied as the footage reaches them, each as if it arrived
/// at its time. A frame due for the detector waits for its detections at <see cref="DetectionPriority.Replay"/>, below every live
/// camera but with its share of the detector while they keep it busy (<c>live_impact_percent</c>, see <see cref="ReplaySlot"/>; the
/// first time it is passed over before any footage went out, a <c>waiting_detector</c> progress batch says so), and they are applied
/// before the next frame (live applies them a frame or more later: a known difference). So are the
/// frames from before a server-motion wake (<c>detection.motion_lookback_seconds</c>): each goes back to its ring as soon as its
/// detections are applied, where live gives it back when the camera's thread next empties its inbox; the ring keeps no frame
/// before all are back, and the camera stays awake (motion's end comes seconds later) well past either: a known difference. The trace
/// goes back in batches of one second of footage; nothing is stored, no result reaches the result queue, no best frame is encoded,
/// and no metric is recorded. The decoding thread runs at the lowest priority.
/// </summary>
public sealed class ReplayJob : IDisposable
{
    /// <summary>The stream live analysed: the recorded sub stream, at the analysis width.</summary>
    public const string Sub = "sub";

    /// <summary>No recorded sub stream: the main stream, scaled to the width live decoded the sub stream at.</summary>
    public const string MainScaled = "main_scaled";

    /// <summary>A diagnostic: the main stream at its own width, detected whole and in tiles (<see cref="TiledDetector"/>).</summary>
    public const string MainFull = "main_full";

    /// <summary>Batches decided and not yet sent: a slow reader holds the replay back, never the other way round.</summary>
    public const int BatchesAhead = 4;

    /// <summary>The media core's reason when its recorded reads are all taken (<c>RecordedBatch.reason</c>).</summary>
    private const string MediaBusy = "busy";

    /// <summary>The longest the media core may wait for footage still being written (it bounds this itself at 10 s).</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    private readonly ReplayRequest _request;
    private readonly CameraSettings _settings;
    private readonly IRecordedReader _reader;
    private readonly IDecoder _decoder;
    private readonly InferenceWorker _worker;
    private readonly int _width;
    private readonly Tier2.RecordedRole _role;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly IPipelineSink? _watch;
    private readonly IPipelineSink? _sink;
    private readonly DetectionPriority _priority;
    private readonly Func<CancellationToken, Task>? _turn;
    private readonly Action? _onDecodingThread;
    private readonly ComputingJobs? _computing;
    private readonly DateTimeOffset _prerollFrom;
    private readonly DateTimeOffset _from;
    private readonly DateTimeOffset _to;
    private readonly Queue<ReplayWake> _wakes;
    private readonly TiledDetector? _tiles;

    // The decoding thread's, then the caller's once that thread has ended.
    private CameraPipelineDriver? _driver;
    private ReplayTraceRecorder? _recorder;
    private RecordedFeed? _feed;
    private CameraDecoding? _decoding;
    private ReplaySlot? _slot;
    private Channel<ReplayBatch>? _batches;
    private CancellationTokenSource? _stop;
    private string _failure = string.Empty;
    private bool _started;
    private (int Width, int Height)? _frameSize;
    private DetectorIdentity? _model;
    private bool _modelSwitched;
    private bool _threadReady;
    // Under _said: whether footage has gone out, and whether the replay has said it waits for the detector. A word is never queued
    // after the first footage, whichever thread says it.
    private readonly Lock _said = new();
    private bool _footageSent;
    private bool _waitingSaid;

    /// <param name="settings">The request's camera, parsed as live parses it; the replay keeps it to its end.</param>
    /// <param name="decoder">The replay's own decoder; the job owns it.</param>
    /// <param name="width">The width to decode at, never past the stream's own.</param>
    /// <param name="role">The recorded stream to read.</param>
    /// <param name="watch">Tests only: sees what the pipeline hands its sink.</param>
    /// <param name="sink">Takes the pipeline's results in place of the replay's own sink, which keeps nothing (a second look at skipped frames keeps its tracks).</param>
    /// <param name="priority">Where its frames wait at the worker: below every live camera.</param>
    /// <param name="onDecodingThread">Run once, on the decoding thread, before its first unit.</param>
    /// <param name="computing">Counts its decoding and its own work on each frame as a tier-2 job computing, never its waits: for a second look, which is such a job.</param>
    /// <param name="turn">Waited for before each frame goes to the detector: a second look's pace (<see cref="Tier2.BackgroundPacing"/>). None: at once.</param>
    public ReplayJob(
        ReplayRequest request, CameraSettings settings, IRecordedReader reader, IDecoder decoder, InferenceWorker worker, int width, RecordedRole role,
        TimeProvider time, ILogger logger, IPipelineSink? watch = null, IPipelineSink? sink = null, DetectionPriority priority = DetectionPriority.Replay,
        Action? onDecodingThread = null, ComputingJobs? computing = null, Func<CancellationToken, Task>? turn = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(decoder);
        ArgumentNullException.ThrowIfNull(worker);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        _request = request;
        _settings = settings;
        _reader = reader;
        _decoder = decoder;
        _worker = worker;
        _width = width;
        _role = role;
        _time = time;
        _logger = logger;
        _watch = watch;
        _sink = sink;
        _priority = priority;
        _onDecodingThread = onDecodingThread;
        _computing = computing;
        _turn = turn;
        _prerollFrom = DateTimeOffset.FromUnixTimeMilliseconds(request.PrerollFromUnixMs);
        _from = DateTimeOffset.FromUnixTimeMilliseconds(request.FromUnixMs);
        _to = DateTimeOffset.FromUnixTimeMilliseconds(request.ToUnixMs);
        _wakes = new Queue<ReplayWake>(request.Wakes.OrderBy(wake => wake.AtUnixMs));
        _tiles = request.Stream == MainFull ? new TiledDetector() : null;
    }

    /// <summary>
    /// The replay's own model (<see cref="InferenceWorker.LoadOwn"/>), run on the worker in place of live's for the replay's frames, still at
    /// its priority; null: live's model. The job owns it: the worker releases it once the replay's slot leaves, or the job does when it never ran.
    /// </summary>
    public IDetector? Detector { get; init; }

    /// <summary>The footage is of a PTZ camera away from home (a second look at frames skipped then): run with its zones paused. Needs the camera's PTZ on.</summary>
    public bool Away { get; init; }

    /// <summary>
    /// A second look's: it stops once a frame comes back from another model than its first did (the detector model was switched under it), as its
    /// answer would mix the two. An analysis replay goes on, as it always has.
    /// </summary>
    public bool StopOnModelSwitch { get; init; }

    /// <summary>
    /// The camera's picture shape (its main stream's size), for a replay of its sub stream: the recorded sub is decoded in it, as
    /// live is, not in a squeezed stream's pixels. Null: the recording's own pixels.
    /// </summary>
    public PictureShape? Picture { get; init; }

    /// <summary>The model the replay's first frame ran on; null before one did. Read once the replay has ended.</summary>
    public DetectorIdentity? RanOn => _model;

    /// <summary>A frame came back from another model than the replay's first did. Set on the decoding thread.</summary>
    public bool ModelSwitched => Volatile.Read(ref _modelSwitched);

    /// <summary>
    /// Runs the replay to its end, handing each batch to <paramref name="write"/> in order, the last with its end. Cancelling stops
    /// it within a frame and hands no more; every buffer goes back, and the replay's slot leaves the worker.
    /// </summary>
    public async Task RunAsync(Func<ReplayBatch, Task> write, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(write);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        _stop = stop;
        _recorder = new ReplayTraceRecorder(_from, _to, _settings.MinScore);
        long numbers = 0;
        _driver = new CameraPipelineDriver(_settings, () => ++numbers, _sink ?? new ReplaySink(_watch), _recorder);
        if (Away)
        {
            // Frames of a PTZ camera away from home: its zones belong to the home view and are paused.
            _driver.Pipeline.SetPtz(atHome: false, moving: false);
        }

        // Two writers: the decoding thread's batches, and the worker's one word that the replay waits for the detector.
        _batches = Channel.CreateBounded<ReplayBatch>(new BoundedChannelOptions(BatchesAhead) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = false });
        var buffer = new PacketBuffer();
        TimeSpan ahead = _to - _time.GetUtcNow();
        var window = new RecordedWindow(
            _request.Camera.CameraId, _prerollFrom, _to, ahead <= TimeSpan.Zero ? TimeSpan.Zero : ahead > MaxWait ? MaxWait : ahead, _request.Grant, _role,
            Background: _priority == DetectionPriority.Recheck);
        _feed = new RecordedFeed(_reader, window, buffer, _recorder, _to, stop.Token, _role == RecordedRole.Sub ? Picture : null);
        _ = _feed.Completed.ContinueWith(_ => _batches.Writer.TryComplete(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        // An analysis replay has its share of the detector while live cameras keep it busy, and says once that it waits for it; a second
        // look at skipped frames keeps to its own pace (BackgroundPacing) below everything.
        bool replay = _priority == DetectionPriority.Replay;
        _slot = new ReplaySlot(
            _request.Camera.CameraId, _worker, _priority, Detector, share: replay ? Math.Clamp(_request.LiveImpactPercent, 0, 100) : 0, passedOver: replay ? WaitingForDetector : null);
        _decoding = new CameraDecoding(_feed, _decoder, _width, metrics: null, _time, _logger, OnFrame, OnEnded, initialFormat: null, DecodeFrom, buffer, ThreadPriority.Lowest, _computing);
        Exception? writeFailed = null;
        long reached = _from.ToUnixTimeMilliseconds();
        // Said again every ProgressEvery until the first footage: the control host gives a silent replay up (ReplayLimits).
        // A second look at skipped frames has no control host waiting on it: no beat.
        using ITimer? beat = replay ? _time.CreateTimer(_ => Beat(), null, ReplayLimits.ProgressEvery, ReplayLimits.ProgressEvery) : null;
        try
        {
            _decoding.Start();
            await foreach (ReplayBatch batch in _batches.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (writeFailed is not null)
                {
                    continue;
                }

                try
                {
                    await write(batch).ConfigureAwait(false);
                    if (batch.Progress is null)
                    {
                        reached = batch.ReachedUnixMs;
                    }
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // The caller is gone: the replay stops, and the batches still coming are let go.
                    writeFailed = error;
                    await stop.CancelAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // Joins the decoding thread: from here on the driver, the recorder and the feed are this thread's.
            _decoding.Dispose();
            _slot.Dispose();
        }

        if (cancellation.IsCancellationRequested)
        {
            // The caller is gone with the call (a write it cut short included): there is no one to tell.
            double seconds = (reached - _from.ToUnixTimeMilliseconds()) / 1000.0;
            AiLog.ReplayEnded(_logger, _request.ReplayId, _request.Camera.CameraId, ReplayStates.Cancelled, string.Empty, seconds, _request.Stream);
            return;
        }

        if (writeFailed is not null)
        {
            throw writeFailed;
        }

        (string state, string reason) = End();
        foreach (ReplayBatch batch in _recorder.TakeAll())
        {
            await write(Stamp(batch)).ConfigureAwait(false);
        }

        var last = Stamp(new ReplayBatch { ReachedUnixMs = _to.ToUnixTimeMilliseconds() });
        last.End = new ReplayEnd { State = state, Reason = reason, FragmentsSkipped = _feed.FragmentsSkipped };
        await write(last).ConfigureAwait(false);
        AiLog.ReplayEnded(_logger, _request.ReplayId, _request.Camera.CameraId, state, reason, (_to - _from).TotalSeconds, _request.Stream);
    }

    /// <summary>Units of footage read so far.</summary>
    public int UnitsRead => _feed?.Units ?? 0;

    /// <summary>The time of the last frame the job has dealt with; null before the first. Read once <see cref="RunAsync"/> has ended.</summary>
    public DateTimeOffset? Reached { get; private set; }

    /// <summary>Ends the tracks still open, as the end of the footage would, once <see cref="RunAsync"/> has ended: a job stopped early hands over what it saw.</summary>
    public void EndTracks() => _driver?.EndAll();

    /// <summary>The time the detector spent on the job's frames so far.</summary>
    public TimeSpan Inferring => _slot?.Inferring ?? TimeSpan.Zero;

    /// <summary>How many of its frames the detector ran on so far.</summary>
    public int Inferences => _slot?.Inferences ?? 0;

    /// <summary>Stops the decoding thread if <see cref="RunAsync"/> left it running, and takes the replay's slot off the worker.</summary>
    public void Dispose()
    {
        if (_decoding is null)
        {
            // Never run: nothing else took the decoder.
            _decoder.Dispose();
        }

        _decoding?.Dispose();
        if (_slot is null)
        {
            // Never handed to the worker: the replay's own model is the job's to release.
            Detector?.Dispose();
        }

        _slot?.Dispose();
    }

    /// <summary>The replay's end: done (with the media core's reason when footage was missing), or failed and why.</summary>
    private (string State, string Reason) End()
    {
        if (_failure.Length > 0)
        {
            return (ReplayStates.Failed, _failure);
        }

        if (_feed!.Failure is { } failure)
        {
            AiLog.ReplayFailed(_logger, _request.ReplayId, failure.GetType().Name, failure.Message);
            return (ReplayStates.Failed, ReplayReasons.Unavailable);
        }

        if (_decoding!.Failed || (_feed.Formats > 0 && _decoding.Opens == 0))
        {
            return (ReplayStates.Failed, ReplayReasons.Decoder);
        }

        // Footage partly read (gone, start_gone, not_written): what was read was replayed. Nothing read: the replay failed.
        // The media core's own "busy" (its read slots are full) is not this host's "another replay runs".
        string said = _feed.Reason == MediaBusy ? ReplayReasons.ReadBusy : _feed.Reason;
        return _feed.Units > 0 || said.Length == 0 ? (ReplayStates.Done, said) : (ReplayStates.Failed, said);
    }

    // The decoding thread, before each unit: the seconds no seek back can reach any more go out, then the wakes the footage has
    // reached, then the driver's gate. A server-motion wake's lookback reaches back too (detection.motion_lookback_seconds): its
    // frames' verdicts are said at the wake, so a second goes out only once the lookback is past it as well.
    private DateTimeOffset? DecodeFrom(EncodedUnit unit)
    {
        CancellationToken stop = _stop!.Token;
        if (stop.IsCancellationRequested)
        {
            return null;
        }

        try
        {
            if (!_threadReady)
            {
                _threadReady = true;
                _onDecodingThread?.Invoke();
            }

            DateTimeOffset lookback = unit.At - TimeSpan.FromSeconds(_settings.MotionLookbackSeconds);
            foreach (ReplayBatch batch in _feed!.Settled is { } settled ? _recorder!.TakeFinal(settled < lookback ? settled : lookback) : [])
            {
                PoolHandover.Run(() => _batches!.Writer.WriteAsync(Stamp(batch), stop).AsTask()).GetAwaiter().GetResult();
            }

            while (_wakes.TryPeek(out ReplayWake? wake) && wake.AtUnixMs <= unit.At.ToUnixTimeMilliseconds())
            {
                _wakes.Dequeue();
                _driver!.Apply(new DriverCommand.Wake(DateTimeOffset.FromUnixTimeMilliseconds(wake.UntilUnixMs), DateTimeOffset.FromUnixTimeMilliseconds(wake.AtUnixMs)));
            }

            return _driver!.DecodeFrom(unit.At);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            Failed(error);
            return null;
        }
    }

    // The decoding thread: a decoded frame through the pipeline, and its detections before the next one.
    private void OnFrame(DecodedFrame frame)
    {
        CancellationToken stop = _stop!.Token;
        if (stop.IsCancellationRequested)
        {
            return;
        }

        _computing?.Enter();
        try
        {
            _frameSize ??= (frame.Width, frame.Height);
            _recorder!.Redecoded(frame.At);
            FrameVerdict verdict = _driver!.OnFrame(frame);

            // Server motion woke the detector at this frame: the frames before it first, oldest first, as live sends them.
            IReadOnlyList<DecodedFrame> lookback = _driver.Lookback;
            for (int i = 0; i < lookback.Count; i++)
            {
                DecodedFrame older = lookback[i];
                (IReadOnlyList<Detection> olderFound, DetectorIdentity olderModel) = Detect(older, stop);
                if (Switched(olderModel))
                {
                    _driver.ReturnLookback(older);
                    return;
                }

                _driver.OnDetections(older, olderFound, olderModel);
                _driver.ReturnLookback(older);
            }

            if (verdict.Due)
            {
                (IReadOnlyList<Detection> found, DetectorIdentity model) = Detect(frame, stop);
                if (Switched(model))
                {
                    return;
                }

                _driver.OnDetections(frame, found, model);
            }

            Reached = frame.At;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Cancelled: the slot has its buffer back.
        }
        catch (DetectorUnavailableException)
        {
            Fail(ReplayReasons.Unavailable);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Failed(error);
        }
        finally
        {
            _computing?.Exit();
        }
    }

    // The decoding thread: the replay's model is its first frame's. A frame from another one is noted, and stops a second look (StopOnModelSwitch).
    private bool Switched(DetectorIdentity model)
    {
        _model ??= model;
        if (_model == model)
        {
            return false;
        }

        Volatile.Write(ref _modelSwitched, true);
        if (!StopOnModelSwitch)
        {
            return false;
        }

        PoolHandover.Run(() => _stop!.Cancel());
        return true;
    }

    // The decoding thread: a frame's detections, waited for, after its turn when the job is paced. On main_full the frame goes whole and in tiles,
    // merged. The waits are no computing of the job's.
    private (IReadOnlyList<Detection> Found, DetectorIdentity Model) Detect(DecodedFrame frame, CancellationToken stop)
    {
        _computing?.Exit();
        try
        {
            PoolHandover.Run(() => _turn?.Invoke(stop))?.GetAwaiter().GetResult();
            return (_tiles is null
                ? _slot!.DetectAsync(frame, stop)
                : _tiles.DetectAsync(frame, tile => _slot!.DetectAsync(tile, stop), Nms.DefaultIoU)).GetAwaiter().GetResult();
        }
        finally
        {
            _computing?.Enter();
        }
    }

    // A fault in the pipeline or the driver, not in the footage: said as such, never as the decoder's.
    private void Failed(Exception error)
    {
        AiLog.ReplayFailed(_logger, _request.ReplayId, error.GetType().Name, error.Message);
        Fail(ReplayReasons.Pipeline);
    }

    // The decoding thread: the footage ended. The tracks end, as live ends them when its feed does.
    private void OnEnded(string reason)
    {
        if (!_stop!.IsCancellationRequested)
        {
            _driver!.EndAll();
        }
    }

    // The worker's thread: the replay's frame was passed over for a live one. Before its first footage, the control host and the panel
    // hear it, so a replay that waits says so rather than looking stuck. Never blocks the worker: a full queue has footage in it.
    private void WaitingForDetector()
    {
        lock (_said)
        {
            if (_footageSent || _waitingSaid)
            {
                return;
            }

            _waitingSaid = true;
            _batches?.Writer.TryWrite(new ReplayBatch { Progress = new ReplayProgress { Phase = ReplayPhases.WaitingDetector } });
        }
    }

    // The beat, every ProgressEvery until the first footage, passed over or not (a slow warm-up with no live camera says so too):
    // waiting for the detector once passed over, starting before. Never after the first footage.
    private void Beat()
    {
        lock (_said)
        {
            if (_footageSent)
            {
                return;
            }

            _batches?.Writer.TryWrite(new ReplayBatch { Progress = new ReplayProgress { Phase = _waitingSaid ? ReplayPhases.WaitingDetector : ReplayPhases.Starting } });
        }
    }

    private void Fail(string reason)
    {
        _failure = reason;
        PoolHandover.Run(() => _stop!.Cancel());
    }

    /// <summary>The first batch names the stream, the decoded size and the model.</summary>
    private ReplayBatch Stamp(ReplayBatch batch)
    {
        if (_started)
        {
            return batch;
        }

        _started = true;
        lock (_said)
        {
            // Before this batch is queued: no word of waiting follows it.
            _footageSent = true;
        }

        (int width, int height) = _frameSize ?? FormatSize();
        WorkerStatus worker = _worker.Status;
        batch.Start = new ReplayStart
        {
            Stream = _request.Stream,
            Width = width,
            Height = height,
            Model = _model?.Model ?? Detector?.Model ?? worker.Model,
            ModelVersion = _model?.Version ?? Detector?.ModelVersion ?? worker.ModelVersion,
        };
        return batch;
    }

    // Before any frame: the size the decoder opens at (its rule: even, the picture's aspect, never past the stream's width).
    private (int Width, int Height) FormatSize()
    {
        if (_decoding?.Format is not { Width: > 0, Height: > 0 } format)
        {
            return (0, 0);
        }

        int width = Even(Math.Min(_width, format.Width));
        return (width, Math.Max(2, Even((int)Math.Round(width * format.Aspect))));
    }

    private static int Even(int value) => value & ~1;
}

/// <summary>The states a replay ends in (<c>ReplayEnd.state</c>).</summary>
public static class ReplayStates
{
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public const string Failed = "failed";
}

/// <summary>What a replay waits for before its first footage (<c>ReplayProgress.phase</c>).</summary>
public static class ReplayPhases
{
    /// <summary>Taken, and analysing its way to the first footage (the warm-up before the span included).</summary>
    public const string Starting = "starting";

    /// <summary>Its own model (<c>replay_model</c>) loads.</summary>
    public const string LoadingModel = "loading_model";

    /// <summary>Live cameras hold the detector: its frame waits for its share.</summary>
    public const string WaitingDetector = "waiting_detector";
}

/// <summary>Why a replay ended short (<c>ReplayEnd.reason</c>), beside the media core's own reasons, passed on as they are.</summary>
public static class ReplayReasons
{
    /// <summary>Another replay runs on this box.</summary>
    public const string Busy = "busy";

    /// <summary>The footage did not decode.</summary>
    public const string Decoder = "decoder";

    /// <summary>The pipeline or its driver failed on the footage (a fault of ours, not of the footage).</summary>
    public const string Pipeline = "pipeline";

    /// <summary>The media core's recorded reads were all taken: worth asking again.</summary>
    public const string ReadBusy = "read_busy";

    /// <summary>The detector or the recording could not be reached, or this host runs no replays.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The model chosen for the replay (<c>replay_model</c>) could not be loaded on this host.</summary>
    public const string Model = "model";
}
