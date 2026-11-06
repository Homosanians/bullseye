using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>Which path the dispatcher sends by (F3).</summary>
public enum NotificationPath
{
    /// <summary>Today's: each user's matrix of triggers, the rules' mutes and Armed.</summary>
    Matrix,

    /// <summary>The subscriptions to filters (R4): the path the box switches to in F5; the matrix path is deleted in F8.</summary>
    Subscriptions,
}

/// <summary>
/// The one place the box chooses its notification path (F3). It stays on the matrix until F5: until then the old routes still write the matrix,
/// the mutes and the rules, which the subscriptions would not see. Before F5 flips it (<c>NotificationPathFlipTests</c> guards this):
/// <list type="number">
/// <item>re-run the copy of the matrix under a new key (<c>subscriptions_from_matrix_2</c>, <see cref="SubscriptionMigration.ResyncKey"/>):
/// the users added since F3's copy, the matrix rows they changed, their mutes, and the rules made or changed since;</item>
/// <item>send the admins' one-time notice of the rules that pushed only while armed (<see cref="SubscriptionMigration.ArmedOnlyNotice"/>, the
/// number in <see cref="SubscriptionMigration.ArmedOnlyKey"/>).</item>
/// </list>
/// </summary>
public static class NotificationPaths
{
    public const NotificationPath Live = NotificationPath.Matrix;
}

/// <summary>A test's choice of path for the host it starts (registered as a service); the box registers none and runs <see cref="NotificationPaths.Live"/>.</summary>
public sealed record NotificationPathChoice(NotificationPath Path);

/// <summary>
/// The subscription path (R4, R7). Only the filters that carry a subscription are checked, in memory against the new or updated
/// event; every other filter costs nothing here.
/// <list type="bullet">
/// <item><b>A system filter</b> notices at the change its trigger names (<see cref="NotificationRules.TriggerOf"/>), as its matrix row did.</item>
/// <item><b>Any other filter</b> notices when the event passes it. A filter made from an alert rule also waits, until F8 retires today's matching,
/// for that rule's match in the event: its notice is worded from the match (the zones, the moment), as today.</item>
/// <item><b>Once per track per subscription</b> (the notice log), and at most once per event, phase, user and channel (the delivery log), so a
/// track two filters match is told once, by the first in the rules' push order.</item>
/// <item>The same gates as today: an active user who may receive it, inside their own camera filter; a public filter tells each subscriber only
/// about cameras in their scope, a private one only its owner. Then the subscription's pause, its quiet hours, its channels, its break (or the
/// camera's), the five-minute window and the hourly cap. There is no Armed (deferred): a rule that pushed only while armed now always does.</item>
/// <item><b>The level</b> is mapped per channel (<see cref="NoticeLevels.ForChannel"/>) and kept in the notice log with the filter's revision.</item>
/// </list>
/// </summary>
public sealed partial class NotificationDispatcher
{
    private readonly NotificationPath _path;
    private readonly SubscriptionStore? _subscriptions;
    private readonly NoticeLogStore? _notices;
    private readonly FilterStore? _filters;
    private readonly ZoneStore? _zones;
    private readonly ObjectStore? _objects;

