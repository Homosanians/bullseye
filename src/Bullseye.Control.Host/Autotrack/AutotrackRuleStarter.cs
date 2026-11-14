using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>One firing of a filter's follow rule (1k D13): the track the filter matched, and what the start came to.</summary>
public sealed record AutotrackRuleFiring(string CameraId, string FilterId, string TrackId, AutotrackRuleOutcome Outcome, string? FollowedTrackId, DateTimeOffset At);

/// <summary>
/// The automatic start from a filter (1k D13, Task 11). A <c>ptz_autotrack</c> rule on a filter names a PTZ camera; a confirmed track of that same camera that
/// the filter matches, as its event starts or is updated (a person usually walks into the zone after the track is confirmed, so the zone comes on an update),
/// asks <see cref="AutotrackService"/> to follow that track by its id. The service keeps a running target, holds the start after a follow until the camera is
/// back and the cooldown passed, and skips it while a person or a rule holds the camera; nothing is queued. Each firing is logged once per track and outcome.
/// It listens on the event bus, never inside the ingest: a start may wait seconds on the AI host. Another camera's track never starts a follow (handoff is
/// Phase 3).
/// </summary>
public sealed class AutotrackRuleStarter : IHostedService, IDisposable
{
    /// <summary>How many firings <see cref="Firings"/> keeps, newest last (a test's look; the log has them all).</summary>
    private const int KeptFirings = 100;

    private readonly FilterCache _cache;
    private readonly ObjectStore? _objects;
    private readonly ZoneStore? _zones;
    private readonly SettingsStore _settings;
    private readonly AutotrackService _autotrack;
    private readonly IEventBus? _bus;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AutotrackRuleOutcome> _logged = new(StringComparer.Ordinal);
    private readonly List<AutotrackRuleFiring> _firings = [];
    private IDisposable? _subscription;

    public AutotrackRuleStarter(FilterCache cache, ObjectStore? objects, ZoneStore? zones, SettingsStore settings, AutotrackService autotrack, IEventBus? bus, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        _cache = cache;
        _objects = objects;
        _zones = zones;
        _settings = settings;
        _autotrack = autotrack;
        _bus = bus;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.ApiCategory);
    }

    /// <summary>The latest firings, oldest first.</summary>
    public IReadOnlyList<AutotrackRuleFiring> Firings
    {
        get
        {
            lock (_gate)
            {
                return [.. _firings];
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _subscription = _bus?.Subscribe("autotrack-rules", HandleAsync);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        return Task.CompletedTask;
    }

    public void Dispose() => _subscription?.Dispose();

    /// <summary>One change of an event: a detection of ours on a camera a follow rule names, checked against that rule's filter.</summary>
    public async ValueTask HandleAsync(EventChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        BoxEvent e = change.Event;
        if (e.Source != AnalysisSources.ServerAnalytics || e.CameraId is not { } cameraId)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        FilterSnapshot snapshot = _cache.Current();
        FilterRule[] rules =
        [
            .. snapshot.Rules
                .Where(rule => rule.Acts(now) && rule.Params is PtzAutotrackParams target && string.Equals(target.CameraId, cameraId, StringComparison.Ordinal))
                .OrderBy(rule => rule.FilterId, StringComparer.Ordinal),
        ];
        if (rules.Length == 0 || _objects?.FullByEvent(e.Id) is not { TrackId: { } trackId } row)
        {
            return;
        }

        if (change.Phase == EventPhase.Ended || row.End is not null)
        {
            Forget(cameraId, trackId);
            return;
        }

        (FilterEvent read, FilterContext context) = FilterEvents.Read(e, _objects, _zones, _settings);
        foreach (FilterRule rule in rules)
        {
            if (!snapshot.Filters.TryGetValue(rule.FilterId, out Filter? filter) || !filter.Passes(read, FilterReader.Admin, context))
            {
                continue;
            }

            AutotrackRuleStart start = await _autotrack.StartRuleAsync(cameraId, trackId, AutotrackStarter.Filter(filter.Id, filter.Name), cancellationToken).ConfigureAwait(false);
            Note(new AutotrackRuleFiring(cameraId, filter.Id, trackId, start.Outcome, start.FollowedTrackId, _time.GetUtcNow()), row.SubLabel ?? row.Label);
            if (start.Outcome is AutotrackRuleOutcome.Started or AutotrackRuleOutcome.Running)
            {
                // One follow per camera: a second filter's rule has nothing more to start.
                break;
            }
        }
    }

    /// <summary>The wire's word of an outcome, as the log says it.</summary>
    public static string Words(AutotrackRuleOutcome outcome) => outcome switch
    {
        AutotrackRuleOutcome.Started => "started",
        AutotrackRuleOutcome.Running => "skipped (running)",
        AutotrackRuleOutcome.Cooldown => "skipped (cooldown)",
        AutotrackRuleOutcome.Busy => "skipped (ptz-busy)",
        AutotrackRuleOutcome.Off => "skipped (autotrack off)",
        _ => "skipped (nothing there)",
    };

    private void Note(AutotrackRuleFiring firing, string label)
    {
        // The followed track's own updates are no second match: nothing to say.
        if (firing.Outcome == AutotrackRuleOutcome.Running && string.Equals(firing.FollowedTrackId, firing.TrackId, StringComparison.Ordinal))
        {
            return;
        }

        bool say;
        lock (_gate)
        {
            _firings.Add(firing);
            if (_firings.Count > KeptFirings)
            {
                _firings.RemoveAt(0);
            }

            string key = Key(firing.CameraId, firing.TrackId);
            say = !_logged.TryGetValue(key, out AutotrackRuleOutcome before) || before != firing.Outcome;
            _logged[key] = firing.Outcome;
        }

        if (!say || !_logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        if (firing.Outcome == AutotrackRuleOutcome.Running)
        {
            ControlLog.AutotrackRuleKept(_logger, firing.CameraId, firing.FilterId, firing.TrackId, label, firing.FollowedTrackId ?? string.Empty);
        }
        else
        {
            string words = Words(firing.Outcome);
            ControlLog.AutotrackRuleFired(_logger, firing.CameraId, firing.FilterId, firing.TrackId, label, words);
        }
    }

    private void Forget(string cameraId, string trackId)
    {
        lock (_gate)
        {
            _logged.Remove(Key(cameraId, trackId));
        }
    }

    private static string Key(string cameraId, string trackId) => cameraId + "\n" + trackId;
}
