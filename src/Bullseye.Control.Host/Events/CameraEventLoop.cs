using System.Diagnostics.Metrics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Diagnostics;

namespace Bullseye.Control.Host.Events;

/// <summary>The times and sizes of the event loop. The defaults are the plan's; a test sets them short.</summary>
public sealed class CameraEventOptions
{
    /// <summary>
    /// How long a subscription lasts unless renewed. Long enough that a renewal due just as a pull starts, made after the longest pull a
    /// camera may hold and answered as slowly as a call may be, still lands before it (<see cref="RenewHeadroom"/>).
    /// </summary>
    public TimeSpan Termination { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>How long after the last renewal (or the start) the next one is made.</summary>
    public TimeSpan RenewEvery { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long the camera is asked to hold a pull.</summary>
    public TimeSpan PullTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How much longer than the pull's timeout the box waits for the answer before it gives the camera up.</summary>
    public TimeSpan PullMargin { get; init; } = TimeSpan.FromSeconds(10);

    public int PullLimit { get; init; } = 50;

    /// <summary>The longest one call that is not a pull (connecting, subscribing, renewing) may take.</summary>
    public TimeSpan CallLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The longest a quiet unsubscribe may take.</summary>
    public TimeSpan UnsubscribeLimit { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan FirstBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a camera with no events service (or no PullPoint) is left before it is looked at again.</summary>
    public TimeSpan RecheckNone { get; init; } = TimeSpan.FromHours(6);

    /// <summary>With a subscription alive and no notification, events left open by an earlier run are ended after this.</summary>
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>A pull that comes back empty sooner than this is followed by a wait for the rest of it, so a camera that ignores the timeout costs nothing.</summary>
    public TimeSpan MinPullInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How often the watch looks at the list of cameras.</summary>
    public TimeSpan ScanEvery { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How far each wait between attempts is spread either way (0.2 is 20 %), so that cameras that fail together do not retry together.</summary>
    public double Jitter { get; init; } = 0.2;

    /// <summary>A new loop starts after a random wait of up to this, so that a box with many cameras does not connect to all of them in one moment.</summary>
    public TimeSpan StartSpread { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The most event loops that run at once.</summary>
    public int MaxLoops { get; init; } = 64;

    /// <summary>
    /// How long after the synchronization point a Basic Notification subscription waits for the camera's first notification. None by then:
    /// the camera cannot reach the box, and its path says so (Task 36).
    /// </summary>
    public TimeSpan FirstNotificationWithin { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How often the time a camera was last heard is written to its open events (<see cref="CameraEventData.LastHeard"/>).</summary>
    public TimeSpan HeardEvery { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// What is left of a subscription's life in the worst case: a pull starts just before a renewal is due, the camera holds it to the
    /// answer limit (<see cref="PullTimeout"/> + <see cref="PullMargin"/>), and the renewal then takes the whole <see cref="CallLimit"/>.
    /// Must be above zero, or a camera that holds its pulls lets the subscription lapse between renewals.
    /// </summary>
    public TimeSpan RenewHeadroom => Termination - (RenewEvery + PullTimeout + PullMargin + CallLimit);

    /// <summary>Throws <see cref="ArgumentException"/> for times that leave no room for a renewal (<see cref="RenewHeadroom"/>).</summary>
    public void Validate()
    {
        if (RenewHeadroom <= TimeSpan.Zero)
        {
            throw new ArgumentException(string.Create(
                CultureInfo.InvariantCulture,
                $"The camera event times leave no room for a renewal: renew every {RenewEvery.TotalSeconds} s + pull {PullTimeout.TotalSeconds} s + margin {PullMargin.TotalSeconds} s + call {CallLimit.TotalSeconds} s is not under the termination of {Termination.TotalSeconds} s."));
        }
    }
}

/// <summary>
/// The event loop of one camera: finds its events service, keeps one PullPoint subscription open (renewing it, making it again with
/// a growing wait when it breaks), and puts what it pulls into the event log as events of the source and kind the topic map gives.
/// <para>
/// A state topic (<c>IsMotion</c>) is one event from true to false. A pulse topic is folded: pulses of one source, kind and key are one
/// event until the end timeout passes. An event is dated by the camera's own stamp corrected by its measured clock offset, or by
/// its arrival when that is not known, and its data says which. A message that cannot be read is counted and dropped; nothing of a
/// notification, an address or a login reaches a log line or an event's message.
/// </para>
/// </summary>
internal sealed class CameraEventLoop(
    CameraRecord camera,
    CameraEventsConnect connect,
    Func<CameraEventTarget?> target,
    TopicMap map,
    ICameraClockOffsets offsets,
    OpenEvents events,
    CameraEventPaths paths,
    CameraEventOptions options,
    TimeProvider time,
    ILogger logger,
    Counter<long> received,
    Counter<long> dropped,
    CameraEventRecording recording,
    Counter<long> notRecorded,
    BasicNotificationSubscriptions? basic = null)
{
    // The most status property values a loop remembers; a camera that names a new property in every message cannot grow it without end.
    private const int MaxValues = 1024;

    // How many pulls of each subscription have how long the camera held them written down (Debug), so a real camera's hold can be read off.
    private const int PullsToLog = 3;

    private readonly PulseFolder _folder = new();
    private readonly HashSet<(string Source, string Kind, string Key)> _touched = [];
    private readonly AlternateOccurrences _alternates = new();

    // The state events the longest-event limit ended whose camera has not said off since (by source, kind and event key), with the time each
    // was ended at: their on repeated opens nothing, but an on the camera dates after the cut is a new detection (HandleState). Kept by this
    // loop only, so it goes with a camera removed; a restart starts without, and a still-on camera gets a fresh event.
    private readonly Dictionary<(string Source, string Kind, string Key), DateTimeOffset> _capped = [];

    // When the next open state event reaches the limit, if any: a pull does not wait past it.
    private DateTimeOffset? _nextLimit;

    // Whether the notification in hand is of a type the settings record: set at each, cleared by the gate (Recorded).
    private bool _recorded = true;

    // The value each status property (a topic the map does not name, sent as a property) is known to have, so that only a change is an event.
    private readonly Dictionary<(string Source, string Kind, string Key), string> _values = [];
    private TimeSpan _backoff = options.FirstBackoff;

    // The path of the subscription in hand (pullpoint or basic), which a failure is shown on.
    private string _path = "pullpoint";

    // The route of the Basic Notification subscription in hand: where the camera is, and the box's address the camera was told to post to.
    private CameraRoute? _route;

    // When a pull of this camera was last answered, in this run; and when that was last written to its open events.
    private DateTimeOffset? _heardAt;
    private DateTimeOffset _heardNoted = DateTimeOffset.MinValue;
    private bool _restartHandled;
    private bool _failureLogged;

    // What the loop was doing when the camera last failed it (connecting, subscribing, renewing, pulling): said in the failure's log line.
    private string _step = "connecting";
    private long _refusedSeen;

    /// <summary>Runs until <paramref name="stopping"/> is cancelled. Never throws for a camera's fault.</summary>
    public async Task RunAsync(CancellationToken stopping)
    {
        paths.Subscribing(camera.Id);
        if (options.StartSpread > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(TimeSpan.FromTicks((long)(Random.Shared.NextDouble() * options.StartSpread.Ticks)), time, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        while (!stopping.IsCancellationRequested)
        {
            DateTimeOffset begun = time.GetUtcNow();
            _step = "connecting";
            try
            {
                CameraEventTarget? login = target();
                if (login is null)
                {
                    paths.Blocked(camera.Id, CameraEventPaths.LoginCannotBeOpenedReason);
                    EndLeftovers();
                    await Task.Delay(options.RecheckNone, time, stopping).ConfigureAwait(false);
                    continue;
                }

                ICameraEventSession? session = await LimitedAsync(options.CallLimit, token => connect(login, token), stopping).ConfigureAwait(false);
                if (session is null)
                {
                    paths.None(camera.Id, CameraEventPaths.NoEventsReason);
                    EndLeftovers();
                    ControlLog.CameraEventsNone(logger, camera.Id, CameraEventPaths.NoEventsReason, (int)options.RecheckNone.TotalHours);
                    await Task.Delay(options.RecheckNone, time, stopping).ConfigureAwait(false);
                    continue;
                }

                paths.Profiles(camera.Id, session.Profiles);
                using (session)
                {
                    if (await RunSessionAsync(session, stopping).ConfigureAwait(false))
                    {
                        continue;
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // Whatever goes wrong with one camera ends its subscription and is tried again; it never ends the loop.
            catch (Exception failure)
#pragma warning restore CA1031
            {
                // A subscription that lived a whole lifetime was a good one: the wait starts again from the short one.
                if (time.GetUtcNow() - begun >= options.Termination)
                {
                    _backoff = options.FirstBackoff;
                }

                string kind = Describe(failure, out string reason);
                string faultCode = FaultCodeOf(failure);
                paths.Failed(camera.Id, reason, _path);
                EndLeftovers();
                int retrySeconds = (int)Math.Ceiling(_backoff.TotalSeconds);
                if (_failureLogged)
                {
                    // A camera that stays away is warned about once; why each new subscription failed is still written, so a long failure
                    // can be read from the log. The health alert tells the owner when it has been gone for five minutes.
                    ControlLog.CameraEventsStillFailing(logger, camera.Id, _step, kind, faultCode, reason, retrySeconds);
                }
                else
                {
                    _failureLogged = true;
                    ControlLog.CameraEventsFailed(logger, camera.Id, _step, kind, faultCode, reason, retrySeconds);
                }

                TimeSpan wait = Spread(_backoff);
                _backoff = TimeSpan.FromTicks(Math.Min(options.MaxBackoff.Ticks, _backoff.Ticks * 2));
                try
                {
                    await Task.Delay(wait, time, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    // A wait with its jitter, never below zero.
    private TimeSpan Spread(TimeSpan wait) =>
        options.Jitter <= 0 ? wait : TimeSpan.FromTicks((long)(wait.Ticks * (1 + (((Random.Shared.NextDouble() * 2) - 1) * options.Jitter))));

    // Events an earlier run left open, when this run learns it cannot hear the camera (no events, a failure) before it hears anything: nothing
    // will confirm them, so they end now (at the time the camera was last heard) and not at some later subscription. Once per run; a later
    // subscription uses the confirmation.
    private void EndLeftovers()
    {
        if (_restartHandled)
        {
            return;
        }

        _restartHandled = true;
        EndStale([.. events.Open().Where(e => e.CameraId == camera.Id && CameraEventSources.IsKnown(e.Source))], heardBefore: null);
    }

    /// <summary>Ends every event of this camera that this loop's sources hold open. For a camera that is gone.</summary>
    public static void CloseAll(OpenEvents log, string cameraId)
    {
        foreach (BoxEvent open in log.Open().Where(e => e.CameraId == cameraId && CameraEventSources.IsKnown(e.Source)))
        {
            if (open.Data.TryGetValue(OpenEvents.KeyName, out string? key))
            {
                log.Close(open.Source, open.Kind, cameraId, key);
            }
        }
    }

    /// <returns>
    /// True when the camera's events cannot be taken (it refuses PullPoint and Basic Notification, or Basic Notification cannot reach the box):
    /// it is looked at again much later.
    /// </returns>
    private async Task<bool> RunSessionAsync(ICameraEventSession session, CancellationToken stopping)
    {
        string vendor = map.VendorOf(session.Manufacturer);
        _path = "pullpoint";
        _step = "subscribing";

        // The subscription's life is counted from when it was asked for, which is never later than the camera counts it from.
        DateTimeOffset subscribeAsked = time.GetUtcNow();
        IEventPullPoint? point = await LimitedAsync(options.CallLimit, token => session.SubscribeAsync(options.Termination, token), stopping).ConfigureAwait(false);
        bool isBasic = false;
        if (point is null && paths.WorkedBy(camera.Id) == "pullpoint")
        {
            // A camera that has had PullPoint working refused it for now (no room for another subscription, say): PullPoint is tried again
            // after the wait. It is not moved to Basic Notification by one refusal.
            throw new SubscriptionRefusedException(session.RefusalCode);
        }

        if (point is null)
        {
            // No PullPoint: the camera is asked to post its notifications to the box instead (Basic Notification, Task 36).
            (point, string? unavailable) = await SubscribeBasicAsync(session, stopping).ConfigureAwait(false);
            if (point is null)
            {
                if (unavailable is null && paths.EverWorked(camera.Id))
                {
                    throw new SubscriptionRefusedException(session.RefusalCode);
                }

                if (unavailable == CameraEventPaths.BasicNeedsReachReason && paths.WorkedBy(camera.Id) == "basic")
                {
                    // A camera that has posted to the box before is failing, not without events: it is tried again after the wait.
                    _path = "basic";
                    throw new BasicUnreachableException();
                }

                await NoneForNowAsync(unavailable ?? "This camera does not offer PullPoint events", stopping).ConfigureAwait(false);
                return true;
            }

            isBasic = true;
            _path = "basic";
            paths.Subscribing(camera.Id, _path);
        }

        // A Basic Notification subscription is renewed at half its termination time; the loop's own pull waits stand in for its posts.
        TimeSpan renewEvery = isBasic ? options.Termination / 2 : options.RenewEvery;

        // Until a Basic Notification subscription has had its first post, it is not receiving, and it gets FirstNotificationWithin to have one.
        bool posted = !isBasic;
        DateTimeOffset firstBy = DateTimeOffset.MaxValue;
        bool unreachable = false;
        bool rerouted = false;

        DateTimeOffset subscribedAt = time.GetUtcNow();
        DateTimeOffset renewedAt = subscribedAt;

        // When the subscription ends unless a renewal is answered, by the life the camera gave it; and when the next renewal is made. A
        // renewal the camera does not answer is tried again at the next of these while the subscription lives (RenewAsync below).
        // The life is what the camera last said, never more than was asked; what was asked until it says. A camera that gives a shorter
        // life than two renewal times is renewed at half of it, as a Basic Notification subscription is.
        TimeSpan life = options.Termination;
        DateTimeOffset endsAt = subscribeAsked + life;
        DateTimeOffset renewAt = subscribedAt + RenewAfter(life, renewEvery);

        // What the camera said of the subscription's life, counted from when it was asked (from), with the next renewal due after at. An
        // answer that does not say keeps the life last known; a life of zero (the subscription ends now) has it renewed at once.
        void Granted(TimeSpan? said, DateTimeOffset from, DateTimeOffset at)
        {
            if (said is { } given && given <= TimeSpan.Zero)
            {
                renewAt = at;
                return;
            }

            if (said is { } known)
            {
                life = known < options.Termination ? known : options.Termination;
            }

            endsAt = from + life;
            renewAt = at + RenewAfter(life, renewEvery);
        }

        Granted(point.Life, subscribeAsked, subscribedAt);
        bool retriedAtOnce = false;

        // When the camera was last heard before this subscription (null at the first of a run): what this subscription does not confirm
        // ended no later than that.
        DateTimeOffset? heardBefore = _heardAt;

        // What is open for this camera now was left by an earlier run or an earlier subscription. The camera is asked to say what is still
        // true (the synchronization point below); what it confirms goes on as the same event, and what it does not is ended at the first
        // notification or after StaleAfter, so that no event stays open for good. An event the pulse folder holds ends by its own timeout.
        _touched.Clear();
        _alternates.NewSubscription();
        List<BoxEvent> stale =
        [
            .. events.Open().Where(e => e.CameraId == camera.Id
                && CameraEventSources.IsKnown(e.Source)
                && !(e.Data.TryGetValue(OpenEvents.KeyName, out string? held) && _folder.IsOpen(e.Source, e.Kind, held))),
        ];
        bool staleEnded = stale.Count == 0;

        // The events the limit ended are confirmed by this subscription the same way, at the same time (ForgetUnconfirmedCuts).
        bool cutsConfirmed = _capped.Count == 0;
        bool restartSession = !_restartHandled;
        bool first = true;
        int pulls = 0;
        int pullNumber = 0;
        try
        {
            // Some cameras send the state of every property when a subscription starts and some only when asked.
            DateTimeOffset synchronizing = time.GetUtcNow();
            try
            {
                await LimitedAsync(options.CallLimit, async token =>
                {
                    await point.SynchronizeAsync(token).ConfigureAwait(false);
                    return true;
                }, stopping).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OnvifException || (error is OperationCanceledException && !stopping.IsCancellationRequested))
            {
                // A camera that does not know the call, or is slow with it, is still pulled from.
                if (error is OperationCanceledException)
                {
                    ControlLog.CameraEventsSynchronizeTimedOut(logger, camera.Id, Seconds(time.GetUtcNow() - synchronizing));
                }
            }

            if (isBasic)
            {
                firstBy = time.GetUtcNow() + options.FirstNotificationWithin;
            }

            while (!stopping.IsCancellationRequested)
            {
                DateTimeOffset now = time.GetUtcNow();
                if (now >= endsAt)
                {
                    // Its life ran out with no answered renewal: what failed is the renewing, whatever the loop did last.
                    _step = "renewing";
                    throw new SubscriptionLapsedException();
                }

                if (now >= renewAt)
                {
                    // A Basic Notification subscription follows the box's address: the route is looked up again at each renewal, and when the
                    // box now reaches the camera from another address (or not at all), the subscription is made again with a new consumer and id.
                    // Silence is no failure: a camera sends nothing when nothing happens.
                    if (isBasic && !SameRoute(await FindRouteAsync(stopping).ConfigureAwait(false)))
                    {
                        rerouted = true;
                        break;
                    }

                    _step = "renewing";
                    try
                    {
                        TimeSpan? said = await LimitedAsync(options.CallLimit, token => point.RenewAsync(options.Termination, token), stopping).ConfigureAwait(false);
                        renewedAt = now;
                        Granted(said, now, now);
                    }
                    catch (Exception error) when (IsMissed(error, stopping))
                    {
                        // No answer is no refusal: the subscription is kept while it lives, pulled from if the pulls still answer, and the
                        // renewal is tried again at the next tick. The last try is due early enough that a pull the camera holds to the
                        // answer limit (PullTimeout + PullMargin) and a renewal answered as slowly as a call may be (CallLimit) still land
                        // before the end, as RenewHeadroom reckons. Only a fault of the camera (it no longer knows the subscription) or the
                        // end of its life makes a new one.
                        DateTimeOffset after = time.GetUtcNow();
                        if (after >= endsAt)
                        {
                            throw new SubscriptionLapsedException();
                        }

                        DateTimeOffset lastTry = endsAt - (options.PullTimeout + options.PullMargin + options.CallLimit);
                        renewAt = now + renewEvery < lastTry ? now + renewEvery : lastTry;
                        if (renewAt < after)
                        {
                            renewAt = after;
                        }

                        if (logger.IsEnabled(LogLevel.Information))
                        {
                            int sinceSubscribed = Seconds(now - subscribedAt);
                            int sinceRenewed = Seconds(now - renewedAt);
                            int waited = Seconds(after - now);
                            int left = Seconds(endsAt - after);
                            int retry = Seconds(renewAt - after);
                            ControlLog.CameraEventsRenewMissed(logger, camera.Id, sinceSubscribed, sinceRenewed, waited, left, retry);
                        }

                        // Past the last try, the next one is made at once: a pull first, which the camera may hold for the whole answer
                        // limit, could carry it past the end. Once only before a pull, so a camera that refuses the connection at once is
                        // not asked again and again.
                        if (renewAt <= after && !retriedAtOnce)
                        {
                            retriedAtOnce = true;
                            continue;
                        }
                    }
                }

                retriedAtOnce = false;
                _step = "pulling";
                DateTimeOffset asked = time.GetUtcNow();
                TimeSpan timeout = Shortest(options.PullTimeout, renewAt - asked);
                if (!posted)
                {
                    timeout = Shortest(timeout, firstBy - asked);
                }

                if (_folder.NextEnd is { } nextEnd)
                {
                    timeout = Shortest(timeout, nextEnd - asked);
                }

                if (_nextLimit is { } limitAt)
                {
                    timeout = Shortest(timeout, limitAt - asked);
                }

                // The wait for the answer is measured from the full pull timeout, not from this pull's shortened one: a camera (Hikvision) that
                // holds an empty pull for its own time, whatever timeout it was asked for, is not a camera that failed. An empty reply is success.
                // The times are such that a renewal made after the longest wait still lands before the subscription ends (RenewHeadroom).
                TimeSpan answerLimit = (timeout > options.PullTimeout ? timeout : options.PullTimeout) + options.PullMargin;
                pullNumber++;
                PullMessagesResult result;
                try
                {
                    result = await LimitedAsync(answerLimit, token => point.PullAsync(timeout, options.PullLimit, token), stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
                {
                    ControlLog.CameraEventsPullTimedOut(logger, camera.Id, pullNumber, Seconds(asked - subscribedAt), Seconds(asked - renewedAt), Seconds(timeout), Seconds(time.GetUtcNow() - asked), Seconds(answerLimit));
                    throw;
                }

                DateTimeOffset arrival = time.GetUtcNow();
                if (pulls < PullsToLog && logger.IsEnabled(LogLevel.Debug))
                {
                    pulls++;
                    int askedSeconds = Seconds(timeout);
                    int heldSeconds = Seconds(arrival - asked);
                    ControlLog.CameraEventsPullHeld(logger, camera.Id, pulls, askedSeconds, heldSeconds, result.Notifications.Count);
                }

                if (!posted)
                {
                    if (result.Notifications.Count == 0 && result.Unreadable == 0)
                    {
                        if (arrival >= firstBy)
                        {
                            // Nothing came of the synchronization point: the camera cannot post to the address it was given.
                            unreachable = true;
                            break;
                        }

                        continue;
                    }

                    posted = true;
                }

                if (first)
                {
                    first = false;
                    if (isBasic)
                    {
                        ControlLog.CameraEventsBasicSubscribed(logger, camera.Id);
                    }
                    else
                    {
                        ControlLog.CameraEventsSubscribed(logger, camera.Id);
                    }
                }

                paths.Receiving(camera.Id, _path);
                _restartHandled = true;
                if (_failureLogged)
                {
                    _failureLogged = false;
                    ControlLog.CameraEventsRecovered(logger, camera.Id);
                }

                bool reconcile = !staleEnded && (result.Notifications.Count > 0 || arrival - subscribedAt >= options.StaleAfter);
                if (reconcile && restartSession)
                {
                    // The first subscription of a run after the box (or this camera's loop) started: what was left open is ended, at the time the
                    // earlier run last heard the camera, before anything new is applied. What the camera says is still on is a fresh event.
                    staleEnded = true;
                    reconcile = false;
                    EndStale(stale, heardBefore);
                }

                int unreadable = result.Unreadable;
                foreach (CameraNotification notification in result.Notifications)
                {
                    if (!Handle(notification, vendor, arrival))
                    {
                        unreadable++;
                    }
                }

                if (reconcile)
                {
                    // A later subscription of the same run: what the camera confirms goes on as the same event, and what it does not is ended
                    // at the time the camera was last heard before this subscription.
                    staleEnded = true;
                    _alternates.DropUnconfirmed();
                    EndStale(stale, heardBefore);
                }

                if (!cutsConfirmed && (result.Notifications.Count > 0 || arrival - subscribedAt >= options.StaleAfter))
                {
                    cutsConfirmed = true;
                    ForgetUnconfirmedCuts();
                }

                if (unreadable > 0)
                {
                    dropped.Add(unreadable, new KeyValuePair<string, object?>("camera", camera.Id));
                    ControlLog.CameraEventsUnreadable(logger, camera.Id, unreadable);
                }

                EndQuietPulses(arrival);
                EndLongEvents(arrival, staleEnded ? null : stale);
                _heardAt = arrival;
                if (arrival - _heardNoted >= options.HeardEvery)
                {
                    NoteHeard(arrival, staleEnded ? null : stale);
                }

                TimeSpan elapsed = arrival - now;
                if (result.Notifications.Count == 0 && result.Unreadable == 0 && elapsed < options.MinPullInterval)
                {
                    // A camera that answers an empty pull at once, whatever timeout it was given, is not asked again at once.
                    await Task.Delay(options.MinPullInterval - elapsed, time, stopping).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            // The box is stopping or the subscription broke: the open events keep the last time the camera was heard, for the next run.
            if (_heardAt is { } heard)
            {
                NoteHeard(heard, staleEnded ? null : stale);
            }

            await UnsubscribeQuietlyAsync(point).ConfigureAwait(false);
        }

        if (unreachable)
        {
            ControlLog.CameraEventsBasicUnheard(logger, camera.Id, (int)options.FirstNotificationWithin.TotalSeconds);
            if (paths.WorkedBy(camera.Id) == "basic")
            {
                _step = "waiting for the camera's first notification";
                // It posted to the box before: failing, tried again after the wait, and the alert says so if it lasts.
                throw new BasicUnreachableException();
            }

            await NoneForNowAsync(CameraEventPaths.BasicNeedsReachReason, stopping).ConfigureAwait(false);
            return true;
        }

        if (rerouted)
        {
            ControlLog.CameraEventsBasicRerouted(logger, camera.Id);
        }

        return false;
    }

    private bool SameRoute(CameraRoute? now) =>
        now is not null && _route is not null && now.Camera.Equals(_route.Camera) && now.Local.Equals(_route.Local);

    private async Task<CameraRoute?> FindRouteAsync(CancellationToken stopping)
    {
        if (basic is null || camera.DeviceService is not { } deviceService)
        {
            return null;
        }

        try
        {
            return await LimitedAsync(options.CallLimit, token => basic.FindRoute(deviceService, token), stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>A camera whose events worked refused a new subscription, with the fault code it gave (untrusted), if any.</summary>
    private sealed class SubscriptionRefusedException(string? faultCode) : Exception("The camera refused a subscription.")
    {
        public string? FaultCode { get; } = faultCode;
    }

    /// <summary>The camera answered no renewal before the subscription's life ran out.</summary>
    private sealed class SubscriptionLapsedException : Exception
    {
        public SubscriptionLapsedException()
            : base("The camera did not answer the renewals, and the subscription ran out.")
        {
        }
    }

    // When the next renewal is due: after the usual time, or half the subscription's life when that is sooner.
    private static TimeSpan RenewAfter(TimeSpan life, TimeSpan renewEvery) => life / 2 < renewEvery ? life / 2 : renewEvery;

    // A renewal the camera did not answer (no reply in time, no connection, a reply that cannot be read), not one it refused.
    private static bool IsMissed(Exception error, CancellationToken stopping) =>
        (error is OperationCanceledException && !stopping.IsCancellationRequested)
        || error is OnvifException { Failure: OnvifFailure.Unreachable or OnvifFailure.UnreadableReply };

    // The camera's fault code, cut down to harmless characters, or "none".
    private static string FaultCodeOf(Exception failure) =>
        ((failure as OnvifException)?.FaultCode ?? (failure as SubscriptionRefusedException)?.FaultCode) is { } code ? StreamAddressShape.Code(code) : "none";

    /// <summary>A camera that has posted to the box before cannot now: no route to it, or nothing came of a new subscription.</summary>
    private sealed class BasicUnreachableException : Exception
    {
        public BasicUnreachableException()
            : base("The camera cannot reach the server.")
        {
        }
    }

    // The camera's events cannot be taken now: its path says why, what an earlier run left open is ended, and it is looked at again much later.
    // A camera that cannot reach the box has events the box cannot take: blocked, never none (2026-10-31).
    private async Task NoneForNowAsync(string reason, CancellationToken stopping)
    {
        if (reason == CameraEventPaths.BasicNeedsReachReason)
        {
            paths.Blocked(camera.Id, reason);
        }
        else
        {
            paths.None(camera.Id, reason);
        }

        EndLeftovers();
        ControlLog.CameraEventsNone(logger, camera.Id, reason, (int)options.RecheckNone.TotalHours);
        await Task.Delay(options.RecheckNone, time, stopping).ConfigureAwait(false);
    }

    // A Basic Notification subscription for a camera with no PullPoint (Task 36): a new id, the box's address on the camera's network and the
    // plain-HTTP port make the consumer address the camera posts to. The point is null when there is none, with the reason the path shows, or
    // with no reason when the camera refused it. The id lives as long as the subscription: it ends before the camera is asked to let go.
    private async Task<(IEventPullPoint? Point, string? Unavailable)> SubscribeBasicAsync(ICameraEventSession session, CancellationToken stopping)
    {
        if (basic is null || camera.DeviceService is not { } deviceService)
        {
            // A watch made without Basic Notification takes none: the camera is one that refused PullPoint, as before Task 36.
            return (null, null);
        }

        if (basic.HttpPort is not int port)
        {
            return (null, basic.BehindProxy ? CameraEventPaths.BasicBehindProxyReason : CameraEventPaths.BasicNeedsHttpReason);
        }

        CameraRoute? route = await FindRouteAsync(stopping).ConfigureAwait(false);
        if (route is null)
        {
            return (null, CameraEventPaths.BasicNeedsReachReason);
        }

        _route = route;
        BasicNotificationSubscription registration = basic.Register(camera.Id, route.Camera);
        try
        {
            Uri consumer = registration.ConsumerAt(route.Local, port);
            IBasicSubscription? subscription = await LimitedAsync(options.CallLimit, token => session.SubscribeBasicAsync(consumer, options.Termination, token), stopping).ConfigureAwait(false);
            if (subscription is null)
            {
                registration.Dispose();
                return (null, null);
            }

            return (new BasicPoint(subscription, registration, time), null);
        }
        catch
        {
            registration.Dispose();
            throw;
        }
    }

    // A Basic Notification subscription seen as a pull point: a pull waits for what the route put in its inbox.
    private sealed class BasicPoint(IBasicSubscription subscription, BasicNotificationSubscription registration, TimeProvider time) : IEventPullPoint
    {
        public Task<PullMessagesResult> PullAsync(TimeSpan timeout, int limit, CancellationToken cancellation) =>
            registration.PullAsync(timeout, limit, time, cancellation);

        public TimeSpan? Life => subscription.Life;

        public Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation) => subscription.RenewAsync(termination, cancellation);

        public Task SynchronizeAsync(CancellationToken cancellation) => subscription.SynchronizeAsync(cancellation);

        public Task UnsubscribeAsync(CancellationToken cancellation)
        {
            // The id ends first, so that it stops working whatever the camera answers.
            registration.Dispose();
            return subscription.UnsubscribeAsync(cancellation);
        }
    }

    // Writes when the camera was last heard to each of its open events, except those left by an earlier run or subscription that this one
    // has not yet confirmed: theirs is the time they were last heard before.
    private void NoteHeard(DateTimeOffset heard, List<BoxEvent>? unconfirmed)
    {
        _heardNoted = heard;
        string text = heard.ToString("O", CultureInfo.InvariantCulture);
        foreach (BoxEvent open in events.Open())
        {
            if (open.CameraId == camera.Id
                && CameraEventSources.IsKnown(open.Source)
                && open.Data.TryGetValue(OpenEvents.KeyName, out string? key)
                && (unconfirmed is null || !unconfirmed.Any(e => e.Id == open.Id)))
            {
                events.Note(open.Source, open.Kind, camera.Id, key, CameraEventData.LastHeard, text);
            }
        }
    }

    // Ends what was left open and not confirmed, at the last time the camera was known to be heard with it open: the later of what the event
    // keeps (written by this run or an earlier one) and when this run last heard the camera; its start when neither is known.
    private void EndStale(List<BoxEvent> stale, DateTimeOffset? heardBefore)
    {
        int ended = 0;
        foreach (BoxEvent open in stale)
        {
            if (!open.Data.TryGetValue(OpenEvents.KeyName, out string? key) || _touched.Contains((open.Source, open.Kind, key)))
            {
                continue;
            }

            DateTimeOffset end = open.StartUtc;
            if (open.Data.TryGetValue(CameraEventData.LastHeard, out string? kept)
                && DateTimeOffset.TryParse(kept, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset noted)
                && noted > end)
            {
                end = noted;
            }

            if (heardBefore is { } heard && heard > end)
            {
                end = heard;
            }

            // Nor later than the longest-event limit allows: the box was not there to end it in time.
            TimeSpan limit = recording.MaxDuration();
            if (end - open.StartUtc > limit && Cut(open, key, limit))
            {
                _alternates.ForgetKey(key);
                ended++;
            }
            else if (events.Close(open.Source, open.Kind, camera.Id, key, end) is not null)
            {
                _alternates.ForgetKey(key);
                ended++;
            }
        }

        if (ended > 0)
        {
            ControlLog.CameraEventsStaleEnded(logger, camera.Id, ended);
        }
    }

    private void EndQuietPulses(DateTimeOffset now)
    {
        foreach (PulseAction action in _folder.Advance(now))
        {
            events.Close(action.Source, action.Kind, camera.Id, action.Key, action.At);
        }
    }

    // A state event the camera ends (off or Deleted): at the camera's time, or at its start plus the limit when that came first (the off was
    // heard after the limit ran out, before the loop's tick ended it). Either way the next on is a new event.
    private void EndState((string Source, string Kind, string Key) id, DateTimeOffset at)
    {
        _capped.Remove(id);
        TimeSpan limit = recording.MaxDuration();
        if (events.Find(id.Source, id.Kind, camera.Id, id.Key) is { } open && at - open.StartUtc > limit)
        {
            Cut(open, id.Key, limit);
            return;
        }

        events.Close(id.Source, id.Kind, camera.Id, id.Key, at);
    }

    // The loop's tick for the longest-event limit (events.max_duration), after each pull: a state event of this camera open that long is
    // ended at its start plus the limit, and waits for the camera's off (_capped). A pull never waits past the next such end (_nextLimit),
    // so a silent camera's event ends on time too. An event the pulse folder holds ends by its own timeout, and one left by an earlier run
    // or subscription that this one has not yet confirmed (unconfirmed) is the stale sweep's.
    private void EndLongEvents(DateTimeOffset now, List<BoxEvent>? unconfirmed)
    {
        TimeSpan limit = recording.MaxDuration();
        DateTimeOffset? next = null;
        foreach (BoxEvent open in events.Open())
        {
            if (open.CameraId != camera.Id
                || !CameraEventSources.IsKnown(open.Source)
                || !open.Data.TryGetValue(OpenEvents.KeyName, out string? key)
                || _folder.IsOpen(open.Source, open.Kind, key)
                || (unconfirmed is not null && unconfirmed.Any(e => e.Id == open.Id)))
            {
                continue;
            }

            DateTimeOffset end = open.StartUtc + limit;
            if (end > now)
            {
                next = next is { } sooner && sooner <= end ? sooner : end;
            }
            else if (Cut(open, key, limit))
            {
                _capped[(open.Source, open.Kind, key)] = open.StartUtc + limit;
            }
        }

        _nextLimit = next;
    }

    // Ends an open event at its start plus the limit, and says so in its data (CameraEventData.Ended).
    private bool Cut(BoxEvent open, string key, TimeSpan limit)
    {
        events.Note(open.Source, open.Kind, camera.Id, key, CameraEventData.Ended, CameraEventData.EndedByLimit);
        if (events.Close(open.Source, open.Kind, camera.Id, key, open.StartUtc + limit) is null)
        {
            return false;
        }

        string words = CameraEventKinds.PlainWords(open.Kind);
        int seconds = (int)Math.Round(limit.TotalSeconds);
        ControlLog.CameraEventCapped(logger, camera.Id, words, seconds);
        return true;
    }

    // A new subscription has heard what the camera says is still on: an event the limit ended whose on it did not confirm went off while
    // the box could not hear it, as the stale sweep reasons, so its next on is a new event. One it confirmed stays ended and quiet.
    private void ForgetUnconfirmedCuts()
    {
        _alternates.DropUnconfirmed();
        foreach ((string Source, string Kind, string Key) id in _capped.Keys.Where(id => !_touched.Contains(id)).ToList())
        {
            _capped.Remove(id);
            _alternates.ForgetKey(id.Key);
        }
    }

    /// <returns>False when the notification could not be made sense of.</returns>
    private bool Handle(CameraNotification notification, string vendor, DateTimeOffset arrival)
    {
        TopicRule rule = map.Resolve(vendor, notification.Topic);
        CameraEventTime stamped = CameraEventTime.Resolve(notification.UtcTime, offsets.OffsetOf(camera.Id), arrival);

        // An event is never dated after it was heard of, whatever a camera's stamp and offset say.
        DateTimeOffset at = stamped.At > arrival ? arrival : stamped.At;
        string key = KeyOf(rule, notification);
        bool read;
        _recorded = true;
        if (notification.Operation != PropertyOperation.None && !rule.Mapped)
        {
            read = HandleStatus(rule, notification, key, at, stamped);
        }
        else if (rule.Shape == TopicShape.State && notification.Operation != PropertyOperation.None)
        {
            read = HandleState(rule, notification, key, at, arrival, stamped);
        }
        else
        {
            read = HandlePulse(rule, notification, key, at, stamped);
        }

        // The event path is alive either way; a notification of a type switched off is counted as not recorded, never as received.
        if (read)
        {
            paths.EventSeen(camera.Id, arrival);
            if (_recorded)
            {
                received.Add(1, new KeyValuePair<string, object?>("camera", camera.Id));
            }
        }

        return read;
    }

    // A state topic of the map is one event from on to off. On with an event open is the same event (a Changed to the value it had, or what
    // a new subscription confirms); on with nothing open is a new one, from the camera's time for a Changed and from when the box heard it for
    // an Initialized (the camera says it is on now, not when it began). Off and Deleted end it. The topics of a group of alternates are one
    // event between them (AlternateOccurrences).
    // An event open for events.max_duration is ended by the loop at its start plus that (EndLongEvents) and kept in _capped: the camera's
    // on that goes on (an Initialized at a new subscription, or a Changed the camera dates no later than the cut) opens nothing, and its off
    // clears it, so that the next on is a new event. A Changed to on that the camera dates after the cut (its stamp, with its clock offset
    // known) is a new detection and opens a new event, so a camera whose state stays on for hours still gives an event
    // for each thing it sees. With no offset known the box cannot tell new from repeated, and waits for the off as before.
    private bool HandleState(TopicRule rule, CameraNotification notification, string key, DateTimeOffset at, DateTimeOffset arrival, CameraEventTime stamped)
    {
        string? group = rule.Alternates;
        string eventKey = group is null ? key : AlternateOccurrences.KeyOf(group);
        var id = (rule.Source, rule.Kind, eventKey);
        if (notification.Operation == PropertyOperation.Deleted)
        {
            if (group is null || _alternates.Off(group, key))
            {
                EndState(id, at);
            }

            return true;
        }

        if (StateOf(rule, notification) is not { } on)
        {
            return false;
        }

        if (!on)
        {
            if (group is null || _alternates.Off(group, key))
            {
                EndState(id, at);
            }

            return true;
        }

        _touched.Add(id);
        // Only the camera's own time can tell a new detection from its old on said again: a time from the arrival is always after the cut.
        bool retrigger = notification.Operation == PropertyOperation.Changed
            && stamped.FromCamera
            && _capped.TryGetValue(id, out DateTimeOffset cutAt)
            && at > cutAt;
        if (retrigger)
        {
            _capped.Remove(id);
        }

        bool opens = group is null || _alternates.On(group, key);
        if ((opens || retrigger) && !_capped.ContainsKey(id))
        {
            // A type switched off makes no event. The alternates still count this topic as on, so that its off finds its pair, and one
            // that was open before the type was switched off still ends when the camera says so.
            if (Recorded(rule))
            {
                bool initialized = notification.Operation == PropertyOperation.Initialized;
                CameraEventTime start = initialized ? new CameraEventTime(arrival, false) : stamped;
                events.Ensure(rule.Source, rule.Kind, camera.Id, eventKey, SeverityOf(rule), MessageOf(rule), initialized ? arrival : at, DataOf(rule, notification, start));
            }
        }

        return true;
    }

    // A topic the map does not name, sent as a property (clock sync, processor usage, last reset...): its current value (Initialized) is no
    // event, nor is a Changed to the value it had; a Changed to another value is a pulse; Deleted ends an open one and never opens one.
    private bool HandleStatus(TopicRule rule, CameraNotification notification, string key, DateTimeOffset at, CameraEventTime stamped)
    {
        var id = (rule.Source, rule.Kind, key);
        switch (notification.Operation)
        {
            case PropertyOperation.Initialized:
                Remember(id, ValueOf(notification));
                return true;

            case PropertyOperation.Deleted:
                _values.Remove(id);
                if (_folder.End(rule.Source, rule.Kind, key))
                {
                    events.Close(rule.Source, rule.Kind, camera.Id, key, at);
                }

                return true;

            default:
                string value = ValueOf(notification);
                if (_values.TryGetValue(id, out string? known) && known == value)
                {
                    return true;
                }

                Remember(id, value);
                return HandlePulse(rule, notification, key, at, stamped);
        }
    }

    // A pulse, or a state topic whose message is no property (it never says false): folded, and ended by the timeout. A mapped topic's
    // current value (Initialized) on a pulse topic is no event, and a pulse on a topic of a group whose event is open is that event.
    private bool HandlePulse(TopicRule rule, CameraNotification notification, string key, DateTimeOffset at, CameraEventTime stamped)
    {
        if (notification.Operation == PropertyOperation.Initialized || (rule.Alternates is { } group && _alternates.IsOpen(group)))
        {
            return true;
        }

        // A pulse of a type switched off is not folded: it makes no event, and one already folded ends by its own timeout. A status value is
        // remembered before this, so switching the type back on never fires on a stale value.
        if (!Recorded(rule))
        {
            return true;
        }

        TimeSpan endAfter = rule.EndAfter ?? TopicMap.UnknownEndAfter;
        _touched.Add((rule.Source, rule.Kind, key));
        IReadOnlyList<PulseAction> actions = _folder.Pulse(rule.Source, rule.Kind, key, at, endAfter);
        if (_folder.Refused > _refusedSeen)
        {
            long refused = _folder.Refused - _refusedSeen;
            _refusedSeen = _folder.Refused;
            dropped.Add(refused, new KeyValuePair<string, object?>("camera", camera.Id));
            int count = (int)Math.Min(refused, int.MaxValue);
            ControlLog.CameraEventsPulsesRefused(logger, camera.Id, count, PulseFolder.MaxOpen);
        }

        foreach (PulseAction action in actions)
        {
            if (action.Change == PulseChange.Started)
            {
                events.Ensure(rule.Source, rule.Kind, camera.Id, key, SeverityOf(rule), MessageOf(rule), action.At, DataOf(rule, notification, stamped));
            }
            else
            {
                events.Close(rule.Source, rule.Kind, camera.Id, key, action.At);
            }
        }

        return true;
    }

    // Whether the settings record the rule's type (events.record.<source>.<kind>), counted as not recorded when they do not. The answer is
    // kept until a settings save, so a change applies to the next event and costs no read per event (CameraEventRecording).
    private bool Recorded(TopicRule rule)
    {
        if (recording.Records(rule.Source, rule.Kind))
        {
            return true;
        }

        _recorded = false;
        notRecorded.Add(1, new KeyValuePair<string, object?>("camera", camera.Id));
        return false;
    }

    private void Remember((string Source, string Kind, string Key) id, string value)
    {
        if (_values.Count < MaxValues || _values.ContainsKey(id))
        {
            _values[id] = value;
        }
    }

    private string MessageOf(TopicRule rule) => $"{camera.Name}: {CameraEventKinds.PlainWords(rule.Kind)}";

    private static EventSeverity SeverityOf(TopicRule rule) => rule.Kind == CameraEventKinds.Tamper ? EventSeverity.Warning : EventSeverity.Info;

    // What a status property says, as a short hash of its data items: two messages with the same items say the same thing.
    private static string ValueOf(CameraNotification notification)
    {
        var value = new StringBuilder();
        foreach (KeyValuePair<string, string> item in notification.Data.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            value.Append(item.Key).Append('=').Append(item.Value).Append('|');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value.ToString())))[..16];
    }

    private static int Seconds(TimeSpan span) => (int)Math.Round(span.TotalSeconds, MidpointRounding.AwayFromZero);

    // The topic and what the message says it is about, as a short hash: two zones of one camera are two events, and the objects of one
    // scene are one. A hash, so that nothing a camera wrote is kept in the key, and the same one after a restart.
    internal static string KeyOf(TopicRule rule, CameraNotification notification)
    {
        var key = new StringBuilder(rule.Topic.ToLowerInvariant());
        foreach (KeyValuePair<string, string> item in notification.Source.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            key.Append('|').Append(item.Key).Append('=').Append(item.Value);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())))[..16];
    }

    private static bool? StateOf(TopicRule rule, CameraNotification notification)
    {
        KeyValuePair<string, string> named = notification.Data.FirstOrDefault(item => string.Equals(item.Key, rule.StateProperty, StringComparison.OrdinalIgnoreCase));
        if (named.Key is not null)
        {
            return AsBool(named.Value);
        }

        // A camera that names its property otherwise is believed when it sends a single truth value.
        KeyValuePair<string, string>[] truths = [.. notification.Data.Where(item => AsBool(item.Value) is not null)];
        return truths.Length == 1 ? AsBool(truths[0].Value) : null;
    }

    private static bool? AsBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => null,
    };

    private static Dictionary<string, string> DataOf(TopicRule rule, CameraNotification notification, CameraEventTime time)
    {
        var data = new Dictionary<string, string> { [CameraEventData.TimeSource] = time.Source };
        if (!rule.Kind.StartsWith(CameraEventKinds.VendorPrefix, StringComparison.Ordinal))
        {
            // Only a topic of the map is recorded; one a camera made up is not kept.
            data[CameraEventData.Topic] = rule.Topic;
        }

        string? name = Find(notification.Source, "Rule", "RuleName");
        if (name is not null && Plain(name, 80) is { Length: > 0 } ruleName)
        {
            data[CameraEventData.Rule] = ruleName;
        }

        string? objectClass = CameraEventKinds.IsObjectClass(rule.Kind) ? rule.Kind : Find(notification.Data, "Class", "ObjectClass", "ClassCandidate");
        if (objectClass is not null && Plain(objectClass, 40).ToLowerInvariant() is { Length: > 0 } cleaned)
        {
            data[CameraEventData.ObjectClass] = cleaned;
        }

        string? likelihood = Find(notification.Data, "Likelihood", "Confidence");
        if (likelihood is not null
            && double.TryParse(likelihood, NumberStyles.Float, CultureInfo.InvariantCulture, out double confidence)
            && confidence is >= 0 and <= 1)
        {
            data[CameraEventData.Confidence] = confidence.ToString("0.####", CultureInfo.InvariantCulture);
        }

        if (rule.Kind == CameraEventKinds.LineCross && data.GetValueOrDefault(CameraEventData.Rule) is { Length: > 0 } line)
        {
            // R3: the camera's own line crossing is a fact of its event, written with it, read by the "line crossed" condition.
            // ONVIF names no way of crossing, so none is kept: a condition asking one way never matches a camera's crossing. A crossing that
            // names no line is no fact: no condition could name it.
            data[EventFacts.LinesKey] = EventFacts.LinesJson([new LineFact(line, LineCrossedCondition.FromCamera, null, time.At.ToUnixTimeMilliseconds())]);
        }

        return data;
    }

    private static string? Find(IReadOnlyList<KeyValuePair<string, string>> items, params string[] names)
    {
        foreach (string name in names)
        {
            KeyValuePair<string, string> found = items.FirstOrDefault(item => string.Equals(item.Key, name, StringComparison.OrdinalIgnoreCase));
            if (found.Key is not null)
            {
                return found.Value;
            }
        }

        return null;
    }

    // Text a camera wrote, kept in an event's data: printable, trimmed, of a bounded length.
    private static string Plain(string text, int length)
    {
        var clean = new StringBuilder(Math.Min(text.Length, length));
        foreach (char c in text)
        {
            if (clean.Length >= length)
            {
                break;
            }

            if (!char.IsControl(c))
            {
                clean.Append(c);
            }
        }

        return clean.ToString().Trim();
    }

    private static TimeSpan Shortest(TimeSpan wanted, TimeSpan available) =>
        TimeSpan.FromTicks(Math.Min(wanted.Ticks, Math.Max(TimeSpan.TicksPerSecond, available.Ticks)));

    private static string Describe(Exception failure, out string reason)
    {
        switch (failure)
        {
            case OnvifException { IsLoginRefused: true }:
                reason = "The camera refused the login.";
                return "login refused";
            case OnvifException onvif:
                reason = onvif.Failure == OnvifFailure.Unreachable ? "The camera does not answer." : "The camera refused or garbled a request.";
                return onvif.Failure.ToString();
            case BasicUnreachableException:
                reason = CameraEventPaths.BasicNeedsReachReason;
                return "unreachable from the camera";
            case SubscriptionRefusedException:
                reason = "The camera refused a subscription.";
                return "refused";
            case SubscriptionLapsedException:
                reason = "The camera did not answer the renewals, and the subscription ran out.";
                return "renewals unanswered";
            case OperationCanceledException:
                reason = "The camera did not answer in time.";
                return "timeout";
            default:
                reason = "The server could not read the camera's events.";
                return failure.GetType().Name;
        }
    }

    private async Task<T> LimitedAsync<T>(TimeSpan limit, Func<CancellationToken, Task<T>> call, CancellationToken stopping)
    {
        using var timeout = new CancellationTokenSource(limit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, timeout.Token);
        return await call(linked.Token).ConfigureAwait(false);
    }

    // A subscription the camera keeps a slot for is let go, quietly and quickly; a camera that does not answer lets it lapse in a minute.
    private async Task UnsubscribeQuietlyAsync(IEventPullPoint point)
    {
        try
        {
            using var quick = new CancellationTokenSource(options.UnsubscribeLimit, time);
            await point.UnsubscribeAsync(quick.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Nothing about letting a subscription go may fail the loop.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Quiet by design.
        }
    }
}