    private async Task HandleBySubscriptionsAsync(EventChange change, CancellationToken cancellation)
    {
        BoxEvent e = change.Event;
        if (!MayAlert(e))
        {
            return;
        }

        string? changeTrigger = NotificationRules.TriggerOf(change);
        IReadOnlyList<Subscription> subscriptions = _subscriptions!.All();
        if (subscriptions.Count == 0)
        {
            return;
        }

        // R7: only the filters that carry a subscription, each checked once for the change.
        Dictionary<string, Filter> filters = _filters!.All().ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        Lazy<(FilterEvent Event, FilterContext Context)> read = new(() => ReadForFilters(e));
        var noticing = new Dictionary<string, Noticing>(StringComparer.Ordinal);
        foreach (string filterId in subscriptions.Select(subscription => subscription.FilterId).Distinct(StringComparer.Ordinal))
        {
            if (filters.TryGetValue(filterId, out Filter? filter) && NoticingOf(filter, change, changeTrigger, read) is { } found)
            {
                noticing[filterId] = found;
            }
        }

        if (noticing.Count == 0)
        {
            return;
        }

        // The rules' push order, as today: the order their matches came in (AlertData.Rules).
        string[] order = (e.Data.GetValueOrDefault(AlertData.Rules) ?? string.Empty).Split(',');
        int Rank(Subscription subscription) => Array.IndexOf(order, subscription.FilterId) is var at and >= 0 ? at : order.Length;

        string phase = NoticeTexts.PhaseName(change.Phase);
        DateTimeOffset now = _time.GetUtcNow();
        TimeZoneInfo boxZone = _settings.ResolveGlobal().Settings.TimeZone;
        var built = new Dictionary<string, Notice>(StringComparer.Ordinal);
        var cameraMatch = new Dictionary<string, string?>(StringComparer.Ordinal);
        bool pushed = false;
        string? pushedMatch = null;
        foreach (UserRecord user in _accounts.ListUsers())
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (Subscription subscription in subscriptions.Where(subscription => subscription.UserId == user.Id && noticing.ContainsKey(subscription.FilterId)).OrderBy(Rank))
            {
                Filter filter = filters[subscription.FilterId];
                Noticing found = noticing[subscription.FilterId];
                string trigger = found.Trigger;
                if (!MayTell(user, filter, trigger, e.CameraId) || subscription.Paused(now) || subscription.Quiet(now, boxZone) || _notices!.Noticed(e.Id, subscription.Id))
                {
                    continue;
                }

                string? matchId = found.Match;
                if (matchId is null && !NotificationTriggers.IsAlertRule(trigger))
                {
                    // As today: a camera event that alerts is a match of the built-in camera events rule, kept once per event.
                    if (!cameraMatch.TryGetValue(trigger, out matchId))
                    {
                        matchId = CameraEventMatch(trigger, e);
                        cameraMatch[trigger] = matchId;
                    }
                }

                if (!built.TryGetValue(subscription.FilterId, out Notice? baseNotice))
                {
                    baseNotice = await BuildNoticeAsync(trigger, found.Words, change.Phase, cancellation).ConfigureAwait(false);
                    built[subscription.FilterId] = baseNotice;
                }

                var taken = new List<INotificationChannel>();
                foreach (INotificationChannel channel in _channels.Values)
                {
                    if (subscription.On(channel.Name) && channel.UnavailableReason(user) is null && _store.TryBeginDelivery(e.Id, phase, user.Id, channel.Name, now))
                    {
                        taken.Add(channel);
                        _notices.Begin(new NoticeLogRow(now, user.Id, subscription.Id, filter.Id, filter.Revision, e.Id, phase, trigger, channel.Name,
                            NoticeLevels.ForChannel(subscription.Level, channel.Name), DeliveryStates.Sending));
                    }
                }

                if (taken.Count == 0)
                {
                    continue;
                }

                // The subscription's own break, a slot of its own per user, camera and filter (a rule's cooldown); none: the camera's break.
                (TimeSpan breakTime, string? breakScope) = e.CameraId is not { } held || !NotificationTriggers.IsHeldByTheBreak(trigger)
                    ? (TimeSpan.Zero, null)
                    : subscription.Break is { } own ? (own, filter.Id) : (_settings.Resolve(held).Settings.NotificationBreakTime, null);
                CoalesceDecision decision = _coalescer.Offer(user.Id, WindowOf(trigger, e), e.CameraId, now, breakTime, breakScope);
                if (!decision.Send)
                {
                    foreach (INotificationChannel channel in taken)
                    {
                        _store.FinishDelivery(e.Id, phase, user.Id, channel.Name, DeliveryStates.Skipped, null);
                        _notices.Finish(e.Id, phase, user.Id, channel.Name, DeliveryStates.Skipped, now);
                        _held.Add(1);
                    }

                    if (decision.Summarise)
                    {
                        ControlLog.NotificationCapReached(_logger, NoticeCoalescer.MaxPerHour);
                        foreach (INotificationChannel channel in taken)
                        {
                            await SendSummaryAsync(user, channel, cancellation).ConfigureAwait(false);
                        }
                    }

                    continue;
                }

                if (decision.HeldOverCap > 0)
                {
                    ControlLog.NotificationsHeldOverCap(_logger, decision.HeldOverCap);
                }

                Notice notice = NoticeTexts.WithHeld(baseNotice, decision.Folded, decision.HeldInBreak, CameraName(e.CameraId));
                foreach (INotificationChannel channel in taken)
                {
                    string state = await DeliverAsync(user, channel, notice, previousAttempts: 0, cancellation).ConfigureAwait(false);
                    _notices.Finish(e.Id, phase, user.Id, channel.Name, state, _time.GetUtcNow());
                    if (state == DeliveryStates.Sent)
                    {
                        pushed = true;
                        pushedMatch ??= matchId;
                    }
                }
            }
        }

