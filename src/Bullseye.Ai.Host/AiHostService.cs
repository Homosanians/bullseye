using Bullseye.Contracts.Ai;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// The AI host's control link, as the control host calls it. <c>Apply</c> stores the configuration and hands it to the analysis
/// runtime, <c>GetStatus</c> answers what runs, <c>WatchResults</c> streams the queue, and <c>Trigger</c> and <c>SetPtzState</c>
/// go to the camera; <c>RunTier2</c> goes to the tier-2 executor. Without a runtime (a test of the link alone) the configuration is only stored.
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
    private readonly Lock _gate = new();
    private AnalysisConfiguration? _configuration;
    private CancellationTokenSource? _watch;

    /// <param name="dataDirectory">Where <c>ai/analysis.json</c> lives; the last applied configuration is read from it now.</param>
    /// <param name="startId">A global id (D30) that names this run of the process; track ids carry it.</param>
    /// <param name="runtime">The cameras' analysis; null to store configurations only.</param>
    /// <param name="gpu">The GPU's figures for a status without a runtime (the runtime reads its own); null to report them unavailable.</param>
    /// <param name="worker">What this worker has (1f D17), given in every status; null to leave it unset, as an older AI host does.</param>
    /// <param name="tier2">The tier-2 executor (1f Task 7); null to refuse every job "unavailable" and report no module.</param>
    public AiHostService(string dataDirectory, ResultQueue results, string startId, ILogger logger, AnalysisRuntime? runtime = null, GpuFigures? gpu = null,
        WorkerInfo? worker = null, Tier2.Tier2Executor? tier2 = null)
    {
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
        if (_worker is not null)
        {
            reply.Worker = _worker;
        }

        if (_tier2 is not null)
        {
            reply.Modules.AddRange(_tier2.Pool.Status());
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
            ? Task.FromResult(new Tier2Reply { JobId = request.JobId, State = Tier2.Tier2States.Refused, Reason = Tier2.Tier2Reasons.Unavailable })
            : _tier2.RunAsync(request, context?.CancellationToken ?? default);
    }

    public override Task<PtzStateReply> SetPtzState(PtzStateRequest request, ServerCallContext context)
    {
        ArgumentNullException.ThrowIfNull(request);
        _runtime?.SetPtzState(request);
        return Task.FromResult(new PtzStateReply());
    }
}
