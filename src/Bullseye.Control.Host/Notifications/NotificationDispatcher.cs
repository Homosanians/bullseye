using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Turns the event bus into notices. For each change that is a trigger (<see cref="NotificationRules.TriggerOf"/>) it
/// finds the users who may be told, whose camera filter holds the camera and whose matrix has a channel on, and sends:
/// <list type="bullet">
/// <item><b>Only what counts:</b> a camera event alerts only when it counts for its camera (<c>events.counted</c>, the Alert column
/// of the event types); the matrix then chooses the channels. The box's own events are not counted. On a camera with our detector on,
/// the camera's objects and motion do not alert (<see cref="CameraEventGate"/>); our detector's alerts come from the alert rule.</item>
/// <item><b>At most once</b> per (event, phase, user, channel): the right to send is taken in the delivery log first
/// (<see cref="NotificationStore.TryBeginDelivery"/>), so a replay, a second dispatcher or a restart sends nothing again. A send
/// that was cut off by a restart is not repeated.</item>
/// <item><b>Only what the user may see:</b> an event about a camera goes to users with Live on it in their view scope, narrowed by
/// their own camera filter and never widened; a disabled or invited user gets nothing. The same checks run again before a retry.</item>
/// <item><b>Coalesced and rate limited</b> by <see cref="NoticeCoalescer"/>: per user, trigger and camera one notice in five
/// minutes, the rest counted into the next. Before that, the camera's break between pushes (<c>notifications.break_time</c>): after a
/// push about a camera a user gets none about it, of any trigger but tamper, until the break ends, and the next says how many it held.</item>
/// <item><b>Retried</b> when a channel says <see cref="DeliveryOutcome.Retry"/> or throws: after 1, 5 and 15 minutes, then given up.
/// Retries are durable; a timer delivers those that are due.</item>
/// </list>
/// Nothing a channel or an exception says reaches a notice or a log; only the kind of exception is logged.
/// </summary>
public sealed partial class NotificationDispatcher : BackgroundService
{
    /// <summary>How often the delivery log is looked at for retries that are due.</summary>
    public static readonly TimeSpan DueInterval = TimeSpan.FromSeconds(30);

    /// <summary>How long a channel may take to send one notice before it counts as a retry.</summary>
    public static readonly TimeSpan SendLimit = TimeSpan.FromSeconds(60);

    /// <summary>The wait before the second, third and fourth try.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    /// <summary>The most sends of one notice: the first and three retries.</summary>
    public static int MaxAttempts => RetryDelays.Count + 1;

    /// <summary>The longest a channel's own <c>Retry-After</c> postpones a retry.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private const int DueBatch = 50;

    private readonly IEventBus _bus;
    private readonly NotificationStore _store;
    private readonly AccountStore _accounts;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly EventStore _events;
    private readonly Dictionary<string, INotificationChannel> _channels;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly NoticeCoalescer _coalescer = new();
    private readonly Counter<long> _sent;
    private readonly Counter<long> _held;
    private readonly Counter<long> _failed;
    private IDisposable? _subscription;

    /// <summary>Whether a camera event's still can be made now; null: notices carry no picture.</summary>
    private readonly IStillReadiness? _stills;

    /// <summary>The alert rules: a rule's cooldown, and whether the built-in camera events rule is on; null: no rule is known.</summary>
    private readonly AlertRuleStore? _rules;

    /// <summary>Where a camera event's match of the built-in rule is kept, and a match marked pushed; null: matches are not kept.</summary>
    private readonly AlertMatchStore? _matches;

    /// <summary>The users' mutes of rules ("Mute this rule for 1 h"): a muted rule sends that user nothing; null: nothing is muted.</summary>
    private readonly RuleMuteStore? _mutes;

    /// <summary>
    /// The longest a notice waits to learn whether its still is ready: past it, it goes without a picture. The answer is the
    /// media core's place of a keyframe, which is quick; the notice is never held back for longer than this.
    /// </summary>
    public static readonly TimeSpan StillReadyLimit = TimeSpan.FromSeconds(1);