        if (pushed && pushedMatch is not null)
        {
            _matches?.MarkPushed(pushedMatch);
        }
    }

    /// <summary>The retries of the subscription path: each repeats the notice its log row was for, if its subscription still wants it.</summary>
    private async Task DeliverDueBySubscriptionsAsync(CancellationToken cancellation)
    {
        Dictionary<string, Subscription> subscriptions = _subscriptions!.All().ToDictionary(subscription => subscription.Id, StringComparer.Ordinal);
        Dictionary<string, Filter> filters = _filters!.All().ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        foreach (PendingDelivery due in _store.Due(_time.GetUtcNow(), 50))
        {
            cancellation.ThrowIfCancellationRequested();
            DateTimeOffset now = _time.GetUtcNow();
            if (!Enum.TryParse(due.Phase, ignoreCase: true, out EventPhase phase)
                || _notices!.Find(due.EventId, due.Phase, due.UserId, due.Channel) is not { } row
                || !subscriptions.TryGetValue(row.SubscriptionId, out Subscription? subscription)
                || !filters.TryGetValue(row.FilterId, out Filter? filter)
                || _accounts.FindUser(due.UserId) is not { } user
                || !_channels.TryGetValue(due.Channel, out INotificationChannel? channel)
                || _events.Find(due.EventId) is not { } e
                || !MayAlert(e)
                || !MayTell(user, filter, row.Trigger, e.CameraId)
                || subscription.Paused(now)
                || !subscription.On(channel.Name)
                || channel.UnavailableReason(user) is not null)
            {
                _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, null);
                _notices!.Finish(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, now);
                continue;
            }

            Notice notice = await BuildNoticeAsync(row.Trigger, e, phase, cancellation).ConfigureAwait(false);
            _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Sending, null);
            string state = await DeliverAsync(user, channel, notice, due.Attempts, cancellation).ConfigureAwait(false);
            _notices.Finish(due.EventId, due.Phase, due.UserId, due.Channel, state, _time.GetUtcNow());
        }
    }

    /// <summary>What a filter notices of a change: the trigger its notice is worded by, the event as it is worded, and the rule's match.</summary>
    private sealed record Noticing(string Trigger, BoxEvent Words, string? Match);

    /// <summary>
    /// What a filter notices of this change; null when nothing. A system filter: its own trigger, when the change gives it. A filter made from an
    /// alert rule (until F8 retires today's matching): when the event passes the filter and today's matching kept the rule's match on it, worded
    /// from that match (its zones, its moment, its priority), whichever update brought it. Any other: a camera event's row at its start, when the
    /// event passes it (a filter with no wording of its own yet tells nothing; F5 and F6 word them).
    /// </summary>
    private Noticing? NoticingOf(Filter filter, EventChange change, string? changeTrigger, Lazy<(FilterEvent Event, FilterContext Context)> read)
    {
        BoxEvent e = change.Event;
        if (SystemFilters.TriggerOf(filter.BuiltIn) is { } system)
        {
            return system == changeTrigger ? new Noticing(system, e, null) : null;
        }

        if (change.Phase == EventPhase.Ended || !filter.Passes(read.Value.Event, FilterReader.Admin, read.Value.Context))
        {
            return null;
        }

        if (_rules?.Find(filter.Id) is { Builtin: null } rule)
        {
            if (!rule.Push || e.CameraId is null || _matches?.ForEvent(e.Id).FirstOrDefault(row => row.RuleId == rule.Id) is not { } match)
            {
                return null;
            }

            return new Noticing(NotificationTriggers.ForAlertRule(rule.Id), WordedBy(e, match), match.Id);
        }

        return change.Phase == EventPhase.Started && NotificationTriggers.ForCameraEvent(e.Source, e.Kind) is { } row ? new Noticing(row, e, null) : null;
    }

    /// <summary>The event with its alert's words taken from this match, as the ingest wrote them when the match came (<see cref="AlertData"/>).</summary>
    private BoxEvent WordedBy(BoxEvent e, AlertMatchRow match)
    {
        IReadOnlyList<Domain.Analysis.Zone> zones = _zones?.List(match.CameraId) ?? [];
        var data = new Dictionary<string, string>(e.Data, StringComparer.Ordinal)
        {
            [AlertData.Rule] = match.RuleId,
            [AlertData.RuleName] = match.RuleName,
            [AlertData.Priority] = match.Priority,
            [AlertData.Match] = match.Id,
            [AlertData.RuleZoneNames] = string.Join(", ", match.Zones.Select(id => zones.FirstOrDefault(zone => zone.Id == id)?.Name).OfType<string>()),
            [AlertData.RuleTrigger] = match.Trigger,
            [AlertData.RuleAt] = match.Start.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        };
        return e with { Data = data };
    }

    /// <summary>
    /// The gates the matrix path asks before its matrix (<c>Wants</c>), and the filter's own: an active user allowed the trigger, the camera in
    /// their own camera filter; a private filter tells only its owner.
    /// </summary>
    private bool MayTell(UserRecord user, Filter filter, string trigger, string? cameraId)
    {
        if (user.Status != UserStatus.Active || !NotificationRules.MayReceive(user.ToAccessUser(), trigger, cameraId))
        {
            return false;
        }

        if (filter.OwnerUserId is { } owner && owner != user.Id)
        {
            return false;
        }

        return !NotificationTriggers.IsAboutACamera(trigger) || _store.Cameras(user.Id).Contains(cameraId);
    }

    /// <summary>The event as a filter's in-memory form reads it: its data as now, its object as the log holds it, the zones and cameras of the moment.</summary>
    private (FilterEvent Event, FilterContext Context) ReadForFilters(BoxEvent e) => FilterEvents.Read(e, _objects, _zones, _settings);
}

