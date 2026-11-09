using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Library;

/// <summary>
/// Keeps the AI host's models at the library (1d Task 18b), in a loop of its own: a large model going out never holds up a camera's or a
/// zone's configuration push. It wakes when the library changes, when the settings change (another <c>detection.model</c>), when the AI
/// host is reached again, and when a model the AI host did not take is due again. After it sent or took out a model, the configuration is
/// pushed again, so a model the AI host refused for want of its file loads now.
/// </summary>
public sealed class ModelSync : BackgroundService
{
    private readonly ModelSender _sender;
    private readonly ModelLibrary _library;
    private readonly IAiHost _ai;
    private readonly SettingsStore _settings;
    private readonly AnalysisConfigurationPusher _pusher;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private ITimer? _retry;

    public ModelSync(ModelSender sender, ModelLibrary library, IAiHost ai, SettingsStore settings, AnalysisConfigurationPusher pusher, TimeProvider time, ILogger logger)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _library = library ?? throw new ArgumentNullException(nameof(library));
        _ai = ai ?? throw new ArgumentNullException(nameof(ai));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _pusher = pusher ?? throw new ArgumentNullException(nameof(pusher));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _library.Changed += Wake;
        _ai.Connected += Wake;
        _settings.Changed += Wake;
    }

    /// <summary>One pass: what the AI host needs and lacks goes out, then the configuration again when anything changed.</summary>
    public async Task SyncOnceAsync(CancellationToken cancellation)
    {
        try
        {
            if (await _sender.SyncAsync(alsoNeeded: null, cancellation).ConfigureAwait(false))
            {
                _pusher.Resend();
            }
        }
        catch (AiHostUnavailableException error)
        {
            // Not reached: it gets its models when it is reached again (Connected).
            Type reason = (error.InnerException ?? error).GetType();
            LibraryLog.SyncFailed(_logger, reason);
        }

        if (_sender.NextRetry is { } due)
        {
            ITimer timer = _time.CreateTimer(_ => Wake(), null, due, Timeout.InfiniteTimeSpan);
            Interlocked.Exchange(ref _retry, timer)?.Dispose();
        }
    }

    public override void Dispose()
    {
        _library.Changed -= Wake;
        _ai.Connected -= Wake;
        _settings.Changed -= Wake;
        Interlocked.Exchange(ref _retry, null)?.Dispose();
        _wake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await SyncOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Type reason = error.GetType();
                LibraryLog.SyncFailed(_logger, reason);
            }

            await _wake.WaitAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
            {
                _wake.Release();
            }
        }
        catch (Exception error) when (error is SemaphoreFullException or ObjectDisposedException)
        {
            // Already awake, or stopped.
        }
    }
}