    public NotificationDispatcher(
        IEventBus bus,
        NotificationStore store,
        AccountStore accounts,
        CameraStore cameras,
        SettingsStore settings,
        EventStore events,
        IEnumerable<INotificationChannel> channels,
        TimeProvider time,
        ILoggerFactory loggers,
        Meter meter,
        IStillReadiness? stills = null,
        AlertRuleStore? rules = null,
        AlertMatchStore? matches = null,
        RuleMuteStore? mutes = null,
        NotificationPath path = NotificationPaths.Live,
        SubscriptionStore? subscriptions = null,
        NoticeLogStore? notices = null,
        FilterStore? filters = null,
        ZoneStore? zones = null,
        ObjectStore? objects = null,
        Alerts.FilterPaths? paths = null,
        FilterCache? cache = null,
        Alerts.EventRules? eventRules = null,
        DeliverySettingsStore? delivery = null,
        DeliveryPipeline? pipeline = null,
        Func<string, bool>? moduleOn = null)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        _path = path;
        _delivery = delivery;
        _moduleOn = moduleOn ?? (_ => true);
        _pipeline = pipeline ?? DeliveryPipeline.BuiltInOnly(loggers.CreateLogger(ControlLog.HostCategory));
        _paths = paths;
        _cache = cache;
        _eventRules = eventRules;
        _subscriptions = subscriptions;
        _notices = notices;
        _filters = filters;
        _zones = zones;
        _objects = objects;
        if (path == NotificationPath.Subscriptions && (subscriptions is null || notices is null || filters is null))
        {
            throw new ArgumentException("The subscription path needs the subscriptions, the notice log and the filters.", nameof(path));
        }