/// <summary>How the host reads one event for the filters' in-memory form (the dispatcher's subscriptions, F3; the rules' reader, F4).</summary>
public static class FilterEvents
{
    /// <summary>The event as a filter's in-memory form reads it: its data as now, its object as the log holds it, the zones and cameras of the moment.</summary>
    public static (FilterEvent Event, FilterContext Context) Read(BoxEvent e, ObjectStore? objectStore, ZoneStore? zoneStore, SettingsStore settingsStore)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(settingsStore);
        var objects = new List<FilterObject>();
        if (objectStore?.FullByEvent(e.Id) is { } row)
        {
            objects.Add(new FilterObject(row.Label, row.MaxScore, row.ZonesEntered ?? [], row.PtzAway));
        }

        var zones = new List<FilterZone>();
        var cameras = new List<FilterCamera>();
        if (e.CameraId is { } camera)
        {
            zones.AddRange((zoneStore?.List(camera) ?? []).Select(zone => new FilterZone(camera, zone.Id, zone.Name)));
            EffectiveSettings settings = settingsStore.Resolve(camera).Settings;
            cameras.Add(new FilterCamera(camera, settings.DetectionEnabled,
                [.. settings.CountedEvents.OfType<CountedEvent>().Select(counted => (EventSourceNames.Name(counted.Source), counted.Kind))]));
        }

        var context = new FilterContext(zones, settingsStore.ResolveGlobal().Settings.TimeZone, cameras);
        return (new FilterEvent(e.Id, e.CameraId, e.Source, e.Kind, e.StartUtc, objects, e.Data), context);
    }

    /// <summary>
    /// The context of a filter's query form over the whole box (F5's feed, Search and preview): every camera's zones of the moment, the box's
    /// clock, and every camera's detector switch and counted events, as <see cref="Read"/> gives them for one camera.
    /// </summary>
    public static FilterContext Box(CameraStore cameraStore, ZoneStore zoneStore, SettingsStore settingsStore)
    {
        ArgumentNullException.ThrowIfNull(cameraStore);
        ArgumentNullException.ThrowIfNull(zoneStore);
        ArgumentNullException.ThrowIfNull(settingsStore);
        var zones = new List<FilterZone>();
        var cameras = new List<FilterCamera>();
        foreach (string camera in cameraStore.List().Select(device => device.Id))
        {
            zones.AddRange(zoneStore.List(camera).Select(zone => new FilterZone(camera, zone.Id, zone.Name)));
            EffectiveSettings settings = settingsStore.Resolve(camera).Settings;
            cameras.Add(new FilterCamera(camera, settings.DetectionEnabled,
                [.. settings.CountedEvents.OfType<CountedEvent>().Select(counted => (EventSourceNames.Name(counted.Source), counted.Kind))]));
        }

        return new FilterContext(zones, settingsStore.ResolveGlobal().Settings.TimeZone, cameras);
    }
}
