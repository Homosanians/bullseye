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

/// <summary>Which path the dispatcher sends by.</summary>
public enum NotificationPath
{
    /// <summary>Today's: each user's matrix of triggers, and the rules' mutes.</summary>
    Matrix,

    /// <summary>The subscriptions to filters: the path the box switches to; the matrix path goes when the old routes do.</summary>
    Subscriptions,
}

/// <summary>
/// The one place the box chooses its notification path: the subscriptions since the switchover. The box takes it only once its re-run has written
/// <see cref="SubscriptionMigration.ResyncKey"/> (<see cref="Alerts.FilterPaths"/>; <c>NotificationPathFlipTests</c>): until then, and while
/// the re-run fails, it stays on the matrix. The switchover built the subscriptions copy's preconditions:
/// <list type="bullet">
/// <item>the re-run of the copy (<see cref="Alerts.Switchover"/>): the users added since, the matrix rows changed since, the mutes as pauses of
/// the muter's own subscription only, and the rules made or changed since, the pending ones included; after it, the old routes' writes keep
/// the subscriptions in step (<see cref="SubscriptionSync"/>);</item>
/// <item>the admins' one-time notice of the rules that pushed only while armed (<see cref="SubscriptionMigration.ArmedOnlyNotice"/>), sent once
/// at the switch and only when there are any;</item>
/// <item>the subscriptions and filters cached by revision (<see cref="FilterCache"/>).</item>
/// </list>
/// </summary>
public static class NotificationPaths
{
    public const NotificationPath Live = NotificationPath.Subscriptions;
}

/// <summary>A test's choice of path for the host it starts (registered as a service), taken as it is; the box registers none and runs <see cref="NotificationPaths.Live"/>.</summary>
public sealed record NotificationPathChoice(NotificationPath Path);

