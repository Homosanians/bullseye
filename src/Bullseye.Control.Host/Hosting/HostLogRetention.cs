using Bullseye.Control.Host.Store;
using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// At start and then every hour, deletes the host log files in <c>&lt;data&gt;/logs</c> older than the server log days
/// (<c>logs.host_days</c>), and all crash dumps but the newest (<see cref="HostLogPruner"/>). A run that fails is logged and
/// tried again at the next hour: the service never stops on it.
/// </summary>
public sealed class HostLogRetention(string logsDirectory, SettingsStore settings, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>How often the files are pruned.</summary>
    public static readonly TimeSpan PruneEvery = TimeSpan.FromHours(1);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PruneEvery, time);
        try
        {
            do
            {
                PruneNow();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One run; returns how many files were deleted.</summary>
    public int PruneNow()
    {
        try
        {
            int days = settings.Snapshot().ResolveGlobal().Settings.LogsHostDays;
            int deleted = HostLogPruner.Prune(logsDirectory, time.GetUtcNow(), days).Count;
            if (deleted > 0)
            {
                ControlLog.HostLogsPruned(_logger, deleted);
            }

            return deleted;
        }
#pragma warning disable CA1031 // The hourly service never dies on one run: whatever failed is logged and tried again.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.HostLogsPruneFailed(_logger, error.GetType().Name);
            return 0;
        }
    }
}
