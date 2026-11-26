using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Autotrack;

/// <summary>One firing of a filter's follow rule (1k D13), or of the camera's Everything (no filter, a null <c>FilterId</c>): the track matched, and what the start came to.</summary>
public sealed record AutotrackRuleFiring(string CameraId, string? FilterId, string TrackId, AutotrackRuleOutcome Outcome, string? FollowedTrackId, DateTimeOffset At);

/// <summary>
/// The automatic start from a filter (1k D13, Task 11). A <c>ptz_autotrack</c> rule on a filter names a PTZ camera; a confirmed track of that same camera that
/// the filter matches, as its event starts or is updated (a person usually walks into the zone after the track is confirmed, so the zone comes on an update),
/// asks <see cref="AutotrackService"/> to follow that track by its id. The service keeps a running target, holds the start after a follow until the camera is
/// back and the cooldown passed, and skips it while a person or a rule holds the camera; nothing is queued. Each firing is logged once per track and outcome.
/// It listens on the event bus, never inside the ingest: a start may wait seconds on the AI host. Another camera's track never starts a follow (handoff is
/// Phase 3).
/// <para>
/// A person first (<c>autotrack.prefer_people</c>, on unless switched off): the starter keeps each camera's open tracks that its filter
/// matched, so a start takes the best of them by <see cref="AutotrackTargets.Rank"/> (a person before a vehicle) rather than whichever changed last, and a
/// person's change while the camera follows a vehicle asks for the follow to move to them (<see cref="AutotrackTargets.MaySwitch"/>). A follow of a person
/// stays on its person; when it ends, the next follow starts as any other, cooldown and all.
/// </para>
/// <para>
/// Everything (<c>autotrack.follow_everything</c>, per camera): the camera's Follow automatically takes any confirmed object of its own, with
/// no filter and no zone, ranked as above, through the same start (leases, cooldown, return point, one follow per camera, a click never taken over).
/// </para>
/// </summary>
public sealed class AutotrackRuleStarter : IHostedService, IDisposable
{
    /// <summary>How many firings <see cref="Firings"/> keeps, newest last (a test's look; the log has them all).</summary>
    private const int KeptFirings = 100;

    /// <summary>What the log names in a filter's place for a start of the camera's Everything.</summary>
    private const string EverythingWord = "(everything)";

    /// <summary>A filter's Moving condition with no zone: the track was seen moving at all. What Everything asks of an object before it starts a follow.</summary>
    private static readonly MovingCondition SeenMoving = new([]);

    private readonly FilterCache _cache;
    private readonly ObjectStore? _objects;
    private readonly ZoneStore? _zones;
    private readonly CameraStore? _cameras;
    private readonly SettingsStore _settings;
    private readonly AutotrackService _autotrack;
    private readonly IEventBus? _bus;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, AutotrackRuleOutcome> _logged = new(StringComparer.Ordinal);
    private readonly List<AutotrackRuleFiring> _firings = [];
    private readonly HashSet<string> _starting = new(StringComparer.Ordinal);
    private readonly HashSet<string> _nothing = new(StringComparer.Ordinal);

    /// <summary>The tracks Everything has followed, by camera and track: none is started again while it lasts.</summary>
    private readonly HashSet<string> _followedBefore = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Candidate>> _candidates = new(StringComparer.Ordinal);
    private readonly List<Task> _running = [];
    private readonly CancellationTokenSource _stopping = new();
    private int _disposed;
    private IDisposable? _subscription;

