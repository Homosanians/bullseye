using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Ptz;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>
/// The events socket's word of a follow (<c>{"type":"autotrack","autotrack":…}</c>): started or ended, with the reason and the person where one did it. A follow
/// a filter started names the filter: Live's badge says "Following (rule: <c>filterName</c>)".
/// </summary>
public sealed record AutotrackChangeModel(
    string CameraId,
    string State,
    string TrackId,
    string Label,
    string StartedBy,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? By,
    DateTimeOffset At,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FilterId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FilterName = null);

/// <summary>What a filter's start of a follow came to. Every one but <see cref="Started"/> starts nothing and is never queued.</summary>
public enum AutotrackRuleOutcome
{
    Started,

    /// <summary>The camera follows already (or its follow is ending): the current target is kept.</summary>
    Running,

    /// <summary>A follow ended, and the camera is not back at its return point yet or <c>autotrack.cooldown</c> has not passed since.</summary>
    Cooldown,

    /// <summary>A person or a rule holds the camera (<c>ptz-busy</c>).</summary>
    Busy,

    /// <summary>The camera may not follow (autotrack or detection off, no PTZ that moves, or gone).</summary>
    Off,

    /// <summary>The AI host has no such track (it ended), or does not answer.</summary>
    NothingThere,
}

/// <summary>A filter's start and what it came to; <paramref name="FollowedTrackId"/> is the track followed (the one kept, when <see cref="AutotrackRuleOutcome.Running"/>).</summary>
public sealed record AutotrackRuleStart(AutotrackRuleOutcome Outcome, string? FollowedTrackId = null);

/// <summary>A text message of the event stream about a follow. Added later; a reader ignores a type it does not know.</summary>
public sealed record AutotrackStreamMessage(string Type, AutotrackChangeModel Autotrack);

/// <summary>A message of a camera's follow socket: the target's box at a detector step.</summary>
public sealed record AutotrackBoxMessage(string Type, string TrackId, string Label, AutotrackBoxModel Box, bool Matched, DateTimeOffset At);

/// <summary>A message of a camera's follow socket: the follow ended, and why.</summary>
public sealed record AutotrackEndMessage(string Type, string Reason);

/// <summary>
/// Server-driven autotrack: one loop per followed camera, in the control host. A follow starts from a click on Live (or a
/// filter): the AI host picks the track at the point and streams its box at every detector step. On each box the loop predicts, runs the controller, sends the
/// move through <see cref="PtzService"/> at autotrack's priority, and tells the AI host the image motion the move should cause, so its tracker keeps the
/// track across our own moves. A tick between boxes runs the lost window and the longest follow on.
/// <para>
/// Leases: autotrack holds the camera below a person and a rule. Its lease is short, so a timer of the follow renews it every second for the follow's
/// whole life, the return included, whatever its loop is waiting on; the loop also renews it at each box and tick, which is where a take-over shows first. A
/// person's command takes the camera at once, and the follow ends as taken over, with the camera left where the person has it.
/// </para>
/// <para>
/// Ends: lost for <c>autotrack.lost_after</c>, the longest follow, detection off and the AI host gone bring the camera back to
/// <c>autotrack.return_preset</c> (home when unset or gone); Stop and a take-over leave it where it is; a camera gone lets it go. Automatic autotrack
/// going off under a filter's or Everything's follow (the mode switched to Home; 2026-11-23) stops it, then brings it back as well, unless its
/// position is unknown; a person's follow never reads the mode. The camera is dealt with
/// first and the AI host told after, so a slow AI host never holds the camera up. A follow is the camera's until its end is wholly done: a new click during
/// the return cancels the return (a person wins) and starts once the old follow has ended. In memory: a restart ends every follow and resumes none.
/// </para>
/// </summary>
public sealed class AutotrackService : BackgroundService
{
    /// <summary>How often each follow's loop runs with no box (a plain constant): the detector's step at 5 fps.</summary>
    public static readonly TimeSpan TickEvery = TimeSpan.FromMilliseconds(200);

