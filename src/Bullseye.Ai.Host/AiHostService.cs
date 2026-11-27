using System.Diagnostics;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Inference;
using Bullseye.Contracts.Ai;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// The AI host's control link, as the control host calls it. <c>Apply</c> stores the configuration and hands it to the analysis
/// runtime, <c>GetStatus</c> answers what runs, <c>WatchResults</c> streams the queue, and <c>Trigger</c> and <c>SetPtzState</c>
/// go to the camera, as do autotrack's <c>Follow</c> and <c>SetPtzMotion</c> (1k D2); <c>RunTier2</c> goes to the tier-2 executor. Without a runtime (a test of the link alone) the configuration is only stored.
/// <c>PutModel</c> and <c>RemoveModel</c> go to the cache of the models the control host sent (1d Task 18b), <c>TestModel</c> to the
/// detector factory.
/// </summary>
public sealed class AiHostService : AiHostControl.AiHostControlBase
{
    private readonly string _dataDirectory;
    private readonly ResultQueue _results;
    private readonly string _startId;
    private readonly ILogger _logger;
    private readonly AnalysisRuntime? _runtime;
    private readonly GpuFigures? _gpu;
    private readonly WorkerInfo? _worker;
    private readonly Tier2.Tier2Executor? _tier2;
    private readonly SentModels? _sent;
    private readonly IDetectorFactory? _detectors;
    private readonly Replay.ReplayService? _replay;
    private readonly Lock _gate = new();
    private int _testing;
    private AnalysisConfiguration? _configuration;
    private CancellationTokenSource? _watch;

    /// <param name="dataDirectory">Where <c>ai/analysis.json</c> lives; the last applied configuration is read from it now.</param>
    /// <param name="startId">A global id (D30) that names this run of the process; track ids carry it.</param>
    /// <param name="runtime">The cameras' analysis; null to store configurations only.</param>
    /// <param name="gpu">The GPU's figures for a status without a runtime (the runtime reads its own); null to report them unavailable.</param>
    /// <param name="worker">What this worker has (1f D17), given in every status; null to leave it unset, as an older AI host does.</param>
    /// <param name="tier2">The tier-2 executor (1f Task 7); null to refuse every job "unavailable" and report no module.</param>
    /// <param name="sent">The cache of the models the control host sends; null to refuse every model sent.</param>
    /// <param name="detectors">The detector factory a test of a model loads it from; null to refuse every test.</param>
    /// <param name="replay">The analysis replays; null to end every replay <c>unavailable</c>.</param>
    public AiHostService(string dataDirectory, ResultQueue results, string startId, ILogger logger, AnalysisRuntime? runtime = null, GpuFigures? gpu = null,
        WorkerInfo? worker = null, Tier2.Tier2Executor? tier2 = null, SentModels? sent = null, IDetectorFactory? detectors = null, Replay.ReplayService? replay = null)
    {
        _replay = replay;
        _sent = sent;
        _detectors = detectors;
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrEmpty(startId);
        ArgumentNullException.ThrowIfNull(logger);
        _dataDirectory = dataDirectory;
        _results = results;
        _startId = startId;
        _logger = logger;
        _runtime = runtime;
        _gpu = gpu;
        _worker = worker;
        _tier2 = tier2;
        _configuration = AnalysisConfigurationFile.Load(dataDirectory);
        if (_configuration is null && File.Exists(AnalysisConfigurationFile.PathIn(dataDirectory)))
        {
            AiLog.SavedConfigurationUnreadable(logger, AnalysisConfigurationFile.PathIn(dataDirectory));
        }
    }

    /// <summary>The configuration that runs: the last applied one, or null before the first.</summary>
    public AnalysisConfiguration? Configuration
    {
        get
        {
            lock (_gate)
            {
                return _configuration;
            }
        }
    }

    /// <summary>Hands the saved configuration to the runtime, at start, so the cameras resume before the control host's next push.</summary>
    public async Task ResumeAsync()
    {
        if (_runtime is not null && Configuration is { } saved)
        {
            await _runtime.ApplyAsync(saved).ConfigureAwait(false);
        }
    }

    public override async Task<ApplyAnalysisReply> Apply(AnalysisConfiguration request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            AnalysisConfigurationFile.Save(_dataDirectory, request);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // It runs from memory; a restart before the next push starts without it.
            AiLog.SaveFailed(_logger, request.Version, error.GetType().Name);
        }

        lock (_gate)
        {
            _configuration = request;
        }

