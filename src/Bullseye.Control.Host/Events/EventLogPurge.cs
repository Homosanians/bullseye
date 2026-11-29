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
/// An event that counts on its camera stays while its footage can be protected (F8 item 7: one a keep-footage rule's
/// filter passed, or one that counted in the retired <c>events.counted</c> before the camera alarms conversion): for
/// <see cref="EventFootage.Protection"/> since its end, with that camera's settings at the time of the purge (off, no
/// longer than the log keeps it; days, its event days; a share under automatic retention, as long as the age limit, or without one
/// no longer than the log keeps it), plus its post-roll and <see cref="EventFootage.WindowSlack"/>. It is the row that protects the footage
/// (<see cref="EventFootage"/>), so it must outlive <c>logs.event_days</c> when the protection is longer.
/// </para>
/// </summary>
/// <remarks>
/// A camera in Events only keeps the row as long as its footage can be there (<see cref="EventFootage.Protection"/>); where that has no
/// bound (the space strategy with no age limit), as long as the oldest footage the media core still holds of the camera
/// (<paramref name="oldestFootage"/>, from its last status), so that rows never outlive what they protect.
/// </remarks>
public sealed class EventLogPurge(EventStore events, SettingsStore settings, TimeProvider time, ILoggerFactory loggers, CameraStore? cameras = null,
    Alerts.CameraAlarmsState? alarms = null, Func<string, DateTimeOffset?>? oldestFootage = null) : IHostedService, IDisposable
{
    /// <summary>
    /// The oldest end a kept event of the camera must have for its row to stay: its protection back from now, or, without a bound, from the
    /// start of the camera's oldest footage in Events only (none known: every row stays), less its post-roll and the window's slack.
    /// </summary>
    public static DateTimeOffset KeptSince(EffectiveSettings own, DateTimeOffset now, DateTimeOffset? oldestFootage)
    {
        ArgumentNullException.ThrowIfNull(own);
        DateTimeOffset? from = EventFootage.Protection(own) is { } protection ? now - protection
            : own.Mode == RecordingMode.EventsOnly ? oldestFootage
            : null;
        return from is { } at ? at - own.PostRoll - EventFootage.WindowSlack : DateTimeOffset.MinValue;
    }

    /// <summary>The start of a camera's oldest footage, as the media core's last status gives it per stream; null when it does not say.</summary>
    public static DateTimeOffset? OldestIn(Bullseye.Contracts.Media.StatusReply? status, string cameraId) =>
        status?.Storage?.Estimates
            .Where(estimate => estimate.CameraId == cameraId && estimate.HasOldestUnixMs)
            .Select(estimate => (DateTimeOffset?)DateTimeOffset.FromUnixTimeMilliseconds(estimate.OldestUnixMs))
            .Min();

    /// <summary>
    /// The most rows the event log keeps, whatever <c>logs.event_days</c> says; events whose footage is protected stay beyond it. Weak
    /// detections (F7) are not counted: <c>detection.weak_days</c> bounds them.
    /// </summary>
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
            EffectiveSettings global = snapshot.ResolveGlobal().Settings;

            // F7: weak detections age out after their own days, and never count toward the row cap.
            int removed = events.Purge(now - TimeSpan.FromDays(days), RowCap, Kept(snapshot, now), now - TimeSpan.FromDays(Math.Min(global.DetectionWeakDays, days)));
            ControlLog.LogPurged(_logger, "event", removed, days, RowCap);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.LogPurgeFailed(_logger, "event", error.GetType().Name);
        }
    }

    /// <summary>
    /// One rule per stored camera and counted entry: the events of that source and kind that ended recently enough to protect footage; after
    /// the camera alarms conversion only those that started before it, and one rule per camera for the events a keep-footage rule kept.
    /// </summary>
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
            DateTimeOffset since = KeptSince(own, now, oldestFootage?.Invoke(camera.Id));
            DateTimeOffset? converted = alarms?.ConvertedAt;
            foreach (CountedEvent entry in settings.CountedBefore.For(camera.Id).Distinct())
            {
                kept.Add(new KeptEvents(camera.Id, EventSourceNames.Name(entry.Source), entry.Kind, since, converted));
            }

            if (converted is not null)
            {
                kept.Add(new KeptEvents(camera.Id, null, null, since));
            }
        }

        return kept;
    }
}