    /// <summary>How often the follow's timer renews its lease (a plain constant): well inside the lease's 5 s, so a slow call or a long return never lets it lapse.</summary>
    private static readonly TimeSpan RenewEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest a motion (and an end's word to the AI host) waits for the AI host (a plain constant): a motion sent late is of no use, and the loop must get
    /// back to the camera. A motion unanswered counts toward the AI host gone.
    /// </summary>
    private static readonly TimeSpan AiCallLimit = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The longest a pick waits for the AI host (a plain constant). Longer than a motion's: a pick the AI host's camera thread has taken but whose caller gave up
    /// is undone there, and the undo of a pick of the track followed already ends the follow itself. A pick that runs out of time without failing does not count
    /// toward the AI host gone.
    /// </summary>
    private static readonly TimeSpan PickLimit = TimeSpan.FromSeconds(3);

    /// <summary>How many calls of a follow in a row the AI host may leave unanswered before it counts as gone (a plain constant; one may be a timeout).</summary>
    private const int AiGoneAfter = 2;

    /// <summary>
    /// How many commands in a row the camera may refuse or fail before the follow ends as the camera gone (a plain constant). One or two are a reply lost, or a
    /// position read that failed once before an absolute step; three in a row, over at least two step times, is a camera that does not take commands.
    /// </summary>
    private const int CommandFailuresToEnd = 3;

    /// <summary>How many inputs a follow's loop keeps waiting; past it the oldest go (a newer box says more). Ends and settings checks are kept beside it, never dropped.</summary>
    private const int InboxLength = 16;

    private readonly PtzService _ptz;
    private readonly PtzLeases _leases;
    private readonly PtzStore _store;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly AccountStore? _accounts;
    private readonly IAiHost _ai;
    private readonly AutotrackSignals _signals;
    private readonly IAuditLog? _audit;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, Runner> _runners = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _cameraLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AutoStartCooldown> _cooldowns = new(StringComparer.Ordinal);

    /// <summary>The cameras whose pan a follow saw crossing its seam (it turns all the way round), so later follows never learn a pan end on them either.</summary>
    private readonly ConcurrentDictionary<string, bool> _panWraps = new(StringComparer.Ordinal);
    private readonly Lock _listenersGate = new();
    private readonly List<Action<AutotrackChangeModel>> _changes = [];
    private readonly Dictionary<string, List<Action<object>>> _streams = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private int _disposed;

    public AutotrackService(
        PtzService ptz,
        PtzLeases leases,
        PtzStore store,
        CameraStore cameras,
        SettingsStore settings,
        IAiHost ai,
        AutotrackSignals signals,
        TimeProvider time,
        ILoggerFactory loggers,
        AccountStore? accounts = null,
        IAuditLog? audit = null)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        _ptz = ptz;
        _leases = leases;
        _store = store;
        _cameras = cameras;
        _settings = settings;
        _accounts = accounts;
        _ai = ai;
        _signals = signals;
        _audit = audit;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.ApiCategory);
        _signals.Target += Accept;
        _signals.AiGone += AiGone;
        _settings.Changed += Recheck;
        _settings.ActiveModeChanged += Recheck;
        _cameras.Changed += Recheck;
        _ptz.CommandSent += Sent;
        _ptz.PresetReached += PresetReached;
    }

    /// <summary>The cameras followed now, or whose follow is still ending.</summary>
    public IReadOnlyCollection<string> Following => [.. _runners.Keys];

    /// <summary>The detector label of the camera's follow when a filter started it and it is not ending, else null: what a person may take over.</summary>
    public string? RuleFollowLabel(string cameraId) =>
        _runners.TryGetValue(cameraId, out Runner? running) && running.Follow.Starter.ByRule && !running.Finishing ? running.Follow.Label : null;

    /// <summary>
    /// Starts following the target at (<paramref name="x"/>, <paramref name="y"/>) of the camera's picture. <paramref name="released"/>, the starter's own hold of
    /// the camera (their tab), is let go first, so that it does not block autotrack, which holds the camera below a person. A follow still running on the camera
    /// or ending is replaced only once the new pick succeeded (a person's click replaces the target, and wins over a return under way); a pick that fails leaves
    /// it as it was.
    /// </summary>
    /// <exception cref="PtzProblemException">409 <c>ptz-busy</c> while a person or a rule holds the camera; 422 <c>autotrack-nothing-there</c>; 503 <c>autotrack-unavailable</c>.</exception>
    public async Task<AutotrackFollowModel> StartAsync(string cameraId, double x, double y, AutotrackStarter starter, PtzHolder? released, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentNullException.ThrowIfNull(starter);
        SemaphoreSlim gate = _cameraLocks.GetOrAdd(cameraId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _runners.TryGetValue(cameraId, out Runner? old);
        bool oldGone = old is null;
        PtzHolder holder = PtzHolder.Autotrack(cameraId);
        try
        {
            if (released is { } own)
            {
                _leases.Release(cameraId, own);
            }

            EffectiveSettings settings = AutotrackApi.Effective(_settings.Resolve(cameraId), _store.Capabilities(cameraId));

            // The step kind, once per follow (2026-11-15): the camera's steps, pulses where its steps do not turn it, and no follow where nothing does.
            PtzStepRoute route = await RouteAsync(cameraId, cancellationToken).ConfigureAwait(false);
            if (route == PtzStepRoute.None)
            {
                throw CannotTurn();
            }

            FollowReply reply;
            while (true)
            {
                await _ptz.HoldAsync(cameraId, holder, PtzLeases.AutotrackPriority, cancellationToken).ConfigureAwait(false);

                // The pick first: a follow running or ending on the camera is left as it is when the pick fails.
                reply = await StartPickAsync(cameraId, x, y, cancellationToken).ConfigureAwait(false);
                if (old is null || oldGone)
                {
                    break;
                }

                bool replaced = old.TryReplace();
                old.RequestEnd(new Input.End(FollowEnd.Stopped, starter.UserName, null));
                await old.Ended.Task.ConfigureAwait(false);
                oldGone = true;
                if (replaced)
                {
                    // The new pick took the AI host's follow, and the old one, replaced, neither stops that follow nor lets the lease go: both are the new one's.
                    break;
                }

                // The old follow's end had already let the camera go and stopped the AI host's follow, this pick's perhaps: the camera and the pick again.
            }

            return await LaunchAsync(cameraId, reply, settings, route, starter, holder, cancellationToken).ConfigureAwait(false);
        }
        catch when (oldGone)
        {
            // No follow is left to hold the camera: whatever this start took is let go (a person's or a rule's lease is not ours to release).
            _leases.Release(cameraId, holder);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// A filter's start: follows the track <paramref name="trackId"/> that the filter matched, through the same follow as a click, at autotrack's
    /// priority. A follow running or ending on the camera keeps its target; after a follow, nothing starts until the camera is back at its return point and
    /// <c>autotrack.cooldown</c> has passed; a person's or a rule's hold of the camera skips it. Nothing is queued, and nothing throws but a cancellation: the
    /// outcome says what it came to.
    /// </summary>
    /// <param name="x">The track's last box centre from the left, sent with its id so an AI host that does not know <c>track_id</c> picks the same object.</param>
    /// <param name="y">The same from the top.</param>
    /// <param name="label">The track's detector label, for a person first (<c>autotrack.prefer_people</c>); null never moves a running follow.</param>
    /// <param name="sightings">How many of the track's changes passed the filter; 0 never moves a running follow (<see cref="AutotrackTargets.MaySwitch"/>).</param>
    /// <param name="trackStart">When the track began (a frame's time): a track new since a lost target was last seen takes its follow (<see cref="AutotrackTargets.MayTakeOverLost"/>).</param>
    /// <param name="seen">How many of the track's changes passed the filter, whatever <c>autotrack.prefer_people</c> says, for that take-over.</param>
    public async Task<AutotrackRuleStart> StartRuleAsync(
        string cameraId, string trackId, double x, double y, AutotrackStarter starter, CancellationToken cancellationToken, string? label = null, int sightings = 0,
        DateTimeOffset? trackStart = null, int seen = 0)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        ArgumentException.ThrowIfNullOrEmpty(trackId);
        ArgumentNullException.ThrowIfNull(starter);
        SemaphoreSlim gate = _cameraLocks.GetOrAdd(cameraId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        PtzHolder holder = PtzHolder.Autotrack(cameraId);
        bool held = false;
        bool picked = false;
        try
        {
            if (_runners.TryGetValue(cameraId, out Runner? running))
            {
                AutotrackFollow follow = running.Follow;

                // A person first: a filter's follow of a vehicle moves to a person who came into view. A filter's follow whose target is
                // lost moves at once to a track new since, of its label or a better one (2026-11-22). A person's click is never left.
                DateTimeOffset now = _time.GetUtcNow();
                if (follow.Starter.ByPerson || running.Finishing || string.Equals(follow.TrackId, trackId, StringComparison.Ordinal)
                    || !(AutotrackTargets.MaySwitch(follow.Label, follow.Session.StartedAt, label, sightings, now)
                        || AutotrackTargets.MayTakeOverLost(follow.Label, follow.Session.LastMatchedAt, follow.Session.Target.At, label, trackStart, seen, now)))
                {
                    return new AutotrackRuleStart(AutotrackRuleOutcome.Running, follow.TrackId);
                }

                return await SwitchAsync(cameraId, running, trackId, x, y, starter, cancellationToken).ConfigureAwait(false);
            }

            if (_cameras.Find(cameraId) is not { } camera)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Off);
            }

            // An automatic start: autotrack as the active mode has it (Home: off).
            EffectiveSettings settings = AutomaticSettings(cameraId);
            if (AutotrackApi.Off(camera, settings, _store.Capabilities(cameraId)) is not null)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Off);
            }

            if (!MayAutoStart(cameraId, settings.AutotrackCooldown))
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Cooldown);
            }

            // The step kind, as for a click: a camera nothing turns never follows, whatever started it.
            PtzStepRoute route = await RouteAsync(cameraId, cancellationToken).ConfigureAwait(false);
            if (AutotrackApi.Off(camera, settings, _store.Capabilities(cameraId), route) is not null)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Off);
            }

            try
            {
                await _ptz.HoldAsync(cameraId, holder, PtzLeases.AutotrackPriority, cancellationToken).ConfigureAwait(false);
                held = true;
            }
            catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Busy);
            }
            catch (PtzProblemException)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Off);
            }

            FollowReply? reply = null;
            var request = new FollowRequest
            {
                CameraId = cameraId,
                TrackId = trackId,
                X = (float)Math.Clamp(x, 0, 1),
                Y = (float)Math.Clamp(y, 0, 1),
                AtUnixMs = _time.GetUtcNow().ToUnixTimeMilliseconds(),
                Labels = { AutotrackFollow.Labels },
            };
            AiOutcome outcome = await AiCallAsync(cameraId, PickLimit, async token => reply = await _ai.FollowAsync(request, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (outcome != AiOutcome.Answered || reply is null || reply.Refused.Length > 0 || reply.TrackId.Length == 0)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.NothingThere);
            }

            // From here the AI host follows something for us: any way out but a launched follow tells it to stop.
            picked = true;

            // An older AI host picks by the point alone: a track other than the one the filter matched is not this rule's to follow.
            if (!string.Equals(reply.TrackId, trackId, StringComparison.Ordinal))
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.NothingThere);
            }

            try
            {
                await LaunchAsync(cameraId, reply, settings, route, starter, holder, cancellationToken).ConfigureAwait(false);
            }
            catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
            {
                // A person took the camera during the pick: it is theirs, so their lease is not ours to let go.
                held = false;
                return new AutotrackRuleStart(AutotrackRuleOutcome.Busy);
            }
            catch (PtzProblemException)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Off);
            }

            picked = false;
            held = false;
            return new AutotrackRuleStart(AutotrackRuleOutcome.Started, reply.TrackId);
        }
        finally
        {
            // Whatever ended the start after the pick (a person, the camera, a cancellation): the AI host follows nothing for us, and our hold goes.
            if (picked)
            {
                await AiCallAsync(cameraId, AiCallLimit, call => _ai.FollowAsync(new FollowRequest { CameraId = cameraId, Stop = true }, call), CancellationToken.None).ConfigureAwait(false);
            }

            if (held)
            {
                _leases.Release(cameraId, holder);
            }

            gate.Release();
        }
    }

    /// <summary>
    /// A filter's follow moves to a person (<c>autotrack.prefer_people</c>), as a click replaces a target: the person's track picked by its id
    /// first, and only then the old follow ended in its place, so it neither returns the camera, nor lets the lease go, nor starts a cooldown. A pick that fails
    /// keeps the old follow as it was. The caller holds the camera's gate.
    /// </summary>
    private async Task<AutotrackRuleStart> SwitchAsync(string cameraId, Runner old, string trackId, double x, double y, AutotrackStarter starter, CancellationToken cancellationToken)
    {
        AutotrackFollow before = old.Follow;
        var keep = new AutotrackRuleStart(AutotrackRuleOutcome.Running, before.TrackId);
        if (_cameras.Find(cameraId) is not { } camera)
        {
            return keep;
        }

        EffectiveSettings settings = AutomaticSettings(cameraId);
        PtzStepRoute route = await RouteAsync(cameraId, cancellationToken).ConfigureAwait(false);
        if (AutotrackApi.Off(camera, settings, _store.Capabilities(cameraId), route) is not null)
        {
            // The old follow ends by its own check of the settings.
            return keep;
        }

        FollowReply? reply = null;
        var request = new FollowRequest
        {
            CameraId = cameraId,
            TrackId = trackId,
            X = (float)Math.Clamp(x, 0, 1),
            Y = (float)Math.Clamp(y, 0, 1),
            AtUnixMs = _time.GetUtcNow().ToUnixTimeMilliseconds(),
            Labels = { AutotrackFollow.Labels },
        };
        AiOutcome outcome = await AiCallAsync(cameraId, PickLimit, async token => reply = await _ai.FollowAsync(request, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (outcome != AiOutcome.Answered || reply is null || string.Equals(reply.TrackId, before.TrackId, StringComparison.Ordinal))
        {
            // No answer, or a pick of the track followed already: the AI host's follow is as it was, and the person is asked for again at their next change.
            return keep;
        }

        if (reply.Refused.Length > 0 || reply.TrackId.Length == 0)
        {
            // Refused: the AI host's follow is as it was, and the person's track is not there. Said as such, so the starter stops asking for it.
            return new AutotrackRuleStart(AutotrackRuleOutcome.NothingThere, before.TrackId);
        }

        if (!string.Equals(reply.TrackId, trackId, StringComparison.Ordinal))
        {
            // An older AI host picked by the point, and another object: its follow of the old target is gone, so the old follow ends as a stop would.
            old.RequestEnd(new Input.End(FollowEnd.Stopped, null, null));
            return new AutotrackRuleStart(AutotrackRuleOutcome.NothingThere);
        }

        bool replaced = old.TryReplace();
        old.RequestEnd(new Input.End(FollowEnd.Stopped, null, null));
        await old.Ended.Task.ConfigureAwait(false);
        if (!replaced)
        {
            // Its end was its own already (lost, its longest, taken over, switched off): it let the camera go, and its word to the AI host may have come
            // before this pick. No follow is left to own the pick, so the AI host is told to follow nothing; the next match starts afresh, cooldown and all.
            await StopAiAsync(cameraId).ConfigureAwait(false);
            return new AutotrackRuleStart(AutotrackRuleOutcome.Cooldown);
        }

        try
        {
            await LaunchAsync(cameraId, reply, settings, route, starter, old.Holder, cancellationToken).ConfigureAwait(false);
        }
        catch (PtzProblemException problem)
        {
            // The old follow left its place to this one, which did not start: the AI host follows nothing for us, and our lease goes (never a person's).
            await StopAiAsync(cameraId).ConfigureAwait(false);
            if (problem.Type == Problems.PtzBusy)
            {
                return new AutotrackRuleStart(AutotrackRuleOutcome.Busy);
            }

            _leases.Release(cameraId, old.Holder);
            return new AutotrackRuleStart(AutotrackRuleOutcome.Off);
        }
        catch (OperationCanceledException)
        {
            // The box is stopping after the pick: the AI host is told to follow nothing, at best.
            await StopAiAsync(cameraId).ConfigureAwait(false);
            throw;
        }

        ControlLog.AutotrackSwitched(_logger, cameraId, before.TrackId, before.SubLabel ?? before.Label, reply.TrackId, reply.SubLabel.Length > 0 ? reply.SubLabel : reply.Label);
        return new AutotrackRuleStart(AutotrackRuleOutcome.Started, reply.TrackId);
    }

    /// <summary>Tells the AI host to follow nothing on the camera, briefly and whatever it answers.</summary>
    private Task<AiOutcome> StopAiAsync(string cameraId) =>
        AiCallAsync(cameraId, AiCallLimit, call => _ai.FollowAsync(new FollowRequest { CameraId = cameraId, Stop = true }, call), CancellationToken.None);

    /// <summary>
    /// The camera's step kind (2026-11-15): its steps, pulses where its steps do not turn it, and <see cref="PtzStepRoute.None"/> where nothing does. What the
    /// camera lists is read once, as its PTZ view does, so the route is picked from it and not guessed.
    /// </summary>
    private async Task<PtzStepRoute> RouteAsync(string cameraId, CancellationToken cancellationToken)
    {
        if (_store.Capabilities(cameraId)?.Node is null)
        {
            try
            {
                await _ptz.CapabilitiesAsync(cameraId, cancellationToken).ConfigureAwait(false);
            }
            catch (PtzProblemException)
            {
                // The camera does not answer now: the steps are tried, as before.
            }
        }

        return _ptz.Route(cameraId);
    }

    /// <summary>
    /// Makes the follow of a pick and starts its loop and its renewal. The lease is renewed first, since the pick may have taken a good part of its 5 s; the
    /// follow's own timer renews it from here. The caller holds the camera's gate.
    /// </summary>
    private async Task<AutotrackFollowModel> LaunchAsync(string cameraId, FollowReply reply, EffectiveSettings settings, PtzStepRoute route, AutotrackStarter starter, PtzHolder holder, CancellationToken cancellationToken)
    {
        await _ptz.HoldAsync(cameraId, holder, PtzLeases.AutotrackPriority, cancellationToken).ConfigureAwait(false);
        DateTimeOffset now = _time.GetUtcNow();
        var follow = new AutotrackFollow(cameraId, reply, now, AutotrackFollow.TuningFor(settings, _store.Capabilities(cameraId), route), AutotrackFollow.LimitsFor(settings), starter);
        var runner = new Runner(follow, holder, CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token));
        if (_panWraps.ContainsKey(cameraId))
        {
            runner.Range.KnowPanWraps();
        }

        _runners[cameraId] = runner;

        // The settings were read before the route, the hold and the pick: a change meanwhile (a switch to Home at a schedule boundary) found no runner to
        // check, so the loop checks once at its first input.
        runner.RequestCheck();
        runner.Renewing = Task.Run(() => RenewAsync(runner), CancellationToken.None);
        runner.Loop = Task.Run(() => LoopAsync(runner), CancellationToken.None);
        string label = follow.SubLabel ?? follow.Label;
        string startedBy = StartedBy(starter);
        string mode = follow.Tuning.Mode switch
        {
            AutotrackMoveKind.Continuous => "continuous",
            AutotrackMoveKind.Pulses => "pulses",
            _ => "steps",
        } + (follow.Tuning.Zoom ? ", zoom" : string.Empty);
        ControlLog.AutotrackStarted(_logger, cameraId, reply.TrackId, label, startedBy, mode);
        if (starter.ByPerson)
        {
            Audit(cameraId, starter, $"{starter.UserName} started a follow of a {label} on {CameraName(cameraId)}.");
        }

        Publish(new AutotrackChangeModel(cameraId, "started", reply.TrackId, label, startedBy, null, starter.UserName, now, starter.FilterId, starter.FilterName));
        return new AutotrackFollowModel(reply.TrackId, label);
    }

    /// <summary>Whether a filter may start a follow on the camera now: no follow has ended there yet, or it is back at its return point and the cooldown passed.</summary>
    private bool MayAutoStart(string cameraId, TimeSpan cooldown)
    {
        if (!_cooldowns.TryGetValue(cameraId, out AutoStartCooldown? state))
        {
            return true;
        }

        lock (state)
        {
            return state.MayStart(_time.GetUtcNow(), cooldown);
        }
    }

    private void CooldownOf(string cameraId, Action<AutoStartCooldown> change)
    {
        AutoStartCooldown state = _cooldowns.GetOrAdd(cameraId, _ => new AutoStartCooldown());
        lock (state)
        {
            change(state);
        }
    }

    /// <summary>A go-home the camera took brings it back: after a Stop or a take-over the camera stays put until it is sent home.</summary>
    /// <summary>
    /// A go-to-preset the camera took, by anyone: at <c>autotrack.return_preset</c> the camera is back, as a go-home brings it back. A Stop or a take-over
    /// leaves the camera where it is, and a person sending it to its return point is what lets filters start follows again.
    /// </summary>
    private void PresetReached(string cameraId, string key)
    {
        if (_cooldowns.ContainsKey(cameraId) && string.Equals(_settings.Resolve(cameraId).Settings.AutotrackReturnPreset, key, StringComparison.Ordinal))
        {
            CooldownOf(cameraId, state => state.Back(_time.GetUtcNow()));
        }
    }

    /// <summary>
    /// Whether a filter's start waits for the camera to come back to its return point: a follow ended and the camera has not been back since. The
    /// camera's Autotrack card says so, as nothing else would show why its rule starts nothing.
    /// </summary>
    public bool WaitingForReturn(string cameraId)
    {
        if (!_cooldowns.TryGetValue(cameraId, out AutoStartCooldown? state) || _runners.ContainsKey(cameraId))
        {
            return false;
        }

        lock (state)
        {
            return !state.IsBack;
        }
    }

    private void Sent(PtzCommandFact fact)
    {
        if (fact.Kind == PtzCommandKind.HomeReached && _cooldowns.ContainsKey(fact.CameraId))
        {
            CooldownOf(fact.CameraId, state => state.Back(fact.At));
        }
    }

    /// <summary>The first pick of a start, of at most <see cref="PickLimit"/>; the API's problem when there is nothing to follow or the AI host does not answer.</summary>
    private async Task<FollowReply> StartPickAsync(string cameraId, double x, double y, CancellationToken cancellationToken)
    {
        FollowReply? reply = null;
        var request = new FollowRequest { CameraId = cameraId, X = (float)x, Y = (float)y, AtUnixMs = _time.GetUtcNow().ToUnixTimeMilliseconds(), Labels = { AutotrackFollow.Labels } };
        AiOutcome outcome = await AiCallAsync(cameraId, PickLimit, async token => reply = await _ai.FollowAsync(request, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (outcome != AiOutcome.Answered || reply is null)
        {
            throw Unavailable();
        }

        if (reply.Refused.Length > 0 || reply.TrackId.Length == 0)
        {
            throw reply.Refused == "nothing_there" ? NothingThere() : Unavailable();
        }

        return reply;
    }

    /// <summary>Ends the camera's follow by Stop: the camera stops where it is. False when nothing was followed.</summary>
    public async Task<bool> StopAsync(string cameraId, AutotrackStarter? by, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        SemaphoreSlim gate = _cameraLocks.GetOrAdd(cameraId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_runners.TryGetValue(cameraId, out Runner? runner) || runner.Finishing)
            {
                return false;
            }

            runner.RequestEnd(new Input.End(FollowEnd.Stopped, by?.UserName, by));
            await runner.Ended.Task.ConfigureAwait(false);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The camera's follow now: <c>idle</c>, <c>following</c> or <c>lost</c>.</summary>
    public AutotrackStateModel State(string cameraId)
    {
        if (!_runners.TryGetValue(cameraId, out Runner? runner) || runner.Finishing || runner.Follow.Session.State == FollowState.Ended)
        {
            return new AutotrackStateModel("idle", null, null, null, null, null, null);
        }

        AutotrackFollow follow = runner.Follow;
        PictureBox box = follow.Box;
        return new AutotrackStateModel(
            follow.Session.State == FollowState.Lost ? "lost" : "following",
            follow.TrackId,
            follow.SubLabel ?? follow.Label,
            StartedBy(follow.Starter),
            follow.Starter.UserName,
            follow.Session.StartedAt,
            new AutotrackBoxModel(box.Left, box.Top, box.Width, box.Height),
            follow.Starter.FilterId,
            follow.Starter.FilterName);
    }

    /// <summary>
    /// Each follow under way as its start, for an events socket that has just opened: a viewer who opens Live during a follow
    /// sees its Following badge. A follow already ending is left out; its end comes as a change.
    /// </summary>
    public IReadOnlyList<AutotrackChangeModel> Running()
    {
        var running = new List<AutotrackChangeModel>();
        foreach (Runner runner in _runners.Values)
        {
            AutotrackFollow follow = runner.Follow;
            if (runner.Finishing || follow.Session.State == FollowState.Ended)
            {
                continue;
            }

            running.Add(new AutotrackChangeModel(
                follow.CameraId, "started", follow.TrackId, follow.SubLabel ?? follow.Label, StartedBy(follow.Starter), null, follow.Starter.UserName, follow.Session.StartedAt,
                follow.Starter.FilterId, follow.Starter.FilterName));
        }

        return running;
    }

    /// <summary>Listens to every follow's start and end, for the events socket. Dispose the result to stop.</summary>
    public IDisposable Subscribe(Action<AutotrackChangeModel> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_listenersGate)
        {
            _changes.Add(listener);
        }

        return new Unsubscriber(() =>
        {
            lock (_listenersGate)
            {
                _changes.Remove(listener);
            }
        });
    }

    /// <summary>Listens to one camera's follow: its boxes (<see cref="AutotrackBoxMessage"/>) and its end (<see cref="AutotrackEndMessage"/>). Dispose the result to stop.</summary>
    public IDisposable Watch(string cameraId, Action<object> listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        lock (_listenersGate)
        {
            if (!_streams.TryGetValue(cameraId, out List<Action<object>>? listeners))
            {
                listeners = [];
                _streams[cameraId] = listeners;
            }

            listeners.Add(listener);
        }

        return new Unsubscriber(() =>
        {
            lock (_listenersGate)
            {
                if (_streams.TryGetValue(cameraId, out List<Action<object>>? listeners) && listeners.Remove(listener) && listeners.Count == 0)
                {
                    _streams.Remove(cameraId);
                }
            }
        });
    }

    /// <summary>
    /// For tests, which move a clock of their own: waits until every follow's loop has handled what it was given so far, or has ended, or waits on an AI host's
    /// answer, which only that clock ends (<see cref="AiCallLimit"/>), so the test must move it on. Never on real time, which a loaded machine stretches: a
    /// loop that has not taken its box yet is waited for, however slow. Throws after <see cref="SettleGuard"/>, so a loop stuck for good fails its test.
    /// </summary>
    internal async Task SettledAsync()
    {
        foreach (Runner runner in _runners.Values)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (runner.Inbox.Writer.TryWrite(new Input.Mark(done)))
            {
                await Task.WhenAny(done.Task, runner.Ended.Task, runner.WhenWaitingOnAi()).WaitAsync(SettleGuard, TimeProvider.System).ConfigureAwait(false);
            }
        }
    }

    /// <summary>How long <see cref="SettledAsync"/> waits for a loop before it gives up and throws (real time, for tests only).</summary>
    private static readonly TimeSpan SettleGuard = TimeSpan.FromMinutes(2);

    /// <summary>One box of the AI host's target stream: to its camera's follow, if any.</summary>
    internal void Accept(TargetBox box)
    {
        if (_runners.TryGetValue(box.CameraId, out Runner? runner))
        {
            runner.Inbox.Writer.TryWrite(new Input.Box(box));
        }
    }

    /// <summary>The AI host's watch ended: every follow ends as the AI host gone, and the camera goes back.</summary>
    internal void AiGone()
    {
        foreach (Runner runner in _runners.Values)
        {
            runner.RequestEnd(new Input.End(FollowEnd.AiGone, null, null));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickEvery, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                foreach (Runner runner in _runners.Values)
                {
                    runner.Inbox.Writer.TryWrite(Input.Tick.Instance);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// A restart ends every follow and resumes none: the loops and their renewals end where they are, with no return, so autotrack's short lease lets the
    /// camera go within 5 s (and an expired lease stops it). The AI host is asked, briefly, to follow nothing.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Runner[] running = [.. _runners.Values];
        await _stopping.CancelAsync().ConfigureAwait(false);
        foreach (Runner runner in running)
        {
            runner.Inbox.Writer.TryComplete();
        }

        foreach (Runner runner in running)
        {
            await AiCallAsync(runner.Follow.CameraId, AiCallLimit, token => _ai.FollowAsync(new FollowRequest { CameraId = runner.Follow.CameraId, Stop = true }, token), cancellationToken).ConfigureAwait(false);
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(running.Select(runner => runner.Ended.Task)).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public override void Dispose()
    {
        // Registered as itself and as a hosted service: disposed twice.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _signals.Target -= Accept;
        _signals.AiGone -= AiGone;
        _settings.Changed -= Recheck;
        _settings.ActiveModeChanged -= Recheck;
        _cameras.Changed -= Recheck;
        _ptz.CommandSent -= Sent;
        _ptz.PresetReached -= PresetReached;
        _stopping.Cancel();
        _stopping.Dispose();
        foreach (SemaphoreSlim gate in _cameraLocks.Values)
        {
            gate.Dispose();
        }

        base.Dispose();
    }

    private void Recheck()
    {
        foreach (Runner runner in _runners.Values)
        {
            runner.RequestCheck();
        }
    }

    private async Task LoopAsync(Runner runner)
    {
        try
        {
            await foreach (Input input in runner.Inbox.Reader.ReadAllAsync(runner.Cancel.Token).ConfigureAwait(false))
            {
                if (input is Input.Mark mark)
                {
                    mark.Done.TrySetResult();
                    continue;
                }

                Input.End? end = runner.PendingEnd ?? (runner.TakeCheck() ? Check(runner) : null) ?? await StepAsync(runner, input).ConfigureAwait(false);
                if (end is not null)
                {
                    await FinishAsync(runner, end).ConfigureAwait(false);
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (runner.Cancel.IsCancellationRequested)
        {
            // The box is stopping: nothing more is sent, and nothing is resumed.
        }
        catch (Exception error)
        {
            // Anything else ends the follow, so that no camera is left marked as followed by a loop that is gone. Only once: an end that failed is not run again.
            ControlLog.AutotrackFailed(_logger, runner.Follow.CameraId, error.GetType().Name);
            await FinishAsync(runner, new Input.End(FollowEnd.CameraGone, null, null)).ConfigureAwait(false);
        }
        finally
        {
            await runner.StopRenewingAsync().ConfigureAwait(false);

            // Last: until here the camera is this follow's, and a new start waits for it.
            _runners.TryRemove(new KeyValuePair<string, Runner>(runner.Follow.CameraId, runner));
            runner.Ended.TrySetResult();
            while (runner.Inbox.Reader.TryRead(out Input? left))
            {
                (left as Input.Mark)?.Done.TrySetResult();
            }

            runner.Dispose();
        }
    }

    /// <summary>
    /// The settings, the cameras or the active mode changed: the end it comes to (the camera deleted, detection off, autotrack or PTZ controls off), or null.
    /// A person's follow reads autotrack without the mode, so "Home: off" never ends it. An automatic follow (a filter's, Everything's) reads it as the
    /// active mode has it, and when that is off it stops and goes back to its return point (<see cref="Input.End.Return"/>): no one drives it, and a camera
    /// left looking away keeps its zones paused, Home's own filters among them. PTZ controls off end every follow where it is, and take the camera home
    /// themselves (<see cref="PtzService.ReturnSwitchedOffAsync"/>).
    /// </summary>
    private Input.End? Check(Runner runner)
    {
        string cameraId = runner.Follow.CameraId;
        if (_cameras.Find(cameraId) is null)
        {
            return new Input.End(FollowEnd.CameraGone, null, null);
        }

        EffectiveSettings settings = runner.Follow.Starter.ByRule ? AutomaticSettings(cameraId) : AutotrackApi.Effective(_settings.Resolve(cameraId), _store.Capabilities(cameraId));
        return !settings.DetectionEnabled ? new Input.End(FollowEnd.DetectionOff, null, null)
            : !settings.PtzEnabled ? new Input.End(FollowEnd.Stopped, null, null)
            : !settings.AutotrackEnabled ? new Input.End(FollowEnd.Stopped, null, null, Return: runner.Follow.Starter.ByRule)
            : null;
    }

    /// <summary>
    /// The camera's settings for an automatic follow (a filter's, Everything's): its own, with <c>autotrack.enabled</c> as the active mode has it
    /// (<see cref="AutotrackDefault.Automatic"/>). A person's click reads <see cref="AutotrackApi.Effective"/> without the mode.
    /// </summary>
    private EffectiveSettings AutomaticSettings(string cameraId)
    {
        ResolvedSettings own = _settings.Resolve(cameraId);
        PtzCapabilities? capabilities = _store.Capabilities(cameraId);
        EffectiveSettings settings = AutotrackApi.Effective(own, capabilities);
        bool enabled = AutotrackDefault.Automatic(own, _settings.ResolveActive(cameraId), capabilities);
        return enabled == settings.AutotrackEnabled ? settings : settings with { AutotrackEnabled = enabled };
    }

    /// <summary>One input of a follow's loop; the end it comes to, or null to go on.</summary>
    private async Task<Input.End?> StepAsync(Runner runner, Input input)
    {
        AutotrackFollow follow = runner.Follow;
        string cameraId = follow.CameraId;
        if (input is Input.Box)
        {
            // A box is the AI host alive, whatever its other calls did.
            runner.Unreached = 0;
        }

        // The heartbeat: where a take-over shows first.
        if (await HeartbeatAsync(runner).ConfigureAwait(false) is { } lostTo)
        {
            return lostTo;
        }

        // Before the first move, how far the camera is zoomed: for the zoom, and for its speeds (zoomed in, they turn the picture faster).
        if ((follow.Tuning.Zoom || follow.Tuning.ZoomReadTrusted) && !runner.ZoomRead)
        {
            runner.ZoomRead = true;
            follow.Controller.ReadZoom((await _ptz.ReadPlaceAsync(cameraId, runner.Cancel.Token).ConfigureAwait(false))?.ZoomLevel, settled: false);
        }

        DateTimeOffset now = _time.GetUtcNow();
        // A held end lets go after a while: a held axis sends no command, so no read would let it go.
        runner.Range.Expire(now);
        follow.Controller.Blocked = runner.Range.Blocked;
        follow.Controller.Room = runner.Range.Room;
        AutotrackDecision decision = input is Input.Box box ? follow.Target(box.Target, now) : follow.Tick(now);
        if (decision.AiEnded)
        {
            return new Input.End(FollowEnd.AiGone, null, null);
        }

        if (decision.State == FollowState.Ended)
        {
            return new Input.End(follow.Session.End, null, null);
        }

        if (input is Input.Box { Target: { Lost: false } seen } && string.Equals(seen.TrackId, follow.TrackId, StringComparison.Ordinal))
        {
            PictureBox at = follow.Box;
            Stream(cameraId, new AutotrackBoxMessage("box", follow.TrackId, follow.SubLabel ?? follow.Label, new AutotrackBoxModel(at.Left, at.Top, at.Width, at.Height), seen.Matched, DateTimeOffset.FromUnixTimeMilliseconds(seen.AtUnixMs)));
        }

        if (decision.Command is { } sending)
        {
            LogCommand(cameraId, sending, follow.Controller.LastPlan, Equals(sending, runner.LastCommand));
            runner.LastCommand = sending;
        }

        if (decision.Command is { } command && await SendAsync(runner, command, decision.Motion).ConfigureAwait(false) is { } failed)
        {
            return failed;
        }

        return decision.Retake ? await RetakeAsync(runner, now).ConfigureAwait(false) : null;
    }

    /// <summary>Renews autotrack's lease from the loop; the end as taken over when a person or a rule has the camera.</summary>
    private async Task<Input.End?> HeartbeatAsync(Runner runner)
    {
        string cameraId = runner.Follow.CameraId;
        try
        {
            await _ptz.HoldAsync(cameraId, runner.Holder, PtzLeases.AutotrackPriority, runner.Cancel.Token).ConfigureAwait(false);
            return null;
        }
        catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
        {
            return new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null);
        }
        catch (PtzProblemException problem) when (problem.Status == StatusCodes.Status404NotFound)
        {
            return new Input.End(FollowEnd.CameraGone, null, null);
        }
    }

    /// <summary>
    /// The follow's own renewal of its lease, every <see cref="RenewEvery"/> for its whole life, the return included: a loop that waits on a slow call never lets
    /// the 5 s lease lapse. It stops once the follow lets the camera go, or when a person or a rule has taken it (which ends the follow).
    /// </summary>
    private async Task RenewAsync(Runner runner)
    {
        string cameraId = runner.Follow.CameraId;
        CancellationToken token = runner.Renewal;
        try
        {
            while (true)
            {
                await Task.Delay(RenewEvery, _time, token).ConfigureAwait(false);
                try
                {
                    await _ptz.HoldAsync(cameraId, runner.Holder, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                }
                catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
                {
                    // Taken: the follow ends, and a return under way was stopped by the person's own command.
                    runner.RequestEnd(new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null));
                    return;
                }
                catch (PtzProblemException)
                {
                    // The camera is being deleted: the loop's check ends the follow.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The follow let the camera go, or the box is stopping.
        }
    }

    /// <summary>
    /// Every command a follow sends (2026-11-16, the drift fix): a move with the point aimed at, the target's box, the velocity used and the motion planned;
    /// a stop or a zoom with its values. A changed command at Information, the same one sent again (<paramref name="repeat"/>: a continuous move renewed) at
    /// Debug. The camera's id only, never its address.
    /// </summary>
    private void LogCommand(string cameraId, AutotrackCommand command, AutotrackPlan? plan, bool repeat)
    {
        LogLevel level = repeat ? LogLevel.Debug : LogLevel.Information;
        if (!_logger.IsEnabled(level))
        {
            return;
        }

        if (plan is null)
        {
            ControlLog.AutotrackCommandSent(_logger, level, cameraId, command);
            return;
        }

        PictureBox box = plan.Box;
        ControlLog.AutotrackMove(
            _logger, level, cameraId, command, plan.Mode, plan.AimX, plan.AimY, box.Left, box.Top, box.Width, box.Height, plan.PaceRight, plan.PaceUp, plan.PlannedRight, plan.PlannedUp, plan.Capped);
    }

    /// <summary>Sends a move at autotrack's priority and then its image motion to the AI host; the end it comes to, or null.</summary>
    private async Task<Input.End?> SendAsync(Runner runner, AutotrackCommand command, PtzMotion? motion)
    {
        string cameraId = runner.Follow.CameraId;
        CancellationToken token = runner.Cancel.Token;
        // From when the camera could take it: a command queued behind a zoom under way is not late for that wait.
        DateTimeOffset asked = _time.GetUtcNow();
        asked = runner.Follow.Controller.ZoomDone is { } zoomDone && zoomDone > asked ? zoomDone : asked;
        DateTimeOffset sentAt = default;
        try
        {
            switch (command)
            {
                case AutotrackStep step:
                    // A step whose kind has not been seen to work yet is checked first (the click chain), so its motion reaches the AI host only once the
                    // check is done, a few seconds late, for that one step: sent before, it would shift every box by a turn the camera may not have made,
                    // which breaks retakes worse than one late shift. From then on the record decides at once and nothing waits.
                    PtzActionResult stepped = await _ptz.CenterAsync(cameraId, runner.Holder, step.X, step.Y, null, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                    if (stepped.Method == "pulse" && _ptz.Route(cameraId) == PtzStepRoute.None)
                    {
                        // Neither its steps nor short turns turned it: the follow cannot go on, and nothing is sent back to a camera that does not turn.
                        runner.Follow.Controller.Revert();
                        return new Input.End(FollowEnd.CannotTurn, null, null);
                    }

                    if (stepped.Method == "pulse")
                    {
                        // The camera's steps were just seen not to turn it, and the click chain turned it by a pulse: the follow goes on with pulses. The
                        // step's motion never happened (the steps did not turn it, and the chain's pulse is seconds past): it is forgotten, not sent.
                        runner.Follow.Controller.Revert();
                        motion = null;
                        runner.Follow.Controller.Retune(AutotrackFollow.PulseTuning(_settings.Resolve(cameraId).Settings, _store.Capabilities(cameraId)));
                        ControlLog.AutotrackPulses(_logger, cameraId);
                    }

                    break;
                case AutotrackPulse pulse:
                    await _ptz.PulseAsync(cameraId, runner.Holder, pulse.Plan, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                    break;
                case AutotrackVelocity velocity:
                    // One timed move (2026-11-23): it ends on its timeout, with no watchdog grace after it, as the controller sends nothing more until then.
                    await _ptz.MoveAsync(
                        cameraId, runner.Holder, velocity.Pan, velocity.Tilt, 0, velocity.Timeout, PtzLeases.AutotrackPriority, token, grace: TimeSpan.Zero).ConfigureAwait(false);
                    break;
                case AutotrackZoom zoom:
                    // A timed zoom while the camera is otherwise still, by continuous zoom whatever turns it (steps, pulses or continuous moves).
                    // The call returns once the zoom is over, so its motion goes to the AI host as soon as the camera took the zoom, while it still lies
                    // ahead (the camera starts after its delay), and never for a zoom it refused. A zoom cut short (a person's command, the box stopping
                    // the script) is cut at the AI host too, and the zoom read again.
                    PtzMotion? planned = motion;
                    motion = null;
                    bool? told = null;
                    try
                    {
                        await _ptz.ZoomForAsync(cameraId, runner.Holder, zoom.Velocity, zoom.Length, PtzLeases.AutotrackPriority, token, async () =>
                        {
                            told = planned is null || await SendMotionAsync(planned, token).ConfigureAwait(false);
                        }).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested && told is not null)
                    {
                        DateTimeOffset cut = _time.GetUtcNow();
                        runner.Follow.Controller.CutZoom(cut);
                        await SendMotionAsync(AutotrackFollow.Cut(cameraId, cut), CancellationToken.None).ConfigureAwait(false);
                        runner.Follow.Controller.ReadZoom((await _ptz.ReadPlaceAsync(cameraId, CancellationToken.None).ConfigureAwait(false))?.ZoomLevel, settled: false);
                        throw;
                    }

                    if (told is { } reached && Reached(runner, reached) is { } unreached)
                    {
                        return unreached;
                    }

                    break;
                default:
                    await _ptz.StopAsync(cameraId, runner.Holder, false, PtzLeases.AutotrackPriority, token).ConfigureAwait(false);
                    break;
            }

            // When the camera took it: its delay counts from here, not from before a slow send.
            sentAt = _time.GetUtcNow();
            runner.CommandFailures = 0;
            if (command is AutotrackVelocity or AutotrackStop && sentAt - asked > runner.Follow.Controller.Tuning.CommandDelay)
            {
                // A move or a stop answered late (a zoom, a pulse or a step's click chain runs on before it answers, on purpose): the camera took it on a box
                // older than the decision knew, so the next decision waits for a box from about its answer.
                runner.Follow.Controller.AnsweredLate(sentAt);
            }
        }
        catch (PtzProblemException problem) when (problem.Type == Problems.PtzBusy)
        {
            // A person's take-over shows here as a 409 on our next command: the follow ends, and the camera stays theirs.
            return new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null);
        }
        catch (PtzProblemException problem) when (problem.Status == StatusCodes.Status404NotFound)
        {
            return new Input.End(FollowEnd.CameraGone, null, null);
        }
        catch (PtzProblemException problem)
        {
            ControlLog.AutotrackCommandFailed(_logger, cameraId, problem.Type, problem.Title);
            return Failed(runner, _time.GetUtcNow());
        }
        catch (PtzActorDeadException)
        {
            // The camera's PTZ loop ended; the service makes it again at the next command unless the camera is gone.
            ControlLog.AutotrackCommandFailed(_logger, cameraId, nameof(PtzActorDeadException), "The camera's PTZ loop ended");
            return Failed(runner, _time.GetUtcNow());
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // A step's script was stopped: by a person who took the camera, or by our own next command.
            if (_leases.Current(cameraId) is { } held && held.Holder != runner.Holder)
            {
                return new Input.End(FollowEnd.TakenOver, HolderName(cameraId), null);
            }

            return null;
        }

        if (motion is not null && Reached(runner, await SendMotionAsync(motion, token).ConfigureAwait(false)) is { } gone)
        {
            return gone;
        }

        // Where the camera points now, for the end of its range: a move that way would turn nothing (own motion comes from the reported position there). Taken
        // right after the command, before its delay has passed: the watch learns an end only from reads a delay past the asking (2026-11-22, Dune).
        if (await _ptz.ReadPlaceAsync(cameraId, token).ConfigureAwait(false) is { } place)
        {
            // And how far it is zoomed: zoomed in, its speeds turn the picture faster, and a zoom goes no further than the range.
            runner.Follow.Controller.ReadZoom(place.ZoomLevel, settled: command is AutotrackZoom);
            EffectiveSettings settings = AutotrackApi.Effective(_settings.Resolve(cameraId), _store.Capabilities(cameraId));
            var axes = new PtzAxes(settings.PtzSwapAxes, settings.PtzInvertPan, settings.PtzInvertTilt);
            var times = new PtzReadTimes(sentAt, _time.GetUtcNow(), runner.Follow.Controller.Tuning.CommandDelay);
            PtzEndLearnt? learnt = runner.Range.Read(
                place.Position, place.Pan, place.Tilt, axes, settings.PtzViewPanShare ?? PtzGeometry.WidePanShare, settings.PtzViewTiltShare ?? PtzGeometry.WideTiltShare, PtzRangeWatch.Asked(command), times);
            if (learnt is not null && runner.EndsLogged.Add((learnt.Axis, learnt.End)))
            {
                // Once a follow for each end: the next time an axis will not move, the box's log says where it was held.
                ControlLog.AutotrackEndHeld(_logger, cameraId, learnt.Axis, learnt.End > 0 ? "top" : "bottom", learnt.At, (long)AutotrackFigures.EndHoldLasts.TotalSeconds);
            }

            if (runner.Range.PanWraps && _panWraps.TryAdd(cameraId, true))
            {
                ControlLog.AutotrackPanWraps(_logger, cameraId);
            }
        }

        return null;
    }

    /// <summary>
    /// A command the camera did not take, by <paramref name="answered"/>: counted, and <see cref="CommandFailuresToEnd"/> in a row end the follow as the camera
    /// gone. The next decision waits for a box from about the failure (a camera that did not answer may still take it late, 2026-11-22, Dune).
    /// </summary>
    private static Input.End? Failed(Runner runner, DateTimeOffset answered)
    {
        // It never reached the camera: the controller forgets it, its own motion with it.
        runner.Follow.Controller.Revert();
        runner.Follow.Controller.AnsweredLate(answered);
        runner.CommandFailures++;
        return runner.CommandFailures >= CommandFailuresToEnd ? new Input.End(FollowEnd.CameraGone, null, null) : null;
    }

    /// <summary>
    /// Tells the AI host the image motion of a command, waiting no longer than <see cref="AiCallLimit"/>; its segments are checked first, since a refusal comes
    /// back as the AI host unavailable. False when the AI host did not answer; one motion lost only leaves its tracker unshifted for a moment.
    /// </summary>
    private async Task<bool> SendMotionAsync(PtzMotion motion, CancellationToken cancellationToken)
    {
        if (motion.Segments.Any(segment => segment.ToUnixMs < segment.FromUnixMs || !float.IsFinite(segment.DxPerS) || !float.IsFinite(segment.DyPerS) || !float.IsFinite(segment.ScalePerS)))
        {
            ControlLog.AutotrackMotionNotSent(_logger, motion.CameraId, "bad segment");
            return true;
        }

        return await AiCallAsync(motion.CameraId, AiCallLimit, token => _ai.SetPtzMotionAsync(motion, token), cancellationToken).ConfigureAwait(false) == AiOutcome.Answered;
    }

    /// <summary>What a call to the AI host came to.</summary>
    private enum AiOutcome
    {
        Answered,

        /// <summary>It ran out of its time without an answer.</summary>
        TimedOut,

        /// <summary>The AI host could not be reached, or refused the call.</summary>
        Unreachable,
    }

    /// <summary>A call to the AI host of at most <paramref name="limit"/>. A cancellation by <paramref name="cancellationToken"/> goes through.</summary>
    private async Task<AiOutcome> AiCallAsync(string cameraId, TimeSpan limit, Func<CancellationToken, Task> call, CancellationToken cancellationToken)
    {
        using var timer = new CancellationTokenSource(limit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);
        try
        {
            Task answer = call(linked.Token);

            // An answer not in yet holds the follow's loop until the limit, on the box's clock: a test's SettledAsync must not wait for it.
            using (answer.IsCompleted || !_runners.TryGetValue(cameraId, out Runner? runner) ? null : runner.WaitOnAi())
            {
                // Waited for no longer than the limit, even by a link that does not heed its cancellation.
                await answer.WaitAsync(linked.Token).ConfigureAwait(false);
            }

            return AiOutcome.Answered;
        }
        catch (Exception error) when (error is AiHostUnavailableException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            string why = (error.InnerException ?? error).GetType().Name;
            ControlLog.AutotrackMotionNotSent(_logger, cameraId, why);
            return error is AiHostUnavailableException ? AiOutcome.Unreachable : AiOutcome.TimedOut;
        }
    }

    /// <summary>
    /// Counts the AI host not answering a call of this follow: <see cref="AiGoneAfter"/> in a row is the AI host gone (the client reconnects its watch by itself,
    /// so a link that dropped shows here first). An answer, or a box, starts the count again.
    /// </summary>
    private static Input.End? Reached(Runner runner, bool reached)
    {
        runner.Unreached = reached ? 0 : runner.Unreached + 1;
        return runner.Unreached >= AiGoneAfter ? new Input.End(FollowEnd.AiGone, null, null) : null;
    }

    /// <summary>
    /// A new pick where the lost target's path leads: a track the session takes there becomes the target. A pick of another track that the session does not
    /// take would leave the AI host following it, so the AI host is sent back to where the target was last seen. The end it comes to, or null.
    /// </summary>
    private async Task<Input.End?> RetakeAsync(Runner runner, DateTimeOffset now)
    {
        AutotrackFollow follow = runner.Follow;
        (double x, double y) = follow.RetakePoint(now);
        (FollowReply? reply, AiOutcome outcome) = await PickAsync(runner, x, y, now).ConfigureAwait(false);
        if (reply is null)
        {
            // Tried again at the next retake, a second later. Not reached twice in a row, the AI host is gone; a pick that only ran out of time says nothing.
            return outcome == AiOutcome.Unreachable ? Reached(runner, reached: false) : null;
        }

        string before = follow.TrackId;
        if (follow.Offer(reply, _time.GetUtcNow()))
        {
            if (!string.Equals(before, follow.TrackId, StringComparison.Ordinal))
            {
                ControlLog.AutotrackRetook(_logger, follow.CameraId, before, follow.TrackId);
            }
        }
        else if (reply.Refused.Length == 0 && reply.TrackId.Length > 0)
        {
            (double seenX, double seenY) = follow.SeenPoint(now);
            (reply, outcome) = await PickAsync(runner, seenX, seenY, now).ConfigureAwait(false);
            if (outcome != AiOutcome.Answered)
            {
                return outcome == AiOutcome.Unreachable ? Reached(runner, reached: false) : null;
            }
        }

        return Reached(runner, reached: true);
    }

    /// <summary>A pick of the target's label at a point, of at most <see cref="PickLimit"/>: the reply (null without one) and what the call came to.</summary>
    private async Task<(FollowReply? Reply, AiOutcome Outcome)> PickAsync(Runner runner, double x, double y, DateTimeOffset now)
    {
        AutotrackFollow follow = runner.Follow;
        FollowReply? reply = null;
        AiOutcome outcome = await AiCallAsync(
            follow.CameraId,
            PickLimit,
            async token => reply = await _ai.FollowAsync(
                new FollowRequest { CameraId = follow.CameraId, X = (float)x, Y = (float)y, AtUnixMs = now.ToUnixTimeMilliseconds(), Labels = { follow.Label } }, token).ConfigureAwait(false),
            runner.Cancel.Token).ConfigureAwait(false);
        return (outcome == AiOutcome.Answered ? reply : null, outcome);
    }

    /// <summary>
    /// The end of a follow, once: the camera dealt with first as the reason says (a new start cancels a return), then the lease let go, then the AI host told
    /// briefly (not when it is gone, nor when a new pick replaced this follow there), then the end heard, logged and audited. Never throws.
    /// </summary>
    private async Task FinishAsync(Runner runner, Input.End end)
    {
        if (!runner.BeginFinish())
        {
            return;
        }

        AutotrackFollow follow = runner.Follow;
        string cameraId = follow.CameraId;
        FollowEnd reason = end.Reason;
        DateTimeOffset now = _time.GetUtcNow();
        follow.Session.Stop(reason, now);
        if (!runner.Replaced)
        {
            // No filter starts the next follow until the camera is back at its return point and the cooldown has passed.
            CooldownOf(cameraId, state => state.Ended(now));
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30), _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, _stopping.Token, runner.ReturnToken);
        CancellationToken token = linked.Token;
        try
        {
            if (!runner.Replaced)
            {
                switch (reason)
                {
                    case FollowEnd.TakenOver:
                    case FollowEnd.CameraGone:
                    case FollowEnd.CannotTurn:
                        // The camera is the person's or the rule's, or is gone, or does not turn: nothing is sent.
                        break;
                    case FollowEnd.Stopped:
                        await Quietly(cameraId, () => _ptz.StopAsync(cameraId, runner.Holder, false, PtzLeases.AutotrackPriority, token)).ConfigureAwait(false);

                        // Automatic autotrack went off under an automatic follow: back to the return point, through the same return (and, on a camera
                        // that can't say where it points, the undo of the box's moves). A camera whose position is unknown is sent nothing: the
                        // undo can't run, and a preset would move it where nothing counts it home. It stays "position unknown" until a person says.
                        if (end.Return && !_ptz.PositionUnknown(cameraId) && await ReturnAsync(runner, token).ConfigureAwait(false))
                        {
                            CooldownOf(cameraId, state => state.Back(_time.GetUtcNow()));
                        }

                        break;
                    default:
                        if (reason == FollowEnd.AiGone)
                        {
                            // Nothing steers the camera any more: it stops at once, then goes back.
                            ControlLog.AutotrackStopping(_logger, cameraId, "ai_gone");
                            await Quietly(cameraId, () => _ptz.StopAsync(cameraId, runner.Holder, false, PtzLeases.AutotrackPriority, token)).ConfigureAwait(false);
                        }

                        if (await ReturnAsync(runner, token).ConfigureAwait(false))
                        {
                            CooldownOf(cameraId, state => state.Back(_time.GetUtcNow()));
                        }

                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // A new start cancelled the return, the box is stopping, or the return ran past its limit.
        }

        // From here the end is this follow's own, or a new start has taken its place: one or the other, never both (a start that comes later picks again).
        bool own = runner.Commit();
        await runner.StopRenewingAsync().ConfigureAwait(false);
        if (own && reason != FollowEnd.TakenOver)
        {
            _leases.Release(cameraId, runner.Holder);
        }

        if (own && reason != FollowEnd.AiGone && !_stopping.IsCancellationRequested)
        {
            // The AI host stops shifting boxes and following the track, after the camera, and briefly. Whatever it does, the end is still announced.
            try
            {
                await SendMotionAsync(AutotrackFollow.Cut(cameraId, now), CancellationToken.None).ConfigureAwait(false);
                await AiCallAsync(cameraId, AiCallLimit, call => _ai.FollowAsync(new FollowRequest { CameraId = cameraId, Stop = true }, call), CancellationToken.None).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // The AI host's word is never the end's to stop.
            catch (Exception error)
#pragma warning restore CA1031
            {
                string why = error.GetType().Name;
                ControlLog.AutotrackMotionNotSent(_logger, cameraId, why);
            }
        }

        string wire = Reason(reason);
        ControlLog.AutotrackEnded(_logger, cameraId, follow.TrackId, wire, follow.Session.Retakes, (long)(now - follow.Session.StartedAt).TotalSeconds);
        if (end.Stopper is { ByPerson: true } stopper)
        {
            Audit(cameraId, stopper, $"{stopper.UserName} stopped the follow on {CameraName(cameraId)}.");
        }

        if (own)
        {
            Stream(cameraId, new AutotrackEndMessage("end", wire));
        }

        Publish(new AutotrackChangeModel(cameraId, "ended", follow.TrackId, follow.SubLabel ?? follow.Label, StartedBy(follow.Starter), wire, end.By, now, follow.Starter.FilterId, follow.Starter.FilterName));
    }

    /// <summary>
    /// Brings the camera back to <c>autotrack.return_preset</c> at autotrack's priority, or home when it is unset or no longer a preset of the camera. The
    /// follow's timer renews the lease meanwhile; a person who takes the camera stops the return.
    /// </summary>
    /// <returns>True when the camera took the move to its return point.</returns>
    private async Task<bool> ReturnAsync(Runner runner, CancellationToken cancellationToken)
    {
        string cameraId = runner.Follow.CameraId;
        string? preset = _settings.Resolve(cameraId).Settings.AutotrackReturnPreset;
        bool there = false;
        if (preset is not null && _store.Find(cameraId, preset) is { Missing: false })
        {
            there = await Quietly(cameraId, async () => (await _ptz.GoToPresetAsync(cameraId, runner.Holder, preset, cancellationToken).ConfigureAwait(false)).Ok).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!there)
        {
            // Unset, or the preset is gone: home.
            there = await Quietly(cameraId, () => _ptz.GoHomeAsync(cameraId, runner.Holder, PtzLeases.AutotrackPriority, cancellationToken)).ConfigureAwait(false);
        }

        return there;
    }

    /// <summary>Runs a PTZ call whose failure changes nothing for the end: logged, not thrown. A cancellation of the end itself goes through.</summary>
    private async Task<bool> Quietly(string cameraId, Func<Task<bool>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception error) when (error is PtzProblemException or PtzActorDeadException)
        {
            string title = error is PtzProblemException problem ? problem.Title : error.Message;
            ControlLog.AutotrackCommandFailed(_logger, cameraId, error.GetType().Name, title);
            return false;
        }
    }

    private Task<bool> Quietly(string cameraId, Func<Task<PtzActionResult>> call) => Quietly(cameraId, async () => (await call().ConfigureAwait(false)).Ok);

    /// <summary>Who holds the camera now, in words for an end: the person's name, or "a rule".</summary>
    private string? HolderName(string cameraId) => _leases.Current(cameraId)?.Holder switch
    {
        { Kind: PtzHolderKind.Session } session => _accounts?.FindUser(session.Id)?.Name,
        { Kind: PtzHolderKind.Rule } => "a rule",
        _ => null,
    };

    private string CameraName(string cameraId) => _cameras.Find(cameraId)?.Name ?? cameraId;

    private void Audit(string cameraId, AutotrackStarter person, string description)
    {
        _audit?.Write(new AuditEntry(AuditActions.PtzFollow, "done", "user", person.UserId, person.UserName, cameraId, null, description, null));
    }

    private void Publish(AutotrackChangeModel change)
    {
        Action<AutotrackChangeModel>[] listeners;
        lock (_listenersGate)
        {
            listeners = [.. _changes];
        }

        foreach (Action<AutotrackChangeModel> listener in listeners)
        {
            Safely(change.CameraId, () => listener(change));
        }
    }

    private void Stream(string cameraId, object message)
    {
        Action<object>[] listeners;
        lock (_listenersGate)
        {
            listeners = _streams.TryGetValue(cameraId, out List<Action<object>>? found) ? [.. found] : [];
        }

        foreach (Action<object> listener in listeners)
        {
            Safely(cameraId, () => listener(message));
        }
    }

    /// <summary>A listener (a socket going away meanwhile) never breaks a follow: what it throws is logged.</summary>
    private void Safely(string cameraId, Action call)
    {
        try
        {
            call();
        }
#pragma warning disable CA1031 // A socket's listener is never the follow's to stop.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.AutotrackListenerFailed(_logger, cameraId, error.GetType().Name);
        }
    }

    private static string StartedBy(AutotrackStarter starter) => starter.ByPerson ? "person" : starter.IsEverything ? "everything" : "filter";

    /// <summary>The wire's reason of an end (the follow socket's and the events socket's <c>reason</c>).</summary>
    public static string Reason(FollowEnd end) => end switch
    {
        FollowEnd.Lost => "lost",
        FollowEnd.Timeout => "timeout",
        FollowEnd.Stopped => "stopped",
        FollowEnd.TakenOver => "taken_over",
        FollowEnd.DetectionOff => "detection_off",
        FollowEnd.AiGone => "ai_gone",
        FollowEnd.CannotTurn => "cannot_turn",
        _ => "camera_gone",
    };

    private static PtzProblemException Unavailable() => new(
        StatusCodes.Status503ServiceUnavailable,
        Problems.AutotrackUnavailable,
        "Autotrack can't run now",
        "The camera's analysis is not running, so there is nothing to follow. Try again once detection runs on it.");

    /// <summary>409 <c>autotrack-off</c>: nothing turns the camera (it lists no pan or tilt move, its test found it does not move, or nothing was seen to turn it).</summary>
    internal static PtzProblemException CannotTurn() => new(
        StatusCodes.Status409Conflict,
        Problems.AutotrackOff,
        "This camera can't turn, so it can't follow",
        "It has no pan or tilt move that turns it.",
        new Dictionary<string, object?> { ["reason"] = AutotrackApi.OffReasons.CannotTurn });

    private static PtzProblemException NothingThere() => new(
        StatusCodes.Status422UnprocessableEntity,
        Problems.AutotrackNothingThere,
        "Nothing to follow there",
        "No person or vehicle is at that point of the picture. Click on one.");

    /// <summary>One follow's loop and what it keeps between inputs.</summary>
    private sealed class Runner : IDisposable
    {
        private readonly Lock _aiGate = new();
        private readonly CancellationTokenSource _return = new();
        private int _aiWaits;
        private TaskCompletionSource _waitingOnAi = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenSource _renewal;
        private Input.End? _pendingEnd;
        private int _check;
        private int _finishing;

        /// <summary>0 while open, <see cref="ReplacedState"/> once a new start took its place, <see cref="CommittedState"/> once its end is its own.</summary>
        private int _state;

        private const int ReplacedState = 1;
        private const int CommittedState = 2;
        private int _disposed;

        public Runner(AutotrackFollow follow, PtzHolder holder, CancellationTokenSource cancel)
        {
            Follow = follow;
            Holder = holder;
            Cancel = cancel;
            _renewal = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        }

        public AutotrackFollow Follow { get; }

        public PtzHolder Holder { get; }

        /// <summary>The loop's own: cancelled when the box stops.</summary>
        public CancellationTokenSource Cancel { get; }

        public Channel<Input> Inbox { get; } = Channel.CreateBounded<Input>(new BoundedChannelOptions(InboxLength) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

        public Task? Loop { get; set; }

        public Task? Renewing { get; set; }

        /// <summary>Done once the follow's end is wholly done and it no longer holds the camera's place.</summary>
        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What the camera's reported positions say of the ends of its range.</summary>
        public PtzRangeWatch Range { get; } = new();

        /// <summary>The ends already logged in this follow (the camera's axis and end), so each is logged once.</summary>
        public HashSet<(string Axis, int End)> EndsLogged { get; } = [];

        /// <summary>The zoom was read once at the start of a follow that zooms: a target small in the middle asks for no move to read it after.</summary>
        public bool ZoomRead { get; set; }

        /// <summary>The last command the follow sent, for the log: the same command sent again (a continuous move renewed) is logged at Debug.</summary>
        public AutotrackCommand? LastCommand { get; set; }

        /// <summary>How many of the follow's calls in a row the AI host left unanswered.</summary>
        public int Unreached { get; set; }

        /// <summary>How many commands in a row the camera did not take.</summary>
        public int CommandFailures { get; set; }

        /// <summary>The end has begun.</summary>
        public bool Finishing => Volatile.Read(ref _finishing) != 0;

        /// <summary>A new start took this follow's place: its end leaves the camera, the lease and the AI host's follow to the new one.</summary>
        public bool Replaced => Volatile.Read(ref _state) == ReplacedState;

        /// <summary>Cancelled when a new start replaces the follow during its return.</summary>
        public CancellationToken ReturnToken => _return.Token;

        /// <summary>The renewal's: cancelled when the follow lets the camera go, or the box stops.</summary>
        public CancellationToken Renewal => _renewal.Token;

        /// <summary>An end asked for from outside, taken before the next input; the first one asked wins.</summary>
        public Input.End? PendingEnd => Volatile.Read(ref _pendingEnd);

        /// <summary>True for the one caller that may run the end.</summary>
        public bool BeginFinish() => Interlocked.Exchange(ref _finishing, 1) == 0;

        public void RequestEnd(Input.End end)
        {
            Interlocked.CompareExchange(ref _pendingEnd, end, null);

            // Wakes the loop; with a full inbox the oldest input goes, never the end, which is kept here.
            Inbox.Writer.TryWrite(Input.Tick.Instance);
        }

        /// <summary>The settings or the cameras changed: checked before the next input, kept here so a full inbox cannot drop it.</summary>
        public void RequestCheck()
        {
            Volatile.Write(ref _check, 1);
            Inbox.Writer.TryWrite(Input.Tick.Instance);
        }

        public bool TakeCheck() => Interlocked.Exchange(ref _check, 0) != 0;

        /// <summary>A call to the AI host of this camera waits for its answer until the result is disposed (<see cref="WhenWaitingOnAi"/>).</summary>
        public Unsubscriber WaitOnAi()
        {
            lock (_aiGate)
            {
                if (++_aiWaits == 1)
                {
                    _waitingOnAi.TrySetResult();
                }
            }

            return new Unsubscriber(() =>
            {
                lock (_aiGate)
                {
                    if (--_aiWaits == 0)
                    {
                        _waitingOnAi = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                }
            });
        }

        /// <summary>Done while a call to the AI host of this camera waits for its answer, and as soon as one does: for a test's SettledAsync.</summary>
        public Task WhenWaitingOnAi()
        {
            lock (_aiGate)
            {
                return _waitingOnAi.Task;
            }
        }

        /// <summary>
        /// A new start takes this follow's place: a return under way is cancelled (a person's click wins). False when the end has already let the camera go and
        /// told the AI host (<see cref="Commit"/>): too late to take its place.
        /// </summary>
        public bool TryReplace()
        {
            int was = Interlocked.CompareExchange(ref _state, ReplacedState, 0);
            if (was == CommittedState)
            {
                return false;
            }

            try
            {
                _return.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ended already.
            }

            return true;
        }

        /// <summary>The end makes itself this follow's own, unless a new start took its place first: true when it is its own.</summary>
        public bool Commit() => Interlocked.CompareExchange(ref _state, CommittedState, 0) != ReplacedState;

        public async Task StopRenewingAsync()
        {
            try
            {
                await _renewal.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (Renewing is { } renewing)
            {
                await renewing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _renewal.Dispose();
            _return.Dispose();
            Cancel.Dispose();
        }
    }

    /// <summary>What a follow's loop is given.</summary>
    private abstract record Input
    {
        public sealed record Box(TargetBox Target) : Input;

        public sealed record Tick : Input
        {
            public static Tick Instance { get; } = new();
        }

        /// <summary>An end: from outside the loop (Stop, a new start, the AI host gone; kept on the runner, never in the inbox), or the loop's own.</summary>
        /// <param name="Return">A <see cref="FollowEnd.Stopped"/> no one asked for: automatic autotrack went off under an automatic follow (a mode switch, its
        /// value saved), so after the Stop the camera goes back to its return point as after a follow that ended by itself, unless its position is unknown.</param>
        public sealed record End(FollowEnd Reason, string? By, AutotrackStarter? Stopper, bool Return = false) : Input;

        /// <summary>A test's mark: done once everything before it was taken.</summary>
        public sealed record Mark(TaskCompletionSource Done) : Input;
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                dispose();
            }
        }
    }
}