/// <summary>
/// The subscription path. Only the filters that carry a subscription are checked, in memory against the new or updated
/// event; every other filter costs nothing here.
/// <list type="bullet">
/// <item><b>A system filter</b> notices at the change its trigger names (<see cref="NotificationRules.TriggerOf"/>), as its matrix row did.</item>
/// <item><b>Any other filter</b> notices when the event passes it. A filter made from an alert rule also waits, until today's matching is retired,
/// for that rule's match in the event: its notice is worded from the match (the zones, the moment), as today.</item>
/// <item><b>Once per track per subscription</b> (the notice log), and at most once per event, phase, user and channel (the delivery log), so a
/// track two filters match is told once, by the first in the rules' push order.</item>
/// <item>The same gates as today: an active user who may receive it, inside their own camera filter; a public filter tells each subscriber only
/// about cameras in their scope, a private one only its owner. Then the subscription's pause, the user's delivery settings
/// (<see cref="DeliverySettings"/>: pause all, quiet hours, each level's channels, read on the subscription's own level; a held or paused notice
/// is logged with its outcome and never sent, and counts as the track's one notice), its channels, its break (or the camera's), the five-minute
/// window and the hourly cap. There is no Armed (removed): a rule that pushed only while armed now always does.</item>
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
    private readonly Alerts.FilterPaths? _paths;
    private readonly FilterCache? _cache;
    private readonly Alerts.EventRules? _eventRules;
    private int _armedOnlyAsked;

    private readonly DeliverySettingsStore? _delivery;
    private readonly DeliveryPipeline _pipeline;

    /// <summary>The modules' lists: a list match's list name and cooldown; null: no list match is told.</summary>
    public ListStore? Lists { get; init; }

    /// <summary>
    /// Who reads each module's lists beyond its feature (PR 458): a list's notice names who matched, so a user its module's rule
    /// refuses is told nothing of it. Null: no module has a rule of its own.
    /// </summary>
    public Modules.ListReaders? ListReaders { get; init; }

    /// <summary>The people and things the modules know: whose rule says who is told of one, and the name a notice gives it; null: none is known.</summary>
    public IdentityStore? Identities { get; init; }

    /// <summary>The lists' cooldowns; null: no list match is held.</summary>
    public ListCooldowns? Cooldowns { get; init; }

    /// <summary>The modules: whose read a list match is, for the address of its crop; null: a list match's notice has no picture.</summary>
    public Bullseye.Control.Host.Modules.ModuleRegistry? Registry { get; init; }

    /// <summary>What a <c>describes</c> condition reads: a sentence's kept vectors and an object's best score; null: none passes.</summary>
    public SmartSearch.FilterVectors? Vectors { get; init; }

    private readonly Lock _listGate = new();

    /// <summary>
    /// What the cooldown decided for each (event, list) lately: a later change of the same track (a better read) asks again and gets the same
    /// answer, so one track is held or counted once. Forgotten after the longest break a camera may have.
    /// </summary>
    private readonly Dictionary<(string Event, string List), (ListCooldownDecision Decision, DateTimeOffset At)> _listDecided = [];

    /// <summary>Whether the module of that id is on now: a filter of a module that is off tells no one.</summary>
    private readonly Func<string, bool> _moduleOn;

    /// <summary>Every channel the box sends by, in the grid's order: what the pipeline chooses among.</summary>
    private IReadOnlyList<string> ChannelNames => Api.DeliveryApi.ChannelsOf(_channels.Values);

    /// <summary>The user's delivery settings (channels per level, quiet hours, pause all); the defaults, today's behaviour, without a store.</summary>
    private DeliverySettings DeliveryOf(string userId) => _delivery?.Of(userId) ?? DeliverySettings.Default;

    /// <summary>The path notices go by now: the configured one, taken by the box only once the switch's re-run ran.</summary>
    public NotificationPath Path => _paths?.Notifications ?? _path;

    /// <summary>
    /// The subscriptions and filters as of now: from the cache when there is one (read again only when they changed). Each subscription is
    /// at the level it goes at now: its filter's urgency with its nudge, so every step of the pipeline, the notice log and the
    /// critical guarantee read that one level.
    /// </summary>
    private (IReadOnlyList<Subscription> Subscriptions, IReadOnlyDictionary<string, Filter> Filters) Subscribed()
    {
        if (_cache is not null)
        {
            FilterSnapshot snapshot = _cache.Current();
            return (Effective(snapshot.Subscriptions, snapshot.Rules), snapshot.Filters);
        }

        // Without the cache (a test's dispatcher) there are no rules on filters to read: every filter is normal.
        return (Effective(_subscriptions!.All(), []), _filters!.All().ToDictionary(filter => filter.Id, StringComparer.Ordinal));
    }

    /// <summary>The subscriptions at the level they go at now (<see cref="Urgencies.Effective"/>).</summary>
    private static List<Subscription> Effective(IReadOnlyList<Subscription> subscriptions, IReadOnlyList<FilterRule> rules) =>
        [.. subscriptions.Select(subscription => Urgencies.Effective(subscription, FilterRuleReader.UrgencyOf(rules, subscription.FilterId)))];

    /// <summary>One subscription at the level it goes at now, read from the cache's rules (the test notice's route).</summary>
    internal Subscription EffectiveOne(Subscription subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        IReadOnlyList<FilterRule> rules = _cache is not null ? _cache.Current().Rules : [];
        return Urgencies.Effective(subscription, FilterRuleReader.UrgencyOf(rules, subscription.FilterId));
    }

    /// <summary>
    /// The event with its urgency read from the rules' verdict once events' urgency comes from the rules on filters (the notice's
    /// "Critical:"): an alert's words say critical when the verdict holds its rule's filter and that filter's urgency rule is critical, as
    /// before its match's urgency did. Unchanged on today's path, and for an event with no alert words.
    /// </summary>
    private BoxEvent WithVerdict(BoxEvent e)
    {
        if (_eventRules is not { Path: Alerts.RulePath.FilterRules } rules || !AlertData.HasUrgency(e.Data) || e.Data.GetValueOrDefault(AlertData.Rule) is not { } rule)
        {
            return e;
        }

        string urgency = Alerts.EventRules.CriticalBy(rules.NoteFull(e), rule) ? "critical" : "normal";
        return e.Data.GetValueOrDefault(AlertData.Urgency) == urgency ? e : e with { Data = new Dictionary<string, string>(e.Data, StringComparer.Ordinal) { [AlertData.Urgency] = urgency } };
    }

    /// <summary>
    /// The admins' one-time notice at the switch, that N subscriptions used to notify only while armed and now always do (owner): once, when the
    /// box goes by subscriptions, and only when N &gt; 0. Every active admin, on every channel that can reach them; a failure is logged, not retried.
    /// </summary>
    public async Task TellArmedOnlyAsync(CancellationToken cancellation)
    {
        if (_paths is null || Path != NotificationPath.Subscriptions || Interlocked.Exchange(ref _armedOnlyAsked, 1) != 0 || _paths.ArmedOnlyPending() is not { } count)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        var notice = new Notice("armed-only", "armed-only", "armed-only", null, "Armed no longer holds notifications", SubscriptionMigration.ArmedOnlyNotice(count),
            "#/events/notifications", now);
        foreach (UserRecord admin in _accounts.ListUsers().Where(user => user.Role == Role.Admin && user.Status == UserStatus.Active))
        {
            // Told per admin, marked before the send: a stop leaves the others for the next start, and no one is told twice.
            if (cancellation.IsCancellationRequested)
            {
                return;
            }

            if (!_paths.TakeArmedOnlyFor(admin.Id))
            {
                continue;
            }

            foreach (INotificationChannel channel in _channels.Values.Where(channel => channel.UnavailableReason(admin) is null))
            {
                try
                {
                    using var limit = new CancellationTokenSource(SendLimit, _time);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
                    await channel.DeliverAsync(admin, notice, linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    return;
                }
#pragma warning disable CA1031 // The notice is told once; a channel that fails is logged and not tried again.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    ControlLog.ArmedOnlyNoticeFailed(_logger, channel.Name, error.GetType().Name);
                }
            }
        }

        if (!cancellation.IsCancellationRequested)
        {
            _paths.ArmedOnlyDone(count);
        }
    }

    private async Task HandleBySubscriptionsAsync(EventChange change, CancellationToken cancellation)
    {
        BoxEvent e = change.Event;
        if (!MayAlert(e))
        {
            return;
        }

        string? changeTrigger = NotificationRules.TriggerOf(change);
        (IReadOnlyList<Subscription> subscriptions, IReadOnlyDictionary<string, Filter> filters) = Subscribed();
        if (subscriptions.Count == 0)
        {
            return;
        }

        // Only the filters that carry a subscription, each checked once for the change.
        Lazy<(FilterEvent Event, FilterContext Context)> read = new(() => ReadForFilters(e));
        Lazy<StoredVerdict?> verdict = new(() => _eventRules is { Path: Alerts.RulePath.FilterRules } rules ? rules.NoteFull(e) : null);
        var noticing = new Dictionary<string, Noticing>(StringComparer.Ordinal);
        foreach (string filterId in subscriptions.Select(subscription => subscription.FilterId).Distinct(StringComparer.Ordinal))
        {
            // The module is asked last: only of a filter of its own that the change passed.
            if (filters.TryGetValue(filterId, out Filter? filter) && NoticingOf(filter, change, changeTrigger, read, verdict) is { } found
                && (filter.Module is not { } module || _moduleOn(module)))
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

        DateTimeOffset now = _time.GetUtcNow();
        TimeZoneInfo boxZone = _settings.ResolveGlobal().Settings.TimeZone;
        var built = new Dictionary<string, Notice>(StringComparer.Ordinal);
        var cameraMatch = new Dictionary<string, string?>(StringComparer.Ordinal);
        var cut = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool aRead = ReaderOf(e) is not null;
        bool pushed = false;
        string? pushedMatch = null;
        foreach (UserRecord user in _accounts.ListUsers())
        {
            cancellation.ThrowIfCancellationRequested();
            DeliverySettings delivery = DeliveryOf(user.Id);
            TimeZoneInfo? userZone = SettingTimeZones.Find(delivery.TimeZone);

            // The delivery pipeline plans each subscription's notice by its own level: the level's channels in the user's
            // Settings or the subscription's visible override, quiet hours and pause, any module's steps, and the critical guarantee. The ones
            // that go are told first, in the rules' push order, so a held or paused notice never takes the channel from one that goes.
            var mine = new List<(Subscription Subscription, DeliveryPlan Plan)>();
            foreach (Subscription subscription in subscriptions.Where(subscription => subscription.UserId == user.Id && noticing.ContainsKey(subscription.FilterId)).OrderBy(Rank))
            {
                Filter filter = filters[subscription.FilterId];
                Noticing about = noticing[subscription.FilterId];
                bool may = about.ForCameraViewers
                    ? MayTellViewer(user, about, subscriptions, filters)
                    : MayTell(user, filter, about.Trigger, e.CameraId) && ReadsItsMatch(user, filter, about.Trigger, e, read, cut);

                // A camera offline subscription tells a viewer of a group's start and of its end: once each, not once for the event.
                bool noticed = about.ForCameraViewers
                    ? _notices!.Noticed(e.Id, subscription.Id, NoticeTexts.PhaseName(about.Phase ?? change.Phase))
                    : _notices!.Noticed(e.Id, subscription.Id);
                if (may && !subscription.Paused(now) && !noticed
                    && !(about.Detection is { } detection && _notices.Noticed(detection, subscription.Id)))
                {
                    mine.Add((subscription, _pipeline.Plan(new DeliveryRequest(user.Id, subscription, filter, subscription.Level, e, now, delivery, userZone, boxZone, ChannelNames))));
                }
            }

            // Critical before the rest of those that go, then the ones about someone the filter names: a notice the camera's break holds must
            // never take the channel from one it does not hold.
            foreach ((Subscription subscription, DeliveryPlan plan) in mine
                .OrderBy(one => NoticeDeliveries.Goes(one.Plan.Outcome) ? 0 : 1)
                .ThenBy(one => Urgencies.TimingLevel(one.Subscription, one.Subscription.Level) == NoticeLevel.Critical ? 0 : 1)
                .ThenBy(one => AboutFor(user, filters[one.Subscription.FilterId], e) is null ? 1 : 0))
            {
                Filter filter = filters[subscription.FilterId];
                Noticing found = noticing[subscription.FilterId];
                EventPhase told = found.Phase ?? change.Phase;
                string phase = NoticeTexts.PhaseName(told);
                string trigger = found.Trigger;
                NoticeDelivery decided = plan.Outcome;

                // One push per track, whichever of the user's filters told it: what a module added, a zone after it, or a surer read of the
                // same pass never repeats one, unless that read names someone else than before. A channel that already told this user of the
                // event is left out.
                HashSet<string> toldOn = told == EventPhase.Enriched || aRead && change.Phase == EventPhase.Updated && !NamesAnew(user, filter, trigger, change)
                    ? [.. _notices!.ForEvent(e.Id, user.Id, 200).Where(row => row.Result is DeliveryStates.Sent or DeliveryStates.Sending or DeliveryStates.Pending).Select(row => row.Channel)]
                    : [];
                bool Reachable(INotificationChannel channel) =>
                    plan.Channels.Contains(channel.Name, StringComparer.Ordinal) && channel.UnavailableReason(user) is null;
                bool Wanted(INotificationChannel channel) => Reachable(channel) && !toldOn.Contains(channel.Name);

                if (_channels.Values.Any(Reachable) && !_channels.Values.Any(Wanted))
                {
                    continue;
                }

                if (!_channels.Values.Any(Wanted))
                {
                    // No channel of the level can reach the user (none on, no device, no address): the notice never vanishes, it is
                    // logged as reaching no one, once per track, with which of the two it was.
                    string why = _channels.Values.Any(channel => plan.Channels.Contains(channel.Name, StringComparer.Ordinal))
                        ? NoticeReasons.NotSetUp : NoticeReasons.ChannelsOff;
                    _notices!.Begin(new NoticeLogRow(now, user.Id, subscription.Id, filter.Id, filter.Revision, e.Id, phase, trigger, DeliveryStates.NoChannel,
                        subscription.Level, DeliveryStates.NoChannel, NoticeDelivery.NoChannel, new NoticeReason(why)));
                    continue;
                }

                if (!NoticeDeliveries.Goes(decided))
                {
                    // Held (a normal notice in quiet hours) or paused (all paused): logged, never sent; one notice per track as ever.
                    foreach (INotificationChannel channel in _channels.Values.Where(Wanted))
                    {
                        if (_store.TryBeginDelivery(e.Id, phase, user.Id, channel.Name, now))
                        {
                            _store.FinishDelivery(e.Id, phase, user.Id, channel.Name, DeliveryStates.Skipped, null);
                            _notices!.Begin(new NoticeLogRow(now, user.Id, subscription.Id, filter.Id, filter.Revision, e.Id, phase, trigger, channel.Name,
                                NoticeLevels.ForChannel(subscription.Level, channel.Name), DeliveryStates.Skipped, decided));
                        }
                    }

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

                // Cameras down together, told to someone who is not an admin: only the cameras they may see.
                (string builtKey, BoxEvent words) = found.ForCameraViewers
                    ? GroupWordsFor(user, found.Words, subscription.FilterId)
                    : (subscription.FilterId, found.Words);
                if (!built.TryGetValue(builtKey, out Notice? baseNotice))
                {
                    baseNotice = await BuildNoticeAsync(trigger, words, told, cancellation).ConfigureAwait(false);
                    built[builtKey] = baseNotice;
                }

                // The channels no notice of this change went by. Of a module's read, one another filter's break held is still free: a filter that is
                // held never keeps another from telling who came. A send that a restart cut off is not: it may have reached them. A detection's
                // channel is its first notice's, held or not, as the alert rules always had it.
                INotificationChannel[] free = [.. _channels.Values.Where(channel => Wanted(channel)
                    && (_store.StateOf(e.Id, phase, user.Id, channel.Name) is null
                        || aRead && _notices!.Find(e.Id, phase, user.Id, channel.Name) is { } logged && NoticeReasons.HeldBack(logged)))];
                if (free.Length == 0)
                {
                    continue;
                }

                NoticeLogRow LogOf(INotificationChannel channel, string result, NoticeReason? reason = null) => new(now, user.Id, subscription.Id, filter.Id,
                    filter.Revision, e.Id, phase, trigger, channel.Name, NoticeLevels.ForChannel(subscription.Level, channel.Name), result, decided, reason);

                // The subscription's own break, a slot of its own per user, camera and filter (a rule's cooldown); none: the camera's break.
                // A critical notice is held by neither break, nor by the window or the cap: read on the subscription's own
                // level, as the critical guarantee reads it.
                (TimeSpan breakTime, string? breakScope) = e.CameraId is not { } held || !NotificationTriggers.IsHeldByTheBreak(trigger)
                    ? (TimeSpan.Zero, null)
                    : subscription.Break is { } own ? (own, filter.Id) : (_settings.Resolve(held).Settings.NotificationBreakTime, null);
                bool critical = Urgencies.TimingLevel(subscription, subscription.Level) == NoticeLevel.Critical;
                CoalesceDecision decision = _coalescer.Offer(user.Id, WindowOf(trigger, e), e.CameraId, now, breakTime, breakScope, critical, AboutFor(user, filter, e), aRead ? e.Id : null);
                if (!decision.Send)
                {
                    // Logged for the first filter that is held; one that tells after all takes the channel and the log's row over.
                    NoticeReason? heldBy = NoticeReason.Of(decision, breakTime);
                    foreach (INotificationChannel channel in free.Where(channel => _store.TryBeginDelivery(e.Id, phase, user.Id, channel.Name, now)))
                    {
                        _store.FinishDelivery(e.Id, phase, user.Id, channel.Name, DeliveryStates.Skipped, null);
                        _notices!.Begin(LogOf(channel, DeliveryStates.Skipped, heldBy));
                        _held.Add(1);
                    }

                    if (decision.Summarise)
                    {
                        ControlLog.NotificationCapReached(_logger, NoticeCoalescer.MaxPerHour);
                        foreach (INotificationChannel channel in free)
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

                Notice worded = found.ForCameraViewers ? baseNotice : WordsOfWho(baseNotice, trigger, e, filter, user);
                Notice notice = NoticeTexts.WithHeld(worded, decision.Folded, decision.HeldInBreak + found.Held, CameraName(e.CameraId)) with { Silent = decided == NoticeDelivery.Silent };
                foreach (INotificationChannel channel in free.Where(channel => _store.TryBeginDelivery(e.Id, phase, user.Id, channel.Name, now, overHeld: true)))
                {
                    _notices!.Begin(LogOf(channel, DeliveryStates.Sending));
                    string state = await DeliverAsync(user, channel, notice, previousAttempts: 0, cancellation).ConfigureAwait(false);
                    _notices!.Finish(e.Id, phase, user.Id, channel.Name, state, _time.GetUtcNow());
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
        (IReadOnlyList<Subscription> all, IReadOnlyDictionary<string, Filter> filters) = Subscribed();
        Dictionary<string, Subscription> subscriptions = all.ToDictionary(subscription => subscription.Id, StringComparer.Ordinal);
        foreach (PendingDelivery due in _store.Due(_time.GetUtcNow(), 50))
        {
            cancellation.ThrowIfCancellationRequested();
            DateTimeOffset now = _time.GetUtcNow();
            if (_notices!.Find(due.EventId, due.Phase, due.UserId, due.Channel) is null && Enum.TryParse(due.Phase, ignoreCase: true, out EventPhase _))
            {
                // Taken by the matrix before the switch (no notice log row): finished on the matrix's terms, never dropped.
                await RetryByMatrixAsync(due, cancellation).ConfigureAwait(false);
                continue;
            }

            if (!Enum.TryParse(due.Phase, ignoreCase: true, out EventPhase phase)
                || _notices!.Find(due.EventId, due.Phase, due.UserId, due.Channel) is not { } row
                || !subscriptions.TryGetValue(row.SubscriptionId, out Subscription? subscription)
                || !filters.TryGetValue(row.FilterId, out Filter? filter)
                || _accounts.FindUser(due.UserId) is not { } user
                || !_channels.TryGetValue(due.Channel, out INotificationChannel? channel)
                || _events.Find(due.EventId) is not { } e
                || !MayAlert(e)
                || !MayTell(user, filter, row.Trigger, e.CameraId)
                || !ReadsItsMatch(user, filter, row.Trigger, e, new Lazy<(FilterEvent Event, FilterContext Context)>(() => ReadForFilters(e)), [])
                || subscription.Paused(now)
                || channel.UnavailableReason(user) is not null)
            {
                _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, null);
                _notices!.Finish(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, now, reason: new NoticeReason(NoticeReasons.RetryDropped));
                continue;
            }

            // The pipeline as it is now: a retry that falls in quiet hours or a pause, or whose channel is no longer chosen, is held as a new
            // notice would be.
            DeliverySettings delivery = DeliveryOf(user.Id);
            DeliveryPlan plan = _pipeline.Plan(new DeliveryRequest(user.Id, subscription, filter, subscription.Level, e, now, delivery,
                SettingTimeZones.Find(delivery.TimeZone), _settings.ResolveGlobal().Settings.TimeZone, ChannelNames));
            NoticeDelivery decided = plan.Outcome;
            if (!plan.Channels.Contains(channel.Name, StringComparer.Ordinal) || !NoticeDeliveries.Goes(decided))
            {
                _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, null);
                // Held or paused says why in its delivery; a channel no longer chosen is a retry no longer wanted.
                _notices.Finish(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, now,
                    NoticeDeliveries.Goes(decided) ? null : decided, NoticeDeliveries.Goes(decided) ? new NoticeReason(NoticeReasons.RetryDropped) : null);
                continue;
            }

            // A retry is worded for its recipient as the first try was: a face's person only to one who may see it now.
            Notice notice = WordsOfWho(await BuildNoticeAsync(row.Trigger, e, phase, cancellation).ConfigureAwait(false), row.Trigger, e, filter, user)
                with
            { Silent = decided == NoticeDelivery.Silent };
            _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Sending, null);
            string state = await DeliverAsync(user, channel, notice, due.Attempts, cancellation).ConfigureAwait(false);
            _notices.Finish(due.EventId, due.Phase, due.UserId, due.Channel, state, _time.GetUtcNow(), decided);
        }
    }

    /// <summary>
    /// What a filter notices of a change: the trigger its notice is worded by, the event as it is worded, and the rule's match. A list match
    /// also carries how many matches its list's cooldown held since its last push.
    /// </summary>
    private sealed record Noticing(string Trigger, BoxEvent Words, string? Match, int Held = 0)
    {
        /// <summary>For a module's read told as its object: its detection event, whose notice to a subscription stands for the read's.</summary>
        public string? Detection { get; init; }

        /// <summary>The phase the notice is delivered under; null for the change's own.</summary>
        public EventPhase? Phase { get; init; }

        /// <summary>
        /// Cameras down together noticed by the camera offline filter (owner, PR 398): for anyone, admin or not, told of camera offline
        /// who would not be told of the group by its own row, as they were told of each camera before groups. Worded with only the cameras they
        /// may see.
        /// </summary>
        public bool ForCameraViewers { get; init; }
    }

    /// <summary>
    /// Someone told of cameras down together through their camera offline subscription: active; with no subscription of their own to the group's
    /// row for this notice; and allowed to see at least one camera the notice names (its end: one that came back).
    /// </summary>
    private bool MayTellViewer(UserRecord user, Noticing about, IReadOnlyList<Subscription> subscriptions, IReadOnlyDictionary<string, Filter> filters)
    {
        if (user.Status != UserStatus.Active)
        {
            return false;
        }

        string own = SystemFilters.IdOf(about.Trigger);
        if (filters.ContainsKey(own) && subscriptions.Any(subscription => subscription.UserId == user.Id && subscription.FilterId == own))
        {
            return false;
        }

        List<string> visible = VisibleMembers(user, about.Words);
        return about.Trigger == NotificationTriggers.CamerasDownTogetherEnded
            ? NoticeTexts.BackOf(about.Words).Exists(camera => visible.Contains(camera, StringComparer.Ordinal))
            : visible.Count > 0;
    }

    /// <summary>The group's cameras the user may be told an offline of: those they may see, among the cameras they hear about.</summary>
    private List<string> VisibleMembers(UserRecord user, BoxEvent group)
    {
        User access = user.ToAccessUser();
        CameraScope heard = _store.Cameras(user.Id);
        return [.. (group.Data.GetValueOrDefault(HealthData.Members) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(camera => NotificationRules.MayReceive(access, NotificationTriggers.CameraOffline, camera) && heard.Contains(camera))];
    }

    /// <summary>The group as a viewer reads it: only the cameras they may see, and what those lost; keyed by them, so viewers who see alike share one notice.</summary>
    private (string Key, BoxEvent Words) GroupWordsFor(UserRecord user, BoxEvent group, string filterId)
    {
        List<string> visible = VisibleMembers(user, group);
        var data = new Dictionary<string, string>(group.Data, StringComparer.Ordinal) { [HealthData.Members] = string.Join(",", visible) };
        if (group.Data.GetValueOrDefault(HealthData.MemberLost) is { } lost)
        {
            data[HealthData.MemberLost] = string.Join(",", lost.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Where(item => visible.Contains(item[..Math.Max(0, item.LastIndexOf(':'))], StringComparer.Ordinal)));
        }

        return (filterId + "\u0001" + string.Join(",", visible), group with { Data = data });
    }

    /// <summary>
    /// What a filter notices of this change; null when nothing. A system filter: its own trigger, when the change gives it. A filter made from an
    /// alert rule (until today's matching is retired): when the event passes the filter and today's matching kept the rule's match on it, worded
    /// from that match (its zones, its moment, its priority), whichever update brought it. Any other: a camera event's row at its start, when the
    /// event passes it (a filter with no wording of its own yet tells nothing until its wording is added).
    /// </summary>
    private Noticing? NoticingOf(Filter filter, EventChange change, string? changeTrigger, Lazy<(FilterEvent Event, FilterContext Context)> read, Lazy<StoredVerdict?> verdict)
    {
        BoxEvent e = change.Event;
        if (SystemFilters.TriggerOf(filter.BuiltIn) is { } system)
        {
            if (system == NotificationTriggers.CameraOffline && e.Source == EventSources.System && e.Kind == SystemEventKinds.CamerasDownTogether)
            {
                // A group, told through camera offline: its start; a camera joining it (as the start, for whom it is their first camera); its end.
                bool cleared = e.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty).Length > 0;
                return change.Phase switch
                {
                    EventPhase.Started => new Noticing(NotificationTriggers.CamerasDownTogether, e, null) { ForCameraViewers = true },
                    EventPhase.Updated when change.NewFacts.Contains(HealthData.Members) && !cleared =>
                        new Noticing(NotificationTriggers.CamerasDownTogether, e, null) { ForCameraViewers = true, Phase = EventPhase.Started },
                    EventPhase.Ended when changeTrigger == NotificationTriggers.CamerasDownTogetherEnded =>
                        new Noticing(NotificationTriggers.CamerasDownTogetherEnded, e, null) { ForCameraViewers = true },
                    _ => null,
                };
            }

            return system == changeTrigger ? new Noticing(system, e, null) : null;
        }

        if (change.Phase == EventPhase.Ended || !filter.Passes(read.Value.Event, FilterReader.Admin, read.Value.Context))
        {
            return null;
        }

        // A read of old footage tells no one, whatever the filter asks of it: a list, a name, its text or an unknown face.
        if (e.Data.GetValueOrDefault(ListMatchCondition.QuietKey) == "true")
        {
            return null;
        }

        // A read on one of the filter's lists is told as a list match; any other event it passes (an OR group's person) as ever.
        if (filter.Conditions is { } conditions && ListMatchCondition.Named(conditions.All) is { Count: > 0 } named
            && ListMatchCondition.Matched(e.Data).Any(id => named.Contains(id, StringComparer.Ordinal)))
        {
            return ListNoticing(named, change, read.Value);
        }

        // A read of someone known is told by their name by any filter that asks who was seen, whichever branch it passed by and whether or not the
        // filter names them: so one that is not sure, or is of old footage, tells no one, as a list's does.
        if (WhoIn(filter, e) is not null && ReadAlerting.RefusesName(read.Value.Event, read.Value.Context))
        {
            return null;
        }

        if (_rules?.Find(filter.Id) is { Builtin: null } rule)
        {
            if (!rule.Push || e.CameraId is null || _matches?.ForEvent(e.Id).FirstOrDefault(row => row.RuleId == rule.Id) is not { } match)
            {
                return null;
            }

            return new Noticing(NotificationTriggers.ForAlertRule(rule.Id), WordedBy(e, match, verdict), match.Id);
        }

        if (NotificationTriggers.ForCameraEvent(e.Source, e.Kind) is { } row)
        {
            // A filter that needs nothing from a module is told at the event's start. One that asks what a module adds to the event is told at
            // the first change it passes once the event has been enriched: the enrichment itself, or a zone entered after it. The notice log
            // tells each subscription of one event once, so "person OR red top", told at the start, is not told again.
            return change.Phase == EventPhase.Started ? new Noticing(row, e, null) : EnrichedNoticing(filter, change, row, read.Value);
        }

        // A module's read (one event per track, revised as surer reads come) passed by a filter that reads it is told as its object's
        // detection would be, at the first change it passes; the notice log tells each subscription of one event once, so a later revision
        // never tells it again. A subscription the notice log shows was told of the track's detection ("person OR red top") is not told of its
        // read as well (Detection), so one track is one notice; one never told of it (a zone entered later, a filter changed since) is.
        return filter.Conditions is { ReadsARead: true } && read.Value.Event.ReadObjects is [{ } about, ..]
            && NotificationTriggers.ForCameraEvent(e.Source, about.Label) is { } label
            ? new Noticing(label, e, null) { Detection = DetectionOf(e) }
            : null;
    }

    /// <summary>
    /// What a filter that asks for a module's results notices of an update of an event it passes now. Nothing for a re-index, or a result that
    /// came long after its track (<see cref="EventEnrichment.MayTell"/>), and nothing when the detection alone already passed at its start: that
    /// was its notice, told then, or held then by a pause. Otherwise the enrichment tells it, or, once enriched, a zone the track has just
    /// entered, when that zone is what made the filter pass.
    /// </summary>
    private Noticing? EnrichedNoticing(Filter filter, EventChange change, string trigger, (FilterEvent Event, FilterContext Context) read)
    {
        BoxEvent e = change.Event;
        if (change.Phase != EventPhase.Updated || filter.Conditions is not { ReadsEnrichment: true } || !EventEnrichment.Has(e.Data)
            || !EventEnrichment.MayTell(e, _time.GetUtcNow()) || filter.Passes(AtItsStart(read.Event), FilterReader.Admin, read.Context))
        {
            return null;
        }

        return change.Enrichment || ZoneMadeTheMatch(filter, change, read)
            ? new Noticing(trigger, e, null) { Phase = EventPhase.Enriched }
            : null;
    }

    /// <summary>Whether the filter would not pass the event without the zones this update brought news of.</summary>
    private static bool ZoneMadeTheMatch(Filter filter, EventChange change, (FilterEvent Event, FilterContext Context) read)
    {
        string[] facts = [.. change.NewFacts.Where(fact => fact.StartsWith(EventFacts.ZonePrefix, StringComparison.Ordinal))];
        if (facts.Length == 0)
        {
            return false;
        }

        string[] zones = [.. facts.Select(fact => fact[EventFacts.ZonePrefix.Length..])];
        FilterEvent without = read.Event with
        {
            Objects = [.. read.Event.Objects.Select(o => o with { ZonesEntered = [.. o.ZonesEntered.Except(zones, StringComparer.Ordinal)] })],
            Data = read.Event.Data.Where(fact => !facts.Contains(fact.Key, StringComparer.Ordinal)).ToDictionary(fact => fact.Key, fact => fact.Value, StringComparer.Ordinal),
        };
        return !filter.Passes(without, FilterReader.Admin, read.Context);
    }

    /// <summary>
    /// The event as its detection stood at its start, as far as the log can say: no module's results, no facts gathered since and no zone
    /// entered yet (the first step's zones may be those of a much later moment, so a zone is always taken as news).
    /// </summary>
    private static FilterEvent AtItsStart(FilterEvent e) =>
        e with
        {
            ObjectId = null,
            Objects = [.. e.Objects.Select(o => o with { ZonesEntered = [] })],
            Data = e.Data.Where(fact => !EventEnrichment.IsKey(fact.Key) && !EventFacts.IsFact(fact.Key)).ToDictionary(fact => fact.Key, fact => fact.Value, StringComparer.Ordinal),
        };

    /// <summary>The id of the detection event of the object a read is about; null when there is none apart from the read.</summary>
    private string? DetectionOf(BoxEvent read) =>
        read.Data.TryGetValue(FilterEvent.ObjectKey, out string? objectId) && _objects?.Find(objectId)?.EventId is { } detectionId && detectionId != read.Id
            ? detectionId
            : null;

    /// <summary>
    /// What a filter with a <c>list_match</c> notices: a read on one of its lists, at the read's first change, at each better
    /// read after and when a live look says again what was held quiet, never a low read. The first of its lists the read is on whose
    /// cooldown lets it through (per list, identity and camera, <see cref="ListCooldowns"/>) words the notice; when every one holds it,
    /// nothing. The camera's break never holds it.
    /// </summary>
    private Noticing? ListNoticing(IReadOnlyList<string> named, EventChange change, (FilterEvent Event, FilterContext Context) read)
    {
        BoxEvent e = change.Event;

        // An OR filter ("a car OR on list X") passes by its other branch: the list notice itself must still refuse a read no calibrated reader made.
        if (Lists is null || ReadAlerting.Refuses(read.Event, read.Context) || e.CameraId is not { } camera
            || change.Phase == EventPhase.Updated && !change.NewFacts.Contains(Tier2.EnrichmentIngest.EnrichmentData) && !change.NewFacts.Contains(ListMatchCondition.DataKey)
                && !change.GoneFacts.Contains(ListMatchCondition.QuietKey)
            || e.Data.GetValueOrDefault(Tier2.EnrichmentIngest.LowData) == "true")
        {
            return null;
        }

        IReadOnlyDictionary<string, string> identities = ListMatchCondition.Identities(e.Data);
        foreach (string listId in ListMatchCondition.Matched(e.Data).Where(id => named.Contains(id, StringComparer.Ordinal)))
        {
            if (identities.TryGetValue(listId, out string? identity) && Lists.Get(listId) is { } list && ListDecision(e.Id, list, identity, camera) is { Push: true } decided)
            {
                return new Noticing(NotificationTriggers.ForListMatch(listId), e, null, decided.Held);
            }
        }

        return null;
    }

    /// <summary>
    /// The cooldown's answer for this list on this event: asked once per (event, list); the list's own cooldown, else its module's setting for
    /// its lists (its manifest's <c>tier2.listCooldown</c>), else the camera's break.
    /// </summary>
    private ListCooldownDecision ListDecision(string eventId, IdentityList list, string identityId, string cameraId)
    {
        DateTimeOffset now = _time.GetUtcNow();
        lock (_listGate)
        {
            foreach ((string, string) old in _listDecided.Where(pair => now - pair.Value.At >= NoticeCoalescer.LongestBreak || now < pair.Value.At).Select(pair => pair.Key).ToList())
            {
                _listDecided.Remove(old);
            }

            if (_listDecided.TryGetValue((eventId, list.Id), out (ListCooldownDecision Decision, DateTimeOffset At) kept))
            {
                return kept.Decision;
            }

            EffectiveSettings settings = _settings.Resolve(cameraId).Settings;
            TimeSpan cooldown = list.Cooldown ?? ModuleListCooldown(list.Module, settings) ?? settings.NotificationBreakTime;
            ListCooldownDecision decision = Cooldowns?.Offer(list.Id, identityId, cameraId, now, cooldown) ?? new ListCooldownDecision(true, 0);
            _listDecided[(eventId, list.Id)] = (decision, now);
            return decision;
        }
    }

    /// <summary>The break a module sets for its lists without one of their own (<see cref="Domain.Modules.ModuleTier2.ListCooldown"/>); null for none.</summary>
    private TimeSpan? ModuleListCooldown(string module, EffectiveSettings settings) =>
        Registry?.Find(module)?.Tier2?.ListCooldown is { } path && SettingsCodec.IsSetting(path) && SettingsCodec.ValueOf(settings, path) is double seconds
            ? TimeSpan.FromSeconds(seconds)
            : null;

    /// <summary>The event with its alert's words taken from this match, as the ingest wrote them when the match came (<see cref="AlertData"/>).</summary>
    private BoxEvent WordedBy(BoxEvent e, AlertMatchRow match, Lazy<StoredVerdict?> verdict)
    {
        IReadOnlyList<Domain.Analysis.Zone> zones = _zones?.List(match.CameraId) ?? [];
        var data = new Dictionary<string, string>(e.Data, StringComparer.Ordinal)
        {
            [AlertData.Rule] = match.RuleId,
            [AlertData.RuleName] = match.RuleName,
            [AlertData.Urgency] = verdict.Value is { } kept ? (Alerts.EventRules.CriticalBy(kept, match.RuleId) ? "critical" : "normal") : match.Urgency,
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

        // A filter that matches by a module's condition (a plate's text or list) tells only a user who views that module's feature now
        // (permissions layer 1): the notice would carry the plate.
        if (!ViewsModulesOf(user, filter.Conditions, trigger))
        {
            return false;
        }

        return !NotificationTriggers.IsAboutACamera(trigger) || _store.Cameras(user.Id).Contains(cameraId);
    }

    /// <summary>
    /// Whether the user views the feature of every module whose conditions a notice is driven by (permissions layer 1); a notice they may not
    /// have is skipped and logged. True without a registry.
    /// </summary>
    private bool ViewsModulesOf(UserRecord user, FilterConditions? conditions, string trigger)
    {
        // What the filter names is read per recipient instead (ReadsItsMatch): a filter is never refused whole for it.
        if (Registry is null || Modules.ModuleGate.FeatureNotViewed(new Domain.Access.Principal(user.ToAccessUser()), conditions, Registry, Reading, Modules.ConditionUse.Read) is not { } feature)
        {
            return true;
        }

        ControlLog.NoticeSkippedForFeature(_logger, user.Id, trigger, feature.Id);
        return false;
    }

    /// <summary>
    /// The words of a notice of a filter that asks who was seen, for one recipient: "Person A, Door" with how sure and the read's crop to one
    /// who may read that module's reads on the event's camera (<see cref="Modules.FilterReading.Reads"/>), the filter's name to anyone else
    /// (<see cref="NoticeTexts.WhoWasSeen"/>). Any other filter's notice, and a list's, as they are.
    /// </summary>
    private Notice WordsOfWho(Notice notice, string trigger, BoxEvent e, Filter filter, UserRecord user)
    {
        if (filter.Conditions is not { } conditions || !FilterScope.AsksWho(conditions.All) || NotificationTriggers.ListOf(trigger) is not null)
        {
            return notice;
        }

        string? who = WhoIn(filter, e);
        bool may = ReadsWho(user, e, who);
        EffectiveSettings settings = _settings.ResolveGlobal().Settings;
        return NoticeTexts.WhoWasSeen(notice, e, filter.Name, CameraName(e.CameraId), settings.TimeZone, settings.TimeClockFormat, may,
            may ? NameOf(who) : null, may ? CropOf(e) : null);
    }

    /// <summary>
    /// Whether this recipient may read that module's reads on the event's camera, and the known thing <paramref name="who"/> it named (null for
    /// none) by the rule of the module that one is of.
    /// </summary>
    private bool ReadsWho(UserRecord user, BoxEvent e, string? who)
    {
        var reader = new Domain.Access.Principal(user.ToAccessUser());
        return ReaderOf(e) is { } module && Reading.Reads(reader, module.Id, e.CameraId) && (who is null || Reading.ReadsNamed(reader, who, e.CameraId));
    }

    /// <summary>
    /// Who the notice of a filter that asks who was seen would name: the known thing the filter names, else the one the read names; null for a
    /// filter that does not ask, and for a read of no one known.
    /// </summary>
    private static string? WhoIn(Filter filter, BoxEvent e) =>
        filter.Conditions is { } conditions && FilterScope.AsksWho(conditions.All)
            ? NamedByBoth(filter, e) ?? (IdentityMatchCondition.NamedBy(e.Data) is [var first, ..] ? first : null)
            : null;

    /// <summary>
    /// Whom or what the filter names a notice to this recipient is about, which has a break of its own; null for none, and for one they may not
    /// see: a notice sent sooner would tell them that someone known was there.
    /// </summary>
    private string? AboutFor(UserRecord user, Filter filter, BoxEvent e) => NamedByBoth(filter, e) is { } named && ReadsWho(user, e, named) ? named : null;

    /// <summary>
    /// Whether a later look names whom this filter's notice to the recipient is about for the first time: another than the pass was told by, which
    /// is news even to someone told of the pass.
    /// </summary>
    private bool NamesAnew(UserRecord user, Filter filter, string trigger, EventChange change)
    {
        BoxEvent e = change.Event;
        string? about = NotificationTriggers.ListOf(trigger) is { } list ? ListMatchCondition.Identities(e.Data).GetValueOrDefault(list) : AboutFor(user, filter, e);
        return about is not null
            && change.NewFacts.Contains(e.Data.GetValueOrDefault(IdentityMatchCondition.DataKey) == about ? IdentityMatchCondition.DataKey : ListMatchCondition.IdentitiesKey);
    }

    /// <summary>The known thing the filter names that this event names too; null for none.</summary>
    private static string? NamedByBoth(Filter filter, BoxEvent e) =>
        filter.Conditions is { } conditions && IdentityMatchCondition.Named(conditions.All) is { Count: > 0 } named
            ? IdentityMatchCondition.NamedBy(e.Data).FirstOrDefault(id => named.Contains(id, StringComparer.Ordinal))
            : null;

    /// <summary>The name of a known thing as it is now; null for one with no name, one that is gone, or none.</summary>
    private string? NameOf(string? identityId) => identityId is { Length: > 0 } id && Identities?.Get(id)?.Name is { Length: > 0 } name ? name : null;

    /// <summary>Who reads what a filter names: the one rule the feed, Search and the notices share.</summary>
    private Modules.FilterReading Reading => new(Registry, ListReaders, Lists, Identities);

    /// <summary>
    /// Whether what the filter matched is this recipient's to read: it passes the event as they read it (<see cref="Modules.FilterReading"/>), and
    /// a match of a list is told only to who reads that list, whichever branch it passed by. So one filter of a person and a car tells each person
    /// of theirs, and no notice is about a face, a name or a list its reader may not see. <paramref name="cut"/> keeps each filter's answers for
    /// the event.
    /// </summary>
    private bool ReadsItsMatch(UserRecord user, Filter filter, string trigger, BoxEvent e, Lazy<(FilterEvent Event, FilterContext Context)> read, Dictionary<string, bool> cut)
    {
        if (filter.Conditions is not { } conditions)
        {
            return true;
        }

        var who = new Domain.Access.Principal(user.ToAccessUser());
        FilterConditions theirs = Reading.Within(conditions, who, [e.CameraId]);
        if (ReferenceEquals(theirs, conditions))
        {
            return true;
        }

        // What is left of it for them: those of whom the same is left get the same answer.
        string key = string.Join('\u0001', filter.Id, theirs.ToJson(), Reading.ReadsUnknown(who, e.CameraId));
        if (!cut.TryGetValue(key, out bool passes))
        {
            passes = (filter with { Conditions = theirs }).Passes(read.Value.Event, FilterReader.Admin, read.Value.Context);
            cut[key] = passes;
        }

        passes = passes && !(NotificationTriggers.ListOf(trigger) is { } matched && !Reading.ReadsList(who, matched, e.CameraId));
        if (!passes)
        {
            ControlLog.NoticeSkippedForFeature(_logger, user.Id, filter.Id, FilterScope.AsksWho(conditions.All) ? IdentityMatchCondition.Name : ListMatchCondition.Name);
        }

        return passes;
    }

    /// <summary>
    /// Whether the user views the feature of the module whose list a list trigger is of (permissions layer 1); a notice they may not have is
    /// skipped and logged. True without a registry, or for a list that is gone.
    /// </summary>
    private bool ViewsListOf(UserRecord user, string trigger, string? cameraId)
    {
        if (NotificationTriggers.ListOf(trigger) is not { } listId || Lists?.Get(listId) is not { } list
            || Reading.ReadsList(new Domain.Access.Principal(user.ToAccessUser()), listId, cameraId))
        {
            return true;
        }

        ControlLog.NoticeSkippedForFeature(_logger, user.Id, trigger, list.Module);
        return false;
    }

    /// <summary>The event as a filter's in-memory form reads it: its data as now, its object as the log holds it, the zones and cameras of the moment.</summary>
    private (FilterEvent Event, FilterContext Context) ReadForFilters(BoxEvent e) => FilterEvents.Read(e, _objects, _zones, _settings, Vectors, alerting: true, events: _events);
}

/// <summary>How the host reads one event for the filters' in-memory form (the dispatcher's subscriptions; the rules' reader).</summary>
public static class FilterEvents
{
    /// <summary>
    /// The event as a filter's in-memory form reads it: its data as now, its object as the log holds it, a module's read's object (its data's
    /// <see cref="FilterEvent.ObjectKey"/>), the zones and cameras of the moment, and, given <paramref name="vectors"/>, the
    /// <c>describes</c> condition's lookups. <paramref name="alerting"/> for a reading that can alert (a notice, a rule, autotrack:
    /// <see cref="FilterContext.Alerting"/>); off for the explain view. Given <paramref name="events"/>, the mode the event started in as the log
    /// stored it (<see cref="FilterEvent.Mode"/>), never the mode of the moment: an update after a switch reads the mode it started in.
    /// </summary>
    public static (FilterEvent Event, FilterContext Context) Read(BoxEvent e, ObjectStore? objectStore, ZoneStore? zoneStore, SettingsStore settingsStore,
        SmartSearch.FilterVectors? vectors = null, bool alerting = false, EventStore? events = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(settingsStore);
        var objects = new List<FilterObject>();
        string? ownObject = null;
        if (objectStore?.FullByEvent(e.Id) is { } row)
        {
            objects.Add(new FilterObject(row.Label, row.MaxScore, row.ZonesEntered ?? [], row.PtzAway, row.Weak));
            ownObject = row.Id;
        }

        var read = new List<FilterObject>();
        if (e.Data.TryGetValue(FilterEvent.ObjectKey, out string? objectId) && objectStore?.Find(objectId) is { } about && about.EventId != e.Id)
        {
            read.Add(new FilterObject(about.Label, about.MaxScore, about.ZonesEntered ?? [], about.PtzAway, about.Weak));
        }

        var zones = new List<FilterZone>();
        var cameras = new List<FilterCamera>();
        if (e.CameraId is { } camera)
        {
            zones.AddRange((zoneStore?.List(camera) ?? []).Select(zone => new FilterZone(camera, zone.Id, zone.Name)));
            cameras.Add(FilterCamera(camera, settingsStore));
        }

        var context = new FilterContext(zones, settingsStore.ResolveGlobal().Settings.TimeZone, cameras) { Alerting = alerting };
        FilterEvent filterEvent = new(e.Id, e.CameraId, e.Source, e.Kind, e.StartUtc, objects, e.Data)
        {
            ReadObjects = read,
            ObjectId = ownObject,
            Mode = events?.ModeOf(e.Id),
        };
        return (filterEvent, vectors?.Over(context) ?? context);
    }

    /// <summary>
    /// The context of a filter's query form over the whole box (the feed, Search and preview): every camera's zones of the moment, the box's
    /// clock, and every camera's detector switch and counted events, as <see cref="Read"/> gives them for one camera; given
    /// <paramref name="vectors"/>, the <c>describes</c> condition's sentence vectors.
    /// </summary>
    public static FilterContext Box(CameraStore cameraStore, ZoneStore zoneStore, SettingsStore settingsStore, SmartSearch.FilterVectors? vectors = null)
    {
        ArgumentNullException.ThrowIfNull(cameraStore);
        ArgumentNullException.ThrowIfNull(zoneStore);
        ArgumentNullException.ThrowIfNull(settingsStore);
        var zones = new List<FilterZone>();
        var cameras = new List<FilterCamera>();
        foreach (string camera in cameraStore.List().Select(device => device.Id))
        {
            zones.AddRange(zoneStore.List(camera).Select(zone => new FilterZone(camera, zone.Id, zone.Name)));
            cameras.Add(FilterCamera(camera, settingsStore));
        }

        var context = new FilterContext(zones, settingsStore.ResolveGlobal().Settings.TimeZone, cameras);
        return vectors?.Over(context) ?? context;
    }

    // The camera as the counted condition reads it: the retired events.counted as it stood, so a filter that still holds it
    // passes what it passed.
    private static FilterCamera FilterCamera(string camera, SettingsStore settingsStore) =>
        new(camera, settingsStore.Resolve(camera).Settings.DetectionEnabled,
            [.. settingsStore.CountedBefore.For(camera).Select(counted => (EventSourceNames.Name(counted.Source), counted.Kind))]);
}
