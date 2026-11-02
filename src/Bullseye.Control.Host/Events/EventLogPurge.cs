using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Once a day, the first time <see cref="FirstRunAfter"/> after the start, removes events that ended before
/// <c>logs.event_days</c> ago and the oldest ended ones beyond <see cref="RowCap"/> rows. The number of days is read from the
/// resolved settings at each run, so a change applies at the next purge without a restart.
/// <para>
/// An event that counts on its camera (<c>events.counted</c>) stays while its footage can be protected: for
/// <see cref="EventFootage.Protection"/> since its end, with that camera's settings at the time of the purge (off, no
/// longer than the log keeps it; days, its event days; a share under automatic retention, as long as the age limit or for good,
/// within the row cap), plus its post-roll and <see cref="EventFootage.WindowSlack"/>. It is the row that protects the footage
/// (<see cref="EventFootage"/>), so it must outlive <c>logs.event_days</c> when the protection is longer.
/// </para>
/// </summary>
public sealed class EventLogPurge(EventStore events, SettingsStore settings, TimeProvider time, ILoggerFactory loggers, CameraStore? cameras = null) : IHostedService, IDisposable
{
    /// <summary>The most rows the event log keeps, whatever <c>logs.event_days</c> says; events whose footage is protected stay beyond it.</summary>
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
            StoredSettings snapshot = settings.Snapshot();
            DateTimeOffset now = time.GetUtcNow();
            int days = snapshot.ResolveGlobal().Settings.LogsEventDays;
            int removed = events.Purge(now - TimeSpan.FromDays(days), RowCap, Kept(snapshot, now));
            ControlLog.LogPurged(_logger, "event", removed, days, RowCap);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.LogPurgeFailed(_logger, "event", error.GetType().Name);
        }
    }

    /// <summary>One rule per stored camera and counted entry: the events of that source and kind that ended recently enough to protect footage.</summary>
    private List<KeptEvents> Kept(StoredSettings snapshot, DateTimeOffset now)
    {
        var kept = new List<KeptEvents>();
        if (cameras is null)
        {
            return kept;
        }

        foreach (CameraRecord camera in cameras.List())
        {
            EffectiveSettings own = snapshot.Resolve(camera.Id).Settings;
            DateTimeOffset since = EventFootage.Protection(own) is { } protection
                ? now - protection - own.PostRoll - EventFootage.WindowSlack
                : DateTimeOffset.MinValue;
            foreach (CountedEvent entry in own.CountedEvents.Distinct())
            {
                if (entry is not null)
                {
                    kept.Add(new KeptEvents(camera.Id, EventSourceNames.Name(entry.Source), entry.Kind, since));
                }
            }
        }

        return kept;
    }
}
