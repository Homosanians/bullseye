using Bullseye.Contracts.Ai;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// The AI host's control link, as the control host calls it. In this task <c>Apply</c> stores the configuration and answers
/// its version, <c>GetStatus</c> answers what is known, <c>WatchResults</c> streams the queue, and <c>Trigger</c> and
/// <c>SetPtzState</c> are accepted and ignored: the detector, tier 0 and the PTZ rules fill them in later.
/// </summary>
public sealed class AiHostService : AiHostControl.AiHostControlBase
{
    private readonly string _dataDirectory;
    private readonly ResultQueue _results;
    private readonly string _startId;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private AnalysisConfiguration? _configuration;
    private CancellationTokenSource? _watch;

    /// <param name="dataDirectory">Where <c>ai/analysis.json</c> lives; the last applied configuration is read from it now.</param>
    /// <param name="startId">A global id (D30) that names this run of the process; track ids carry it.</param>
    public AiHostService(string dataDirectory, ResultQueue results, string startId, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrEmpty(startId);
        ArgumentNullException.ThrowIfNull(logger);
        _dataDirectory = dataDirectory;
        _results = results;
        _startId = startId;
        _logger = logger;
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

    public override Task<ApplyAnalysisReply> Apply(AnalysisConfiguration request, ServerCallContext context)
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
        return Task.FromResult(new ApplyAnalysisReply { AppliedVersion = request.Version });
    }

    public override Task<AiStatusReply> GetStatus(AiStatusRequest request, ServerCallContext context)
    {
        AnalysisConfiguration? configuration = Configuration;
        var reply = new AiStatusReply
        {
            Model = configuration?.Model ?? string.Empty,
            ModelLoaded = false,
            StartId = _startId,

            // Not measured yet, and so said to be unavailable.
            GpuBusy = -1,
            GpuMemoryBytes = -1,
        };
        foreach (CameraAnalysis camera in configuration?.Cameras ?? [])
        {
            reply.Cameras.Add(new CameraAnalysisStatus { CameraId = camera.CameraId, RateInForce = camera.RateFps });
        }

        return Task.FromResult(reply);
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
        AiLog.TriggerIgnored(_logger, request.UntilUnixMs);
        return Task.FromResult(new TriggerReply());
    }

    public override Task<PtzStateReply> SetPtzState(PtzStateRequest request, ServerCallContext context) => Task.FromResult(new PtzStateReply());
}