    public AutotrackRuleStarter(FilterCache cache, ObjectStore? objects, ZoneStore? zones, SettingsStore settings, AutotrackService autotrack, IEventBus? bus, TimeProvider time, ILoggerFactory loggers, CameraStore? cameras = null)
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
        _cameras = cameras;
        if (_cameras is not null)
        {
            _cameras.Changed += ForgetRemovedCameras;
        }
    }

    /// <summary>What a <c>describes</c> condition reads; null: none passes.</summary>
    public SmartSearch.FilterVectors? Vectors { get; init; }

    /// <summary>Where a Mode condition reads the mode the event started in (<c>events.mode</c>); null: no event has a mode.</summary>
    public EventStore? Events { get; init; }

    /// <summary>The cameras whose tracks the starter keeps anything of (a test's look: what it keeps goes when a track ends or its camera goes).</summary>
    public IReadOnlyCollection<string> Remembering
    {
        get
        {
            lock (_gate)
            {
                return
                [
                    .. _candidates.Keys
                        .Concat(_logged.Keys.Select(CameraOf))
                        .Concat(_nothing.Select(CameraOf))
                        .Concat(_followedBefore.Select(CameraOf))
                        .Distinct(StringComparer.Ordinal),
                ];
            }
        }
    }

    /// <summary>How many matches were dropped because a start was already under way on their camera (a test's look).</summary>
    public int Dropped { get; private set; }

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

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _subscription?.Dispose();
        _subscription = null;
        await _stopping.CancelAsync().ConfigureAwait(false);
        await SettledAsync().WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    public void Dispose()
    {
        // Registered as itself and as a hosted service: disposed twice.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _subscription?.Dispose();
        if (_cameras is not null)
        {
            _cameras.Changed -= ForgetRemovedCameras;
        }

        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <summary>One change of an event: a detection of ours on a camera a follow rule names, checked against that rule's filter.</summary>
    public ValueTask HandleAsync(EventChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        BoxEvent e = change.Event;
        if (change.Quiet || e.Source != AnalysisSources.ServerAnalytics || e.CameraId is not { } cameraId || Domain.Analysis.FoundLater.Of(e.Data)
            || Domain.Analysis.LateKept.Of(e.Data))
        {
            return ValueTask.CompletedTask;
        }

        // A track's event is announced before the ingest writes its object, so whether this change finds the row was a race: one confirmation counted
        // as one sighting or as two (a switch taken at a person's first sight). The update that follows, with the row written, is the sighting.
        if (change.Phase == EventPhase.Started)
        {
            return ValueTask.CompletedTask;
        }

        DateTimeOffset now = _time.GetUtcNow();
        FilterSnapshot snapshot = _cache.Current();

        // Everything: the camera's Follow automatically takes any object of its own, with no filter; it never stands beside a filter's
        // rule (one select), and if one were left over, Everything is what the camera shows, so it is what starts. Per camera only, so its own layer says it,
        // read without resolving every setting for each event of every camera.
        bool everything = _settings.Camera(cameraId).AutotrackFollowEverything == true;
        FilterRule[] rules = everything
            ? []
            :
            [
                .. snapshot.Rules
                    .Where(rule => rule.Acts(now) && rule.Params is PtzAutotrackParams target && string.Equals(target.CameraId, cameraId, StringComparison.Ordinal))
                    .OrderBy(rule => rule.FilterId, StringComparer.Ordinal),
            ];
        if (change.Enrichment)
        {
            // A module's results move no track: they can only start a follow for a rule whose filter was waiting for them.
            rules = everything
                ? []
                : [.. rules.Where(rule => snapshot.Filters.GetValueOrDefault(rule.FilterId)?.Conditions is { ReadsEnrichment: true })];
            if (rules.Length == 0)
            {
                return ValueTask.CompletedTask;
            }
        }

        if (rules.Length == 0 && !everything)
        {
            // The rule is off its schedule or gone: what the starter keeps of an ended track goes all the same (its row read only when something is kept).
            if (change.Phase == EventPhase.Ended && Remembers(cameraId) && _objects?.ByEvent(e.Id) is { TrackId: { } ended })
            {
                Forget(cameraId, ended);
            }

            return ValueTask.CompletedTask;
        }

        if (_objects?.FullByEvent(e.Id) is not { TrackId: { } trackId } row)
        {
            return ValueTask.CompletedTask;
        }

        if (change.Phase == EventPhase.Ended || row.End is not null)
        {
            Forget(cameraId, trackId);
            return ValueTask.CompletedTask;
        }

        lock (_gate)
        {
            // A track the AI host no longer has stays gone: it is not asked for again at each update of its event.
            if (_nothing.Contains(Key(cameraId, trackId)))
            {
                return ValueTask.CompletedTask;
            }
        }

        // Everything matches any object of the camera that was seen moving, wherever it is: no zone, and the moving test is a filter's own Moving condition
        // with no zone (the track's ground point travelled, as a project decision reads it), so a parked car or a person standing still never starts one. A track
        // followed once is not started again (PR 333 review: no parked car followed over and over). A weak detection
        // (detection.keep_weak) is none, as a filter finds none unless it asks for one.
        // A filter's zone standing for the whole picture while the camera turned never starts a follow (PR 396 review): a follow turns the camera, and
        // what it saw then would start the next one. Only a real zone entry at home does.
        (FilterEvent read, FilterContext readContext) = FilterEvents.Read(e, _objects, _zones, _settings, Vectors, alerting: true, events: Events);
        FilterContext context = readContext with { WholePictureWhenTurned = false };
        Filter[] matched;
        bool any;
        bool followedBefore;
        lock (_gate)
        {
            followedBefore = _followedBefore.Contains(Key(cameraId, trackId));
        }

        if (everything)
        {
            matched = [];
            any = !row.Weak && !followedBefore && SeenMoving.Passes(read, context);
        }
        else
        {
            // A track followed once is not started again while it lasts, by a filter's rule as by Everything.
            matched = followedBefore
                ? []
                :
                [
                    .. rules
                        .Select(rule => snapshot.Filters.GetValueOrDefault(rule.FilterId))
                        .OfType<Filter>()
                        .Where(filter => filter.Passes(read, FilterReader.Admin, context)),
                ];
            any = matched.Length > 0;
        }

        bool preferPeople = _settings.Resolve(cameraId).Settings.AutotrackPreferPeople;
        string? ruleFollow = !any && preferPeople ? _autotrack.RuleFollowLabel(cameraId) : null;
        (double x, double y) = LastCentre(row.BoxPath);
        Candidate? chosen = null;
        lock (_gate)
        {
            Dictionary<string, Candidate> open = Open(cameraId);
            if (any)
            {
                int sightings = open.TryGetValue(trackId, out Candidate? before) ? before.Sightings + 1 : 1;
                chosen = new Candidate(trackId, row.Label, row.SubLabel ?? row.Label, x, y, sightings, before?.First ?? now, matched, everything)
                {
                    Start = row.Start,
                };
                open[trackId] = chosen;
            }
            else
            {
                open.Remove(trackId);
            }

            // A person first: the best open match of the camera (the earliest of a rank) where it outranks this change's own; a change that matched nothing
            // still lets a person seen before ask to take a filter's follow of a vehicle (any change of the camera checks it again).
            if (preferPeople && Best(open, everything) is { } best
                && (chosen is null
                    ? ruleFollow is not null && string.Equals(best.Label, DetectorLabels.Person, StringComparison.Ordinal) && AutotrackTargets.Outranks(best.Label, ruleFollow)
                    : AutotrackTargets.Outranks(best.Label, chosen.Label)))
            {
                chosen = best;
            }
        }

        if (chosen is null)
        {
            return ValueTask.CompletedTask;
        }

        // The start runs off the bus's one pump, so a slow pick on one camera holds back no other camera's events. One start per camera at a time: a match
        // while one is under way is dropped, never queued (the next update of the track comes again).
        lock (_gate)
        {
            if (!_starting.Add(cameraId))
            {
                Dropped++;
                return ValueTask.CompletedTask;
            }
        }

        Candidate target = chosen;
        int switchSightings = preferPeople ? target.Sightings : 0;
        Task run = Task.Run(() => StartAsync(cameraId, target, switchSightings, _stopping.Token), CancellationToken.None);
        lock (_gate)
        {
            _running.Add(run);
            _running.RemoveAll(task => task.IsCompleted);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Asks for the follow through each matching filter in turn, until one starts it or finds the camera following already; with Everything, once, by no
    /// filter.
    /// </summary>
    private async Task StartAsync(string cameraId, Candidate target, int sightings, CancellationToken cancellationToken)
    {
        string trackId = target.TrackId;
        try
        {
            IEnumerable<(string? FilterId, AutotrackStarter Starter)> starters = target.Everything
                ? [(null, AutotrackStarter.Everything())]
                : target.Matched.Select(filter => ((string?)filter.Id, AutotrackStarter.Filter(filter.Id, filter.Name)));
            foreach ((string? filterId, AutotrackStarter starter) in starters)
            {
                AutotrackRuleStart start = await _autotrack.StartRuleAsync(cameraId, trackId, target.X, target.Y, starter, cancellationToken, target.Label, sightings, target.Start, target.Sightings).ConfigureAwait(false);
                Note(new AutotrackRuleFiring(cameraId, filterId, trackId, start.Outcome, start.FollowedTrackId, _time.GetUtcNow()), target.Words);
                if (start.Outcome == AutotrackRuleOutcome.NothingThere)
                {
                    lock (_gate)
                    {
                        _nothing.Add(Key(cameraId, trackId));
                        if (_candidates.TryGetValue(cameraId, out Dictionary<string, Candidate>? open))
                        {
                            open.Remove(trackId);
                        }
                    }

                    break;
                }

                if (start.Outcome == AutotrackRuleOutcome.Started)
                {
                    // Followed once: never started again while the track lasts (a car that parks stays parked; a person followed and lost is not
                    // taken up again by a filter's rule once the camera is home, PR 396 review).
                    lock (_gate)
                    {
                        _followedBefore.Add(Key(cameraId, trackId));
                        if (target.Everything && _candidates.TryGetValue(cameraId, out Dictionary<string, Candidate>? open))
                        {
                            open.Remove(trackId);
                        }
                    }
                }

                if (start.Outcome is AutotrackRuleOutcome.Started or AutotrackRuleOutcome.Running)
                {
                    // One follow per camera: a second filter's rule has nothing more to start.
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The box is stopping.
        }
#pragma warning disable CA1031 // A start that failed is the next match's to try; it never stops the starter.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.AutotrackFailed(_logger, cameraId, error.GetType().Name);
        }
        finally
        {
            lock (_gate)
            {
                _starting.Remove(cameraId);
            }
        }
    }

    /// <summary>
    /// The centre of the last box of a D8 box path (a version byte, then records of int32 ms and four uint16 fractions × 65535), the middle of the picture
    /// when there is none: sent with the track's id for an AI host that picks by the point alone.
    /// </summary>
    internal static (double X, double Y) LastCentre(byte[]? path)
    {
        const int Record = 12;
        if (path is not { Length: >= 1 + Record } || path[0] != 1)
        {
            return (0.5, 0.5);
        }

        int last = 1 + ((((path.Length - 1) / Record) - 1) * Record);
        ReadOnlySpan<byte> span = path.AsSpan(last);
        double x1 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[4..]) / 65535.0;
        double y1 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[6..]) / 65535.0;
        double x2 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[8..]) / 65535.0;
        double y2 = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(span[10..]) / 65535.0;
        return ((x1 + x2) / 2, (y1 + y2) / 2);
    }

    /// <summary>Waits for the starts under way (a test's way to know a match has come to its outcome).</summary>
    internal async Task SettledAsync()
    {
        Task[] running;
        lock (_gate)
        {
            running = [.. _running];
        }

        await Task.WhenAll(running).ConfigureAwait(false);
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
            ControlLog.AutotrackRuleKept(_logger, firing.CameraId, firing.FilterId ?? EverythingWord, firing.TrackId, label, firing.FollowedTrackId ?? string.Empty);
        }
        else
        {
            string words = Words(firing.Outcome);
            ControlLog.AutotrackRuleFired(_logger, firing.CameraId, firing.FilterId ?? EverythingWord, firing.TrackId, label, words);
        }
    }

    private void Forget(string cameraId, string trackId)
    {
        lock (_gate)
        {
            _logged.Remove(Key(cameraId, trackId));
            _nothing.Remove(Key(cameraId, trackId));
            _followedBefore.Remove(Key(cameraId, trackId));
            if (_candidates.TryGetValue(cameraId, out Dictionary<string, Candidate>? open))
            {
                open.Remove(trackId);
                if (open.Count == 0)
                {
                    _candidates.Remove(cameraId);
                }
            }
        }
    }

    private static string Key(string cameraId, string trackId) => cameraId + "\n" + trackId;

    private static string CameraOf(string key) => key[..key.IndexOf('\n', StringComparison.Ordinal)];

    /// <summary>Whether the starter keeps anything of the camera's tracks.</summary>
    private bool Remembers(string cameraId)
    {
        string prefix = cameraId + "\n";
        lock (_gate)
        {
            return _candidates.ContainsKey(cameraId)
                || _logged.Keys.Any(key => key.StartsWith(prefix, StringComparison.Ordinal))
                || _nothing.Any(key => key.StartsWith(prefix, StringComparison.Ordinal))
                || _followedBefore.Any(key => key.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    /// <summary>A camera added or deleted: everything kept of a camera that is gone goes with it.</summary>
    private void ForgetRemovedCameras()
    {
        CameraStore? cameras = _cameras;
        if (cameras is null)
        {
            return;
        }

        lock (_gate)
        {
            foreach (string cameraId in _candidates.Keys.Where(id => cameras.Find(id) is null).ToList())
            {
                _candidates.Remove(cameraId);
            }

            foreach (string key in _logged.Keys.Where(key => cameras.Find(CameraOf(key)) is null).ToList())
            {
                _logged.Remove(key);
            }

            _nothing.RemoveWhere(key => cameras.Find(CameraOf(key)) is null);
            _followedBefore.RemoveWhere(key => cameras.Find(CameraOf(key)) is null);
        }
    }

    /// <summary>The camera's open tracks its filter matched; the caller holds the gate.</summary>
    private Dictionary<string, Candidate> Open(string cameraId)
    {
        if (!_candidates.TryGetValue(cameraId, out Dictionary<string, Candidate>? open))
        {
            open = new Dictionary<string, Candidate>(StringComparer.Ordinal);
            _candidates[cameraId] = open;
        }

        return open;
    }

    /// <summary>The best of a camera's open matches: the first rank (a person first), and of a rank the one matched first.</summary>
    private static Candidate? Best(Dictionary<string, Candidate> open, bool everything)
    {
        Candidate? best = null;
        foreach (Candidate candidate in open.Values.Where(one => one.Everything == everything))
        {
            if (best is null || AutotrackTargets.Outranks(candidate.Label, best.Label)
                || (AutotrackTargets.Rank(candidate.Label) == AutotrackTargets.Rank(best.Label) && candidate.First < best.First))
            {
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>
    /// An open track of a camera that its filter matched: its detector label (for the rank), its words for the log, its last box centre, how many of its changes
    /// passed the filter, when it first did, and the filters it passed last.
    /// </summary>
    private sealed record Candidate(string TrackId, string Label, string Words, double X, double Y, int Sightings, DateTimeOffset First, Filter[] Matched, bool Everything = false)
    {
        /// <summary>When the track began: a lost target's follow is taken only by a track new since it was last seen.</summary>
        public DateTimeOffset? Start { get; init; }
    }
}
