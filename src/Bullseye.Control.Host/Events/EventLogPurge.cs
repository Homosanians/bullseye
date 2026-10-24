using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Once a day, the first time <see cref="FirstRunAfter"/> after the start, removes events that ended before
/// <c>logs.event_days</c> ago and the oldest ended ones beyond <see cref="RowCap"/> rows. The number of days is read from the
/// resolved settings at each run, so a change applies at the next purge without a restart.
/// </summary>
public sealed class EventLogPurge(EventStore events, SettingsStore settings, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>The most rows the event log keeps, whatever <c>logs.event_days</c> says.</summary>
    public const int RowCap = 500_000;

    public static readonly TimeSpan FirstRunAfter = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);
    private ITimer? _timer;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = time.CreateTimer(_ => PurgeNow(), null, FirstRunAfter, Every);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>The purge the timer runs; a test runs it without waiting.</summary>
    internal void PurgeNow()
    {
        try
        {
            int days = settings.Snapshot().ResolveGlobal().Settings.LogsEventDays;
            int removed = events.Purge(time.GetUtcNow() - TimeSpan.FromDays(days), RowCap);
            ControlLog.LogPurged(_logger, "event", removed, days, RowCap);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.LogPurgeFailed(_logger, "event", error.GetType().Name);
        }
    }
}