        _mutes = mutes;
        _stills = stills;
        _rules = rules;
        _matches = matches;
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(cameras);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _bus = bus;
        _store = store;
        _accounts = accounts;
        _cameras = cameras;
        _settings = settings;
        _events = events;
        _channels = channels.ToDictionary(channel => channel.Name, StringComparer.Ordinal);
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _sent = meter.CreateCounter<long>("bullseye.control.notifications.sent", "{notice}", "Notices a channel took.");
        _held = meter.CreateCounter<long>("bullseye.control.notifications.held", "{notice}", "Notices held back by the per-user limits and counted into the next.");
        _failed = meter.CreateCounter<long>("bullseye.control.notifications.failed", "{notice}", "Notices given up on after a channel refused them or kept failing.");
    }

    /// <summary>
    /// Settles what the last run left in the delivery log and starts listening, before any event of this run can be published:
    /// a send that was cut off is not repeated, and a retry more than an hour old is dropped.
    /// </summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        int setAside = _store.SettleAtStart(_time.GetUtcNow());
        if (setAside > 0)
        {
            ControlLog.NotificationsSetAside(_logger, setAside);
        }

        _subscription = _bus.Subscribe("notifications", (change, token) => new ValueTask(HandleAsync(change, token)));
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Delivers the change to everyone it is for. The bus calls this; a test may too.</summary>
    public async Task HandleAsync(EventChange change, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Quiet)
        {
            // A correction of the past (a named group's old faces): told to no one, by any filter, push or e-mail.
            return;
        }

        if (Domain.Analysis.NotLive.Of(change.Event.Data))
        {
            // Never live (found later), or reported only as its track ended (kept late): it tells no one.
            return;
        }

        if (Path == NotificationPath.Subscriptions)
        {
            await HandleBySubscriptionsAsync(change, cancellation).ConfigureAwait(false);
            return;
        }

        if (NotificationRules.TriggerOf(change) is not { } trigger || !MayAlert(change.Event))
        {
            return;
        }

        BoxEvent e = WithVerdict(change.Event);
        string phase = NoticeTexts.PhaseName(change.Phase);

        // A camera event that alerts is a match of the built-in camera events rule, a row of the Alerts feed; a detector's
        // match was kept by the ingest. Either is marked pushed once a notice of it reaches someone.
        string? matchId = NotificationTriggers.IsAlertRule(trigger) ? e.Data.GetValueOrDefault(AlertData.Match) : CameraEventMatch(trigger, e);

        // Built before any row is taken in the delivery log: a failure here strands nothing in "sending".
        Notice baseNotice = await BuildNoticeAsync(trigger, e, change.Phase, cancellation).ConfigureAwait(false);

        // The break between pushes: an alert rule's own cooldown, per user, camera and rule, when it has one; else the camera's break,
        // the camera's own or the global one. Read once for the event, not per user.
        (TimeSpan breakTime, string? breakScope) = BreakOf(trigger, e.CameraId);
        Domain.Alerts.AlertRule? alertRule = RuleOf(trigger);

        // A critical rule's notice (an alert rule, or the built-in camera events rule for a camera's own event) is held by no break, window
        // or cap (critical always goes).
        bool critical = alertRule is { Urgency: NoticeLevel.Critical };
        string windowTrigger = WindowOf(trigger, e);
        bool pushed = false;
        foreach (UserRecord user in _accounts.ListUsers())
        {
            cancellation.ThrowIfCancellationRequested();
            // A rule the user muted sends them nothing until the mute ends. Asked before a delivery row is taken, so a later rule of the same
            // track that the user opted into may still send its one notice.
            if (!Wants(user, trigger, e.CameraId, out RuleSetting? rule) || Muted(user, alertRule))
            {
                continue;
            }

            // Every channel the matrix turns on for this user, and that can reach them, takes its place in the delivery log first.
            // The coalescer is asked once for the user, not once per channel, or the second channel would always be held.
            var taken = new List<INotificationChannel>();
            foreach (INotificationChannel channel in _channels.Values)
            {
                if (IsOn(rule!, channel.Name) && channel.UnavailableReason(user) is null
                    && _store.TryBeginDelivery(e.Id, phase, user.Id, channel.Name, _time.GetUtcNow()))
                {
                    taken.Add(channel);
                }
            }

            if (taken.Count == 0)
            {
                continue;
            }

            CoalesceDecision decision = _coalescer.Offer(user.Id, windowTrigger, e.CameraId, _time.GetUtcNow(), breakTime, breakScope, critical);
            if (!decision.Send)
            {
                foreach (INotificationChannel channel in taken)
                {
                    _store.FinishDelivery(e.Id, phase, user.Id, channel.Name, DeliveryStates.Skipped, null);
                    _held.Add(1);
                }

                if (decision.Summarise)
                {
                    // The user's hourly cap just held its first notice back: one summary goes in its place.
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
                pushed |= await DeliverAsync(user, channel, notice, previousAttempts: 0, cancellation).ConfigureAwait(false) == DeliveryStates.Sent;
            }
        }

        if (pushed && matchId is not null)
        {
            _matches?.MarkPushed(matchId);
        }
    }

    /// <summary>
    /// The row of the built-in camera events rule for a camera event that alerts, kept once per event; its id, or null for
    /// any other trigger, or when matches are not kept.
    /// </summary>
    private string? CameraEventMatch(string trigger, BoxEvent e)
    {
        if (_matches is null || _rules is null || e.CameraId is not { } camera || !NotificationTriggers.IsCameraEvent(trigger)
            || NotificationTriggers.IsDetectorAlert(trigger) || BuiltinCameraEvents() is not { } rule)
        {
            return null;
        }

        string? id = _matches.Add(rule.Id, rule.Name, AlertRuleStore.UrgencyName(rule.Urgency), camera, e.Id, null, null, e.StartUtc, MatchTriggers.Event, []);
        return id ?? _matches.ForEvent(e.Id).FirstOrDefault(row => row.RuleId == rule.Id)?.Id;
    }

    /// <summary>The built-in camera events rule; null when it is not there (day one has not run), which counts as on.</summary>
    private Domain.Alerts.AlertRule? BuiltinCameraEvents() => _rules?.List().FirstOrDefault(rule => rule.Builtin == BuiltinRules.CameraEvents);

    /// <summary>
    /// The trigger whose five-minute window a notice is folded in. A rule made from today's setup (day one, the zone write-through: its
    /// <see cref="Domain.Alerts.AlertRule.MatrixFrom"/> is not empty) folds in its label's detector row, as its alerts did before the rules,
    /// so two zones of one label still share a window and two labels of one zone do not. An access token about to expire folds in a window of
    /// that token's own: each warning comes once and names one token, so one folded into another's would never be told. Every other trigger
    /// folds in its own.
    /// </summary>
    private string WindowOf(string trigger, BoxEvent e)
    {
        if (trigger == NotificationTriggers.AccessTokenExpiring && e.Data.TryGetValue(OpenEvents.KeyName, out string? tokenId))
        {
            return trigger + "\u0001" + tokenId;
        }

        return NotificationTriggers.AlertRuleOf(trigger) is { } ruleId && _rules?.Find(ruleId) is { MatrixFrom.Count: > 0 }
            && NotificationTriggers.ForCameraEvent(e.Source, e.Kind) is { } detectorRow
            ? detectorRow
            : trigger;
    }

    /// <summary>The break that holds a notice of this trigger about this camera, and the scope of its slot (an alert rule's own cooldown).</summary>
    private (TimeSpan Break, string? Scope) BreakOf(string trigger, string? cameraId)
    {
        if (cameraId is null || !NotificationTriggers.IsHeldByTheBreak(trigger))
        {
            return (TimeSpan.Zero, null);
        }

        if (NotificationTriggers.AlertRuleOf(trigger) is { } ruleId && _rules?.Find(ruleId) is { Cooldown: { } cooldown })
        {
            return (cooldown, ruleId);
        }

        return (_settings.Resolve(cameraId).Settings.NotificationBreakTime, null);
    }

    /// <summary>
    /// The trigger a retry repeats. An event that several push-on rules matched holds the latest of them; the user's delivery row was taken
    /// for the first of them they opted into, which is asked again (<see cref="AlertData.Rules"/>, in push order).
    /// </summary>
    private string? RetriedTrigger(UserRecord user, string channel, string latest, BoxEvent e)
    {
        if (!NotificationTriggers.IsAlertRule(latest) || e.Data.GetValueOrDefault(AlertData.Rules) is not { Length: > 0 } list)
        {
            return latest;
        }

        return list.Split(',').Select(NotificationTriggers.ForAlertRule)
            .FirstOrDefault(trigger => Wants(user, trigger, e.CameraId, out RuleSetting? row) && IsOn(row!, channel) && !Silenced(user, trigger)) ?? latest;
    }

    /// <summary>
    /// The rule a trigger is about: the alert rule of an <c>alert_rule.&lt;id&gt;</c> trigger, the built-in camera events rule for a camera's own
    /// event; null for any other, and when the rules are not known.
    /// </summary>
    private Domain.Alerts.AlertRule? RuleOf(string trigger) =>
        NotificationTriggers.AlertRuleOf(trigger) is { } ruleId ? _rules?.Find(ruleId)
        : NotificationTriggers.IsCameraEvent(trigger) && !NotificationTriggers.IsDetectorAlert(trigger) ? BuiltinCameraEvents()
        : null;

    /// <summary>True while the user's mute of the rule lasts.</summary>
    private bool Muted(UserRecord user, Domain.Alerts.AlertRule? rule) => rule is not null && _mutes?.IsMuted(user.Id, rule.Id, _time.GetUtcNow()) == true;

    /// <summary>True when a notice of this trigger is held from the user now: muted.</summary>
    private bool Silenced(UserRecord user, string trigger) => Muted(user, RuleOf(trigger));

    /// <summary>Sends the retries whose time has come. The timer calls this every <see cref="DueInterval"/>; a test may too.</summary>
    public async Task DeliverDueAsync(CancellationToken cancellation)
    {
        if (Path == NotificationPath.Subscriptions)
        {
            await DeliverDueBySubscriptionsAsync(cancellation).ConfigureAwait(false);
            return;
        }

        foreach (PendingDelivery due in _store.Due(_time.GetUtcNow(), DueBatch))
        {
            cancellation.ThrowIfCancellationRequested();
            await RetryByMatrixAsync(due, cancellation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One retry on the matrix's terms: the change its delivery row was taken for, if the user's matrix still wants it. Also the subscription
    /// path's retry of a row the matrix took before the switch (it has no notice log row).
    /// </summary>
    private async Task RetryByMatrixAsync(PendingDelivery due, CancellationToken cancellation)
    {
        if (!Enum.TryParse(due.Phase, ignoreCase: true, out EventPhase phase)
            || _accounts.FindUser(due.UserId) is not { } user
            || !_channels.TryGetValue(due.Channel, out INotificationChannel? channel)
            || _events.Find(due.EventId) is not { } e
            // A retry repeats the change its delivery row was taken for: what that change brought is in the event now.
            || NotificationRules.TriggerOf(new EventChange(e, phase) { NewFacts = [.. e.Data.Keys] }) is not { } latest
            || !MayAlert(e)
            || RetriedTrigger(user, due.Channel, latest, e) is not { } trigger
            || Silenced(user, trigger)
            || !Wants(user, trigger, e.CameraId, out RuleSetting? rule)
            || !IsOn(rule!, channel.Name)
            || channel.UnavailableReason(user) is not null)
        {
            // The user, the channel, the event or the matrix has changed since: the news is not theirs any more.
            _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Skipped, null);
            return;
        }

        // The words first, then the row is taken again: a restart in the middle of the send never repeats it, and a failure
        // while building the words leaves the row pending.
        Notice notice = await BuildNoticeAsync(trigger, e, phase, cancellation).ConfigureAwait(false);
        _store.FinishDelivery(due.EventId, due.Phase, due.UserId, due.Channel, DeliveryStates.Sending, null);
        _ = await DeliverAsync(user, channel, notice, due.Attempts, cancellation).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        using var timer = new PeriodicTimer(DueInterval, _time);
        do
        {
            try
            {
                await TellArmedOnlyAsync(stoppingToken).ConfigureAwait(false);
                await DeliverDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A pass that fails must not end the timer: the next one looks again.
            catch (Exception error)
#pragma warning restore CA1031
            {
                ControlLog.NotificationPassFailed(_logger, error.GetType().Name);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the event may alert at all. A camera's own event first passes <see cref="CameraEventGate"/>: on a camera with our detector
    /// on, its objects and motion are our detector's to alert on, and the rest keep the camera's rule. Then a camera event alerts only when
    /// it counts in <c>events.counted</c> for its camera, the camera's own list or the global one it follows; our detector's alerts come
    /// from the zone rule and alert while their label is recorded, whatever the list (<see cref="CameraEventReach.MayAlert"/>). The matrix
    /// then chooses the channels. The box's own events (a camera offline, storage) are not counted
    /// and always may. Asked for a first send and again before each retry.
    /// </summary>
    private bool MayAlert(BoxEvent e)
    {
        if (RetiredEventKinds.Has(e.Source, e.Kind))
        {
            return false;
        }

        if (!EventSourceNames.TryParse(e.Source, out _))
        {
            return true;
        }

        EffectiveSettings settings = e.CameraId is { } camera ? _settings.Resolve(camera).Settings : _settings.ResolveGlobal().Settings;
        if (CameraEventSources.IsKnown(e.Source))
        {
            // Once the Alert column became the "Camera alarms" filters, a filter and its subscriptions decide; the gate stays.
            if (_paths?.Alarms.ConvertedAt is not null)
            {
                return Domain.Analysis.CameraEventGate.MayAlert(e.Source, e.Kind, settings.DetectionEnabled);
            }

            // The built-in rule "Camera events ticked Alert": the same answers as the gate and the counted list.
            return BuiltinCameraEvents()?.Enabled != false
                && AlertRules.MatchesCameraEvent(e.Source, e.Kind, settings, _settings.CountedBefore.Counts(e.CameraId, e.Source, e.Kind));
        }

        return CameraEventReach.MayAlert(settings, e.Source, e.Kind, counted: true);
    }

    private static bool IsOn(RuleSetting rule, string channel) => channel switch
    {
        "push" => rule.Push,
        "email" => rule.Email,
        _ => false,
    };

    /// <summary>
    /// True when the user may be told of this trigger now: active, allowed to receive it (<see cref="NotificationRules.MayReceive"/>),
    /// the camera inside their own filter (which can only narrow what they may see), and a row in their matrix.
    /// </summary>
    private bool Wants(UserRecord user, string trigger, string? cameraId, out RuleSetting? rule)
    {
        rule = null;
        if (user.Status != UserStatus.Active || !NotificationRules.MayReceive(user.ToAccessUser(), trigger, cameraId))
        {
            return false;
        }

        if (NotificationTriggers.IsAboutACamera(trigger) && !_store.Cameras(user.Id).Contains(cameraId))
        {
            return false;
        }

        // A list's notice names the plate or the person: only for a user who views the feature of the module whose list it is (permissions layer 1).
        if (NotificationTriggers.IsListMatch(trigger) && !ViewsListOf(user, trigger, cameraId))
        {
            return false;
        }

        rule = _store.Rules(user.Id, user.Role == Role.Admin).FirstOrDefault(row => row.Trigger == trigger);
        return rule is not null;
    }

    /// <summary>
    /// The words of the notice and, for a camera event, its picture: the still of <see cref="StillMoment"/> when its segment is
    /// closed. Not ready, not known within <see cref="StillReadyLimit"/>, or nothing to ask: the notice goes without one.
    /// </summary>
    private async Task<Notice> BuildNoticeAsync(string trigger, BoxEvent e, EventPhase phase, CancellationToken cancellation)
    {
        string cameraName = CameraName(e.CameraId);
        EffectiveSettings settings = _settings.ResolveGlobal().Settings;
        if (NotificationTriggers.ListOf(trigger) is { } listId)
        {
            // Who or what it was, the list and the camera; the read's crop, fetched by the device, never in the payload.
            string listName = Lists?.Get(listId)?.Name ?? "a list";
            string? known = NameOf(Domain.Filters.ListMatchCondition.Identities(e.Data).GetValueOrDefault(listId));
            return NoticeTexts.ListMatch(trigger, e, phase, listName, cameraName, settings.TimeZone, settings.TimeClockFormat, known, CropOf(e));
        }

        Notice notice = NoticeTexts.For(trigger, e, phase, cameraName, settings.TimeZone, settings.TimeClockFormat, folded: 0, nameOf: CameraName);
        if (NotificationTriggers.IsDetectorAlert(trigger))
        {
            // Our detector's alert shows its object's best frame, never a still.
            return NoticeTexts.WithBestFrame(notice, e);
        }

        if (!NotificationTriggers.IsCameraEvent(trigger) || e.CameraId is not { } camera || _stills is null)
        {
            return notice;
        }

        using var limit = new CancellationTokenSource(StillReadyLimit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        Task<bool> asked = _stills.IsReadyAsync(camera, StillMoment.Of(e.StartUtc, e.EndUtc), linked.Token);
        // The limit holds even for an answer that does not heed its token.
        Task first = await Task.WhenAny(asked, Task.Delay(StillReadyLimit, _time, linked.Token)).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        bool ready = first == asked && asked.IsCompletedSuccessfully && asked.Result;
        return NoticeTexts.WithStill(notice, e, ready);
    }

    /// <summary>The address of a list match's crop, relative to the app: the module whose event it is serves its reads' crops; null for none.</summary>
    private string? CropOf(BoxEvent e) =>
        e.Data.GetValueOrDefault(Tier2.EnrichmentIngest.EnrichmentData) is { Length: > 0 } readId
        && ReaderOf(e) is { } owner
            ? Bullseye.Control.Host.Modules.ModuleListsApi.CropPath(owner, readId)
            : null;

    /// <summary>The module whose read this event is; null for any other event.</summary>
    private Domain.Modules.ModuleManifest? ReaderOf(BoxEvent e) => Registry?.All.FirstOrDefault(module => module.Tier2 is { } tier2 && tier2.EventParts == (e.Source, e.Kind));

    /// <summary>The camera's display name for a notice; empty for the box's own.</summary>
    private string CameraName(string? cameraId) => cameraId is { } id ? _cameras.Find(id)?.Name ?? "A camera" : string.Empty;

    /// <summary>One try, no delivery row: a summary is best effort and never retried.</summary>
    private async Task SendSummaryAsync(UserRecord user, INotificationChannel channel, CancellationToken cancellation)
    {
        try
        {
            using var limit = new CancellationTokenSource(SendLimit, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
            await channel.DeliverAsync(user, NoticeTexts.Summary(_time.GetUtcNow(), NoticeCoalescer.MaxPerHour), linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Stopping.
        }
#pragma warning disable CA1031 // A summary that fails is dropped; only the kind of exception is kept.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.NotificationChannelThrew(_logger, channel.Name, "-", error.GetType().Name);
        }
    }

    /// <returns>The delivery's state after this try (<see cref="DeliveryStates"/>): sent when the channel took the notice; "sending" when the host stopped.</returns>
    private async Task<string> DeliverAsync(UserRecord user, INotificationChannel channel, Notice notice, int previousAttempts, CancellationToken cancellation)
    {
        string camera = notice.CameraId ?? "-";
        DeliveryOutcome outcome;
        TimeSpan? retryAfter = null;
        try
        {
            using var limit = new CancellationTokenSource(SendLimit, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
            DeliveryResult result = await channel.DeliverAsync(user, notice, linked.Token).ConfigureAwait(false);
            outcome = result.Outcome;
            retryAfter = result.RetryAfter;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The host is stopping, not the channel failing: the row stays "sending" and the next start sets it aside
            // (the send may have gone, so it is never repeated).
            return DeliveryStates.Sending;
        }
#pragma warning disable CA1031 // A channel that throws is a send that did not go; only the kind of exception is kept.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.NotificationChannelThrew(_logger, channel.Name, camera, error.GetType().Name);
            outcome = DeliveryOutcome.Retry;
        }

        int attempts = previousAttempts + 1;
        string state;
        switch (outcome)
        {
            case DeliveryOutcome.Sent:
                _store.FinishDelivery(notice.EventId, notice.Phase, user.Id, channel.Name, DeliveryStates.Sent, null);
                state = DeliveryStates.Sent;
                _sent.Add(1);
                ControlLog.NotificationSent(_logger, channel.Name, notice.Trigger, camera, attempts);
                break;
            case DeliveryOutcome.Retry when attempts < MaxAttempts:
                TimeSpan delay = RetryDelays[attempts - 1];
                if (retryAfter is { } asked && asked > delay)
                {
                    delay = asked > MaxRetryAfter ? MaxRetryAfter : asked;
                }

                _store.FinishDelivery(notice.EventId, notice.Phase, user.Id, channel.Name, DeliveryStates.Pending, _time.GetUtcNow() + delay);
                state = DeliveryStates.Pending;
                ControlLog.NotificationWillRetry(_logger, channel.Name, notice.Trigger, camera, attempts, (int)delay.TotalMinutes);
                break;
            default:
                _store.FinishDelivery(notice.EventId, notice.Phase, user.Id, channel.Name, DeliveryStates.Failed, null);
                state = DeliveryStates.Failed;
                _failed.Add(1);
                ControlLog.NotificationGivenUp(_logger, channel.Name, notice.Trigger, camera, attempts);
                break;
        }

        return state;
    }
}