        AiLog.Applied(_logger, request.Version, request.Cameras.Count, request.Model);
        return _runtime is null
            ? new ApplyAnalysisReply { AppliedVersion = request.Version }
            : await _runtime.ApplyAsync(request, context?.CancellationToken ?? default).ConfigureAwait(false);
    }

    public override Task<AiStatusReply> GetStatus(AiStatusRequest request, ServerCallContext context)
    {
        if (_runtime is not null)
        {
            return Task.FromResult(WithWorker(_runtime.GetStatus()));
        }

        AnalysisConfiguration? configuration = Configuration;
        var reply = new AiStatusReply
        {
            Model = configuration?.Model ?? string.Empty,
            ModelLoaded = false,
            StartId = _startId,
        };
        GpuReading gpu = _gpu?.Read() ?? new GpuReading(GpuFigures.Unavailable, -1);
        reply.GpuBusy = gpu.Busy;
        reply.GpuMemoryBytes = gpu.MemoryBytes;
        foreach (CameraAnalysis camera in configuration?.Cameras ?? [])
        {
            reply.Cameras.Add(new CameraAnalysisStatus { CameraId = camera.CameraId, RateInForce = camera.RateFps });
        }

        return Task.FromResult(WithWorker(reply));
    }

    private AiStatusReply WithWorker(AiStatusReply reply)
    {
        reply.ContractRevision = AiContractRevision.Current;
        if (_worker is not null)
        {
            reply.Worker = _worker;
        }

        if (_tier2 is not null)
        {
            reply.Modules.AddRange(_tier2.Pool.Status());
        }

        if (_sent is not null)
        {
            reply.SentModels.AddRange(_sent.List().Select(model => new SentModel { Name = model.Name, Sha256 = model.Sha256 }));
        }

        return reply;
    }

    public override async Task WatchResults(WatchResultsRequest request, IServerStreamWriter<AnalysisResult> responseStream, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(responseStream);
        ArgumentNullException.ThrowIfNull(context);
        using CancellationTokenSource mine = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        CancellationTokenSource? previous;
        lock (_gate)
        {
            previous = _watch;
            _watch = mine;
        }

        if (previous is not null)
        {
            // The queue keeps what the first watcher had not read; the second one gets it.
            AiLog.WatcherReplaced(_logger);
            try
            {
                await previous.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // That watcher ended and disposed its source between our look and our cancel: it is over already.
            }
        }

        try
        {
            await foreach (AnalysisResult result in _results.ReadAllAsync(mine.Token).ConfigureAwait(false))
            {
                await responseStream.WriteAsync(result).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The caller went away, or a newer watcher took over: the stream ends in order.
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_watch, mine))
                {
                    _watch = null;
                }
            }
        }
    }

    public override Task<TriggerReply> Trigger(TriggerRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        _runtime?.Trigger(request);
        return Task.FromResult(new TriggerReply());
    }

    public override Task<Tier2Reply> RunTier2(Tier2Job request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _tier2 is null
            ? Task.FromResult(new Tier2Reply { JobId = request.JobId, State = Tier2.Tier2States.Refused, Reason = Tier2.Tier2Reasons.Unavailable, MaskRevision = request.MaskRevision })
            : _tier2.RunAsync(request, context?.CancellationToken ?? default);
    }

    /// <summary>1g D11: a search sentence as a vector, on the tier-2 pool; refused <c>unavailable</c> without an executor.</summary>
    public override Task<TextEmbedReply> EmbedText(TextEmbedRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _tier2 is null
            ? Task.FromResult(new TextEmbedReply { Refused = Tier2.Tier2Reasons.Unavailable })
            : _tier2.EmbedTextAsync(request, context?.CancellationToken ?? default);
    }

    /// <summary>1h Q6: the faces in an uploaded picture, on the tier-2 pool; refused <c>unavailable</c> without an executor.</summary>
    public override Task<FacePhotoReply> ReadFacePhoto(FacePhotoRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _tier2 is null
            ? Task.FromResult(new FacePhotoReply { Refused = Tier2.Tier2Reasons.Unavailable })
            : _tier2.ReadFacePhotoAsync(request, context?.CancellationToken ?? default);
    }

    public override Task<PtzStateReply> SetPtzState(PtzStateRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        _runtime?.SetPtzState(request);
        return Task.FromResult(new PtzStateReply());
    }

    /// <summary>1k D2: autotrack's pick by point, or its stop. Without analysis every camera is refused not_running.</summary>
    public override Task<FollowReply> Follow(FollowRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _runtime is null
            ? Task.FromResult(request.Stop ? new FollowReply() : new FollowReply { Refused = Domain.Pipeline.FollowTarget.NotRunning })
            : _runtime.FollowAsync(request, context?.CancellationToken ?? default);
    }

    /// <summary>1k D4: the image motion of autotrack's commands; segments the pipeline cannot take are refused as an invalid argument.</summary>
    public override Task<PtzMotionReply> SetPtzMotion(PtzMotion request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            _runtime?.SetPtzMotion(request);
        }
        catch (ArgumentException error)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, error.Message));
        }

        return Task.FromResult(new PtzMotionReply());
    }

    /// <summary>The camera's last picture, small and grey, for the box's check that a PTZ command turned it; none without analysis.</summary>
    public override Task<PictureReply> GetPicture(PictureRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(_runtime?.Picture(request.CameraId) ?? new PictureReply());
    }

    public override Task<PutModelReply> PutModel(IAsyncStreamReader<ModelPart> requestStream, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(requestStream);
        CancellationToken cancellation = context?.CancellationToken ?? default;
        return _sent is null
            ? Task.FromResult(new PutModelReply { Refused = "This AI host keeps no models sent to it." })
            : _sent.PutAsync(requestStream.ReadAllAsync(cancellation), cancellation);
    }

    public override async Task<RemoveModelReply> RemoveModel(RemoveModelRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new RemoveModelReply { Removed = _sent is not null && await _sent.RemoveAsync(request.Name, context?.CancellationToken ?? default).ConfigureAwait(false) };
    }

    /// <summary>An analysis replay: one at a time; cancelling the call cancels it.</summary>
    public override Task RunReplay(ReplayRequest request, IServerStreamWriter<ReplayBatch> responseStream, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responseStream);
        return _replay is null
            ? responseStream.WriteAsync(new ReplayBatch { End = new ReplayEnd { State = Replay.ReplayStates.Failed, Reason = Replay.ReplayReasons.Unavailable } })
            : _replay.RunAsync(request, responseStream, context?.CancellationToken ?? default);
    }

    /// <summary>One model once on one picture: loaded on its own, never the cameras' detector, and let go after.</summary>
    public override Task<TestModelReply> TestModel(TestModelRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_detectors is null)
        {
            return Task.FromResult(new TestModelReply { Refused = "This AI host runs no models." });
        }

        if (request.Width <= 0 || request.Height <= 0 || Math.Max(request.Width, request.Height) > ModelLimits.MaxTestSide
            || (long)request.Width * request.Height > ModelLimits.MaxTestPixels || request.Bgr.Length != (long)request.Width * request.Height * 3)
        {
            return Task.FromResult(new TestModelReply { Refused = "The picture is not one this host takes." });
        }

        // One test at a time: each loads a second session beside the cameras' detector, and two at once could cost the box its memory.
        if (Interlocked.CompareExchange(ref _testing, 1, 0) != 0)
        {
            return Task.FromResult(new TestModelReply { Refused = TestBusy });
        }

        CancellationToken cancellation = context?.CancellationToken ?? default;
        return Task.Run(
            () =>
            {
                try
                {
                    return Test(_detectors, request, cancellation);
                }
                finally
                {
                    Volatile.Write(ref _testing, 0);
                }
            },
            CancellationToken.None);
    }

    /// <summary>What a test answers while another runs.</summary>
    public const string TestBusy = "busy";

    private static TestModelReply Test(IDetectorFactory detectors, TestModelRequest request, CancellationToken cancellation)
    {
        IDetector detector;
        try
        {
            // Never Load: that one is the cameras' and sets their refused devices and the loaded gauge.
            detector = detectors.Open(request.Name, cancellation);
        }
        catch (DetectorLoadException error)
        {
            return new TestModelReply { Refused = error.Message };
        }

        using (detector)
        {
            var frame = new DecodedFrame(DateTimeOffset.UnixEpoch, request.Width, request.Height, request.Bgr.Memory, new GreyPlane(1, 1, new byte[1]));
            float floor = request.MinScore is > 0 and < 1 ? (float)request.MinScore : 0.25f;
            long started = Stopwatch.GetTimestamp();
            IReadOnlyList<Detection> found = detector.Detect(frame, floor);
            var reply = new TestModelReply { InferenceMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds, Device = detector.Device };
            foreach (Detection detection in found)
            {
                reply.Detections.Add(new TestDetection
                {
                    Label = detection.Label,
                    SubLabel = detection.SubLabel ?? string.Empty,
                    Score = detection.Score,
                    X = detection.Box.X1,
                    Y = detection.Box.Y1,
                    Width = detection.Box.Width,
                    Height = detection.Box.Height,
                });
            }

            return reply;
        }
    }
}
