using System.Collections.Frozen;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>What became of the last configuration the link pushed.</summary>
public enum PushOutcome
{
    /// <summary>Applied; the cameras the media core refused are in <see cref="PushResult.Refused"/>.</summary>
    Applied,

    /// <summary>A newer configuration that was on its way was applied instead.</summary>
    Superseded,

    /// <summary>Not applied: the media core runs a newer version (after the one retry with a version past it).</summary>
    OlderVersion,

    /// <summary>Refused whole by the media core, which goes on with what it runs; <see cref="PushResult.Reason"/> says why.</summary>
    Refused,

}

/// <summary>One camera of a configuration the media core would not run as asked, with its reason in words for a person.</summary>
public sealed record CameraRefusal(string CameraId, string Reason);

/// <summary>The last push.</summary>
/// <param name="Version">The version it was pushed as.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="Refused">The cameras the media core refused; empty unless <see cref="PushOutcome.Applied"/> or <see cref="PushOutcome.Superseded"/>.</param>
/// <param name="Kept">The cameras the push asked the media core to keep as they run, because their login cannot be opened.</param>
/// <param name="Reason">Why it was refused whole; null unless <see cref="PushOutcome.Refused"/>.</param>
/// <param name="At">When.</param>
public sealed record PushResult(long Version, PushOutcome Outcome, IReadOnlyList<CameraRefusal> Refused, IReadOnlyList<string> Kept, string? Reason, DateTimeOffset At);

/// <summary>Everything the link knows, taken at one moment: what the API's devices and health read.</summary>
/// <param name="Reachable">The media core answered the last pass.</param>
/// <param name="Status">What the media core last said; null until it answered once. Kept while it is unreachable.</param>
/// <param name="UnreachableSince">When it stopped answering; null while it answers.</param>
/// <param name="LastPush">The last push; null before the first.</param>
/// <param name="NeedsLogin">The cameras whose login did not open when the link last read them.</param>
/// <param name="DatabaseBehindAt">When the database was found behind the media core and its configuration replaced the media core's; null when it never was in this process's life.</param>
/// <param name="ReplacementHeld">The database is behind the media core and its configuration would stop cameras (or another control plane pushes): nothing is pushed until an admin confirms. Null otherwise.</param>
public sealed record MediaLinkSnapshot(
    bool Reachable,
    Wire.StatusReply? Status,
    DateTimeOffset? UnreachableSince,
    PushResult? LastPush,
    IReadOnlySet<string> NeedsLogin,
    DateTimeOffset? DatabaseBehindAt,
    ReplacementHold? ReplacementHeld = null)
{
    public static MediaLinkSnapshot Initial { get; } = new(false, null, null, null, FrozenSet<string>.Empty, null);

    /// <summary>
    /// True when the media core answered and its contract revision keeps locked footage. A clip in a case is locked
    /// only while this is true: an older media core would ignore the lock and let retention delete the footage.
    /// </summary>
    public bool CoreKeepsLockedFootage => Reachable && Wire.ContractRevision.KeepsLockedFootage(Status);
}

/// <summary>A replacement of what the media core runs, held until an admin confirms it.</summary>
/// <param name="Runs">The version the media core runs.</param>
/// <param name="Database">The database's version, lower.</param>
/// <param name="WouldStop">The cameras the media core runs that the database does not list: they would stop recording.</param>
/// <param name="AnotherControlPlane">The database was found behind once already in this process's life: another control plane pushes to this media core.</param>
/// <param name="Since">When it was first held.</param>
public sealed record ReplacementHold(long Runs, long Database, IReadOnlyList<string> WouldStop, bool AnotherControlPlane, DateTimeOffset Since);

/// <summary>
/// Keeps the media core at the control plane's configuration (decision D3). One pass asks for the
/// media core's status and pushes the whole desired configuration, built from one snapshot of the
/// cameras and one of the settings, when it is due: at every connect (start and reconnect, whatever
/// the versions say), on <see cref="Changed"/>, and whenever the media core runs another version
/// than the database's.
/// <para>
/// Passes run one at a time on the link's own task: every <see cref="Interval"/> while the media core
/// answers, after a wait that doubles from one second up to <see cref="LongestBackoff"/> while it
/// does not, and at once after <see cref="Changed"/>. Changes that come while a pass runs are
/// coalesced into one more pass, which reads the newest configuration: never two pushes in flight,
/// and the newest wins. The API never waits for a pass: it reads <see cref="Snapshot"/>.
/// </para>
/// <para>
/// Versions. The configuration version is read before the snapshot of the stores, so a change that
/// lands in between is pushed again under its own number by the next pass. Version 0 means nothing
/// was ever configured and is not pushed. A media core that runs a version higher than the
/// database's means the database was restored from a backup or made anew: the database is the
/// source of truth, but a replacement that would stop a camera the media core runs is held until an
/// admin confirms it (<see cref="ConfirmReplacement"/>), and so is a second time behind in one process
/// life (another control plane pushes to the same media core). A replacement that stops nothing raises
/// the version past the media core's and pushes. An answer of <see cref="PushOutcome.OlderVersion"/>
/// raises the version past it and pushes once more in the same pass.
/// </para>
/// <para>
/// Logins. Camera passwords are opened only here, to build a push, and are in nothing the link keeps.
/// A camera whose login does not open (the key file is not the one it was sealed with) cannot be
/// described, so the push lists it in <c>kept_cameras</c>: the media core keeps it running exactly as
/// it runs, with the login it last had, and every other change goes through.
/// </para>
/// <para>
/// Event footage (revision 3). After the configuration, a pass keeps the media core at the footage the counted events
/// protect (<see cref="EventFootage.Protect"/>), built from the event log, the settings and the stored cameras. The set is
/// rebuilt at every connect, every <see cref="EventFootageRefresh"/> (ranges age out), and while it is marked changed
/// (<see cref="EventFootageChanged"/>) at most once every <see cref="EventFootageMinRebuild"/>; between rebuilds the last
/// set and its digest are kept. It is sent when the media core's digest differs from the set's, so neither side's restart
/// nor a lost change leaves it behind, and an equal digest sends nothing. A set refused whole is not sent again until the
/// set changes. Nothing is sent to a media core older than <see cref="Wire.ContractRevision.EventFootage"/>.
/// </para>
/// </summary>
public sealed class MediaLink : BackgroundService
{
    /// <summary>How often the media core is asked while it answers.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>The talk profiles a camera's maker's API is read from, for its talk target (Phase 1e): part of the build, read once.</summary>
    private static readonly Lazy<Talk.TalkProfiles> BuiltinTalkProfiles = new(Talk.TalkProfiles.Builtin);

    /// <summary>The longest wait between two tries while the media core does not answer.</summary>
    public static readonly TimeSpan LongestBackoff = TimeSpan.FromSeconds(30);

    /// <summary>How often the ids of deleted cameras are checked for footage left under them.</summary>
    public static readonly TimeSpan RetiredCheckInterval = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The shortest time between two rebuilds of the event footage set while it is marked changed: on a busy box events open
    /// and end every few seconds, and each rebuild reads the event log. A change waits at most this, plus a pass.
    /// </summary>
    public static readonly TimeSpan EventFootageMinRebuild = TimeSpan.FromSeconds(30);

    /// <summary>How often the event footage set is rebuilt though nothing marked it changed, so that ranges past their window leave it.</summary>
    public static readonly TimeSpan EventFootageRefresh = TimeSpan.FromMinutes(10);

    /// <summary>Alerts of the media core under which a segment listing is not to be trusted to be whole.</summary>
    private static readonly FrozenSet<string> IndexInDoubt = FrozenSet.Create(StringComparer.Ordinal, AlertKinds.IndexRebuilt, AlertKinds.FilesystemUnreadable, AlertKinds.StorageFailing, AlertKinds.IndexRowInvalid, AlertKinds.IndexIncomplete);

    private readonly IMediaCore _media;
    private readonly ControlDatabase _database;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly CaseStore? _cases;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _syncing = new(1, 1);
    private readonly TaskCompletionSource _firstPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Counter<long> _pushes;
    private readonly Histogram<double> _pushDuration;
    private readonly Counter<long> _released;
    private readonly Counter<long> _footageSends;
    private readonly EventStore? _events;
    private readonly IDisposable? _eventSubscription;
    // Told of each status, so that the browsers hear which streams start and stop writing.
    private readonly RecordingWatch? _recording;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _dirty;

    // Set by a change, read by a pass: the event footage set is to be rebuilt.
    private int _footageDirty = 1;
    private MediaLinkSnapshot _snapshot = MediaLinkSnapshot.Initial;

    // Set by a request, read by a pass: the media core's version an admin confirmed the replacement of, or 0.
    private long _confirmedRuns;

    // Touched only inside a pass, under _syncing.
    private bool _raisedPast;
    private long _refusedVersion;
    private long _started;
    private bool _everAnswered;
    private bool _needsLoginRead;
    private long? _lastRetiredCheck;
    private int _failures;
    private Wire.EventFootage? _footage;
    private int _footageCameras;
    private int _footageRanges;
    private long? _footageBuiltAt;
    private ByteString? _footageRefused;
    private bool _footageCoarsened;
    private readonly Alerts.EventRules? _rules;

    /// <param name="events">The event log the event footage set is built from; without it none is sent.</param>
    /// <param name="bus">Camera events published here mark the event footage set changed.</param>
    /// <param name="rules">Where the rows' alert footage comes from (F4, <see cref="Alerts.RulePaths"/>); none: today's review items.</param>
    public MediaLink(IMediaCore media, ControlDatabase database, CameraStore cameras, SettingsStore settings, TimeProvider time, ILoggerFactory loggers, Meter meter, CaseStore? cases = null, EventStore? events = null, IEventBus? bus = null, RecordingWatch? recording = null, Alerts.EventRules? rules = null)
    {
        _recording = recording;
        _rules = rules;
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _media = media ?? throw new ArgumentNullException(nameof(media));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _cases = cases;
        if (cases is not null)
        {
            // A clip added, moved or removed changes what the media core must keep: push at once.
            cases.Changed += Changed;
        }

        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = loggers.CreateLogger(ControlLog.MediaCategory);
        _pushes = meter.CreateCounter<long>("bullseye.control.media.pushes", "{push}", "Configurations pushed to the media core, by outcome: applied, superseded, older_version, refused, unavailable, held_for_confirmation.");
        _pushDuration = meter.CreateHistogram<double>("bullseye.control.media.push.duration", "s", "How long a push to the media core took, answer included.");
        _released = meter.CreateCounter<long>("bullseye.control.media.retired_ids.released", "{id}", "Ids of deleted cameras let go because no footage is left under them.");
        _footageSends = meter.CreateCounter<long>("bullseye.control.media.event_footage.sends", "{send}", "Event footage sets sent to the media core, by outcome: taken, refused, unavailable.");
        _events = events;
        if (events is not null && bus is not null)
        {
            // An event of a camera opened, ended or changed: the set is rebuilt at the next eligible pass, never at once.
            _eventSubscription = bus.Subscribe("media-link-event-footage", (change, _) =>
            {
                if (change.Event.CameraId is not null)
                {
                    EventFootageChanged();
                }

                return ValueTask.CompletedTask;
            });
        }

        meter.CreateObservableGauge("bullseye.control.media.reachable", () => Snapshot.Reachable ? 1L : 0L, "{state}", "1 while the media core answers, 0 while it does not.");
        meter.CreateObservableGauge("bullseye.control.media.applied.version", () => Snapshot.Status?.AppliedVersion ?? 0L, "{version}", "The configuration version the media core last said it runs.");
        meter.CreateObservableGauge("bullseye.control.media.cameras.refused", () => (long)(Snapshot.LastPush?.Refused.Count ?? 0), "{camera}", "Cameras the media core refused in the last push.");
    }

    /// <summary>Everything the link knows, at one moment. Never waits.</summary>
    public MediaLinkSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>What the media core last said; null until it answered once. Kept while it is unreachable, with <see cref="Reachable"/> false.</summary>
    public Wire.StatusReply? LastStatus => Snapshot.Status;

    public bool Reachable => Snapshot.Reachable;

    /// <summary>See <see cref="MediaLinkSnapshot.CoreKeepsLockedFootage"/>: what the cases feature asks before it locks a clip.</summary>
    public bool CoreKeepsLockedFootage => Snapshot.CoreKeepsLockedFootage;

    /// <summary>Completes when the link's first pass is over, whatever came of it.</summary>
    public Task FirstPass => _firstPass.Task;

    /// <summary>The configuration changed: push it now, not at the next tick. Never waits; calls while a pass runs make one more pass.</summary>
    public void Changed()
    {
        // A camera added or removed changes which events protect footage too.
        EventFootageChanged();
        Volatile.Write(ref _dirty, 1);
        Volatile.Read(ref _wake).TrySetResult();
    }

    /// <summary>
    /// The events or the settings that decide the event footage set changed: it is rebuilt at the next pass that may, at most
    /// once every <see cref="EventFootageMinRebuild"/>. Never waits, and wakes no pass.
    /// </summary>
    public void EventFootageChanged() => Volatile.Write(ref _footageDirty, 1);

    /// <summary>One pass: ask, push when due, let go of retired ids. Passes run one at a time; this waits for one that runs.</summary>
    public async Task SyncOnceAsync(CancellationToken cancellation)
    {
        await _syncing.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await PassAsync(cancellation).ConfigureAwait(false);
        }
        finally
        {
            _syncing.Release();
        }
    }

    public override void Dispose()
    {
        if (_cases is not null)
        {
            _cases.Changed -= Changed;
        }

        _eventSubscription?.Dispose();

        _syncing.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's start: the first pass may wait for a media core that does not answer.
        await Task.Yield();
        try
        {
            await GuardedPassAsync(stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            _firstPass.TrySetResult();
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WaitAsync(Reachable ? Interval : Backoff(), stoppingToken).ConfigureAwait(false);
                await GuardedPassAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task GuardedPassAsync(CancellationToken stoppingToken)
    {
        try
        {
            await SyncOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The link must come back at the next pass whatever went wrong in this one.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.MediaLinkFailed(_logger, ExceptionTypes(error), error.StackTrace ?? "-");

            // Counted like a media core that does not answer, so a failure that repeats backs off too.
            Interlocked.Increment(ref _failures);
            Publish(Snapshot with { Reachable = false, UnreachableSince = Snapshot.UnreachableSince ?? _time.GetUtcNow() });
        }
    }

    private TimeSpan Backoff()
    {
        int doublings = Math.Clamp(Volatile.Read(ref _failures) - 1, 0, 5);
        TimeSpan wait = TimeSpan.FromSeconds(1 << doublings);
        return wait < LongestBackoff ? wait : LongestBackoff;
    }

    /// <summary>
    /// While the media core answers: waits for <paramref name="wait"/> or for <see cref="Changed"/>,
    /// whichever comes first, and not at all when a change is waiting. While it does not answer: waits
    /// the whole <paramref name="wait"/> (the backoff) whatever changes, since a change is pushed at the
    /// reconnect anyway and asking again at once would only spin against a media core that is away.
    /// </summary>
    private async Task WaitAsync(TimeSpan wait, CancellationToken stoppingToken)
    {
        TaskCompletionSource signal = Volatile.Read(ref _wake);
        bool reachable = Reachable;
        if (!reachable || Volatile.Read(ref _dirty) == 0)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            Task delay = Task.Delay(wait, _time, stop.Token);
            await (reachable ? Task.WhenAny(signal.Task, delay) : Task.WhenAny(delay)).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
        }

        Interlocked.CompareExchange(ref _wake, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), signal);
    }

    /// <summary>
    /// Tells the media core these outages are taken, so that its status stops offering them. Call it only for ids a status
    /// offered: an older media core offers none and does not know the method. A media core that is away throws
    /// <see cref="MediaUnavailableException"/>; the outages stay offered and are taken again at the next pass.
    /// </summary>
    public async Task AcknowledgeOutagesAsync(IReadOnlyCollection<string> ids, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return;
        }

        var request = new Wire.AcknowledgeOutagesRequest();
        request.Ids.AddRange(ids);
        await _media.AcknowledgeOutagesAsync(request, cancellation).ConfigureAwait(false);
    }

    private async Task PassAsync(CancellationToken cancellation)
    {
        Wire.StatusReply status;
        try
        {
            status = await _media.GetStatusAsync(cancellation).ConfigureAwait(false);
        }
        catch (MediaUnavailableException error)
        {
            Unreachable(error);
            if (!_needsLoginRead)
            {
                // Once, so that health can say which cameras need their login while the media core is away.
                Publish(Snapshot with { NeedsLogin = NeedsLogin(_cameras.ListWithSecrets()) });
                _needsLoginRead = true;
            }

            return;
        }

        // A media core started again since the last answer is a connect too, however quickly it came back.
        bool restarted = _started != 0 && status.StartedUnixMs != 0 && status.StartedUnixMs != _started;
        bool connected = !Snapshot.Reachable || restarted;
        _started = status.StartedUnixMs;
        bool asked = Interlocked.Exchange(ref _dirty, 0) == 1;
        try
        {
            status = await PushWhenDueAsync(status, connected, asked, cancellation).ConfigureAwait(false);
            await SendEventFootageWhenDueAsync(status, connected, cancellation).ConfigureAwait(false);
        }
        catch (MediaUnavailableException error)
        {
            if (asked)
            {
                // Not lost: the next pass after the media core answers again pushes anyway.
                Volatile.Write(ref _dirty, 1);
            }

            Unreachable(error);
            return;
        }

        _started = status.StartedUnixMs != 0 ? status.StartedUnixMs : _started;
        await ReleaseRetiredIdsAsync(status, cancellation).ConfigureAwait(false);
        Volatile.Write(ref _failures, 0);
        Publish(Snapshot with { Reachable = true, Status = status, UnreachableSince = null });
        _recording?.Observe(status, _time.GetUtcNow());
        if (connected || !_everAnswered)
        {
            int revision = Wire.ContractRevision.Of(status);
            ControlLog.MediaCoreReachable(_logger, status.AppliedVersion, revision);
        }

        _everAnswered = true;
    }

    /// <returns>The media core's status after the push, or the status it was given when nothing was pushed.</returns>
    private async Task<Wire.StatusReply> PushWhenDueAsync(Wire.StatusReply status, bool connected, bool asked, CancellationToken cancellation)
    {
        long runs = status.AppliedVersion;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            long wanted = _database.ConfigVersion;
            bool due = connected || asked || attempt > 0 || runs != wanted;
            if (!due || (wanted == 0 && runs == 0))
            {
                // Nothing to push, or nothing was ever configured on either side.
                return status;
            }

            if (wanted == _refusedVersion && runs <= wanted && !connected && !asked && attempt == 0)
            {
                // Refused whole already, and nothing has changed since: asking again gets the same answer.
                return status;
            }

            // Decided before any login is opened: while held, a pass opens none.
            if (Held(status, runs, wanted))
            {
                return status;
            }

            // The version first, then one snapshot of each store: a change in between gets its own push.
            IReadOnlyList<StoredCamera> stored = _cameras.ListWithSecrets();
            StoredSettings settings = _settings.Snapshot();

            // A media core that would ignore the ranges is sent none, and the health report says the clips are not protected.
            IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)>? locked = _cases is not null && Wire.ContractRevision.KeepsLockedFootage(status) ? _cases.AllClipSpans() : null;
            IReadOnlySet<string> needsLogin = NeedsLogin(stored);
            _needsLoginRead = true;
            if (runs > wanted)
            {
                long raised = _database.EnsureConfigVersionAtLeast(runs + 1);
                _raisedPast = true;
                if (Running(status).Count > 0)
                {
                    // Said only when the push replaces something: a media core that runs no camera loses nothing.
                    ControlLog.DatabaseBehindMediaCore(_logger, runs, wanted, raised);
                    Publish(Snapshot with { DatabaseBehindAt = _time.GetUtcNow() });
                }

                wanted = raised;
            }

            Publish(Snapshot with { ReplacementHeld = null });
            Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(wanted, stored, settings, _cameras.RestartGenerations(), locked, _cameras.AllTalkFacts(), BuiltinTalkProfiles.Value);
            int cameras = desired.Cameras.Count;
            Wire.ContractLog.Configuration(_logger, desired);
            long started = _time.GetTimestamp();
            Wire.ApplyReply reply;
            try
            {
                reply = await _media.ApplyAsync(desired, cancellation).ConfigureAwait(false);
            }
            catch (MediaRefusedException refused)
            {
                if (_refusedVersion != wanted)
                {
                    ControlLog.ConfigurationRefused(_logger, wanted, refused.Message);
                }

                _refusedVersion = wanted;
                _pushes.Add(1, new KeyValuePair<string, object?>("outcome", "refused"));
                Publish(Snapshot with { NeedsLogin = needsLogin, LastPush = new PushResult(wanted, PushOutcome.Refused, [], [.. desired.KeptCameras], refused.Message, _time.GetUtcNow()) });
                return status;
            }
            catch (MediaUnavailableException)
            {
                _pushes.Add(1, new KeyValuePair<string, object?>("outcome", "unavailable"));
                throw;
            }
            finally
            {
                // The passwords are in nothing the link keeps.
                desired.Cameras.Clear();
            }

            _refusedVersion = 0;
            _pushDuration.Record(_time.GetElapsedTime(started).TotalSeconds);
            PushOutcome outcome = OutcomeOf(reply, wanted);
            _pushes.Add(1, new KeyValuePair<string, object?>("outcome", outcome switch
            {
                PushOutcome.Superseded => "superseded",
                PushOutcome.OlderVersion => "older_version",
                _ => "applied",
            }));
            if (outcome == PushOutcome.OlderVersion)
            {
                ControlLog.ConfigurationOlder(_logger, wanted, reply.AppliedVersion);
                if (attempt == 0)
                {
                    // Past both what runs and what was sent: a newer version may be waiting in the media core.
                    _database.EnsureConfigVersionAtLeast(Math.Max(reply.AppliedVersion, wanted) + 1);
                    _raisedPast = true;
                    runs = reply.AppliedVersion;
                    continue;
                }
            }

            List<CameraRefusal> refusals = [.. reply.Refused.Where(refusal => refusal.CameraId.Length > 0).Select(refusal => new CameraRefusal(refusal.CameraId, Reason(refusal.Reason)))];
            string said = outcome.ToString();
            ControlLog.ConfigurationPushed(_logger, wanted, cameras, said, reply.StreamsStarted, reply.StreamsStopped, reply.StreamsRestarted, refusals.Count);
            foreach (CameraRefusal refusal in refusals)
            {
                ControlLog.CameraRefused(_logger, refusal.CameraId, wanted, refusal.Reason);
            }

            Publish(Snapshot with { NeedsLogin = needsLogin, LastPush = new PushResult(wanted, outcome, refusals, [.. desired.KeptCameras], null, _time.GetUtcNow()) });
            return await _media.GetStatusAsync(cancellation).ConfigureAwait(false);
        }

        return status;
    }

    /// <summary>
    /// Keeps the media core at the event footage set (see the class's remarks): rebuilds the set when due, then sends it when
    /// the media core holds another digest. A refusal is said once and the set waits for a change; a media core that does not
    /// answer throws <see cref="MediaUnavailableException"/>, and the next connect rebuilds and sends again. Anything else that
    /// goes wrong (the event log cannot be read) is said, marks the set changed again, and leaves the rest of the pass alone:
    /// the media core keeps the set it holds.
    /// </summary>
    private async Task SendEventFootageWhenDueAsync(Wire.StatusReply status, bool connected, CancellationToken cancellation)
    {
        if (_events is null || !Wire.ContractRevision.KeepsEventFootage(status))
        {
            return;
        }

        if (connected)
        {
            // A media core that came back may be another one (upgraded): a set it refused before is offered again.
            _footageRefused = null;
        }

        try
        {
            await SendEventFootageAsync(status, connected, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not MediaUnavailableException and not OperationCanceledException)
        {
            ControlLog.EventFootageFailed(_logger, ExceptionTypes(error), error.StackTrace ?? "-");

            // Tried again after the shortest wait between rebuilds, not at every pass.
            _footageBuiltAt = _time.GetTimestamp();
            Volatile.Write(ref _footageDirty, 1);
        }
    }

    private async Task SendEventFootageAsync(Wire.StatusReply status, bool connected, CancellationToken cancellation)
    {
        bool BuiltWithin(TimeSpan span) => _footageBuiltAt is { } built && _time.GetElapsedTime(built) < span;
        bool due = _footageBuiltAt is null
            || connected
            || !BuiltWithin(EventFootageRefresh)
            || (Volatile.Read(ref _footageDirty) == 1 && !BuiltWithin(EventFootageMinRebuild));
        if (due)
        {
            // Cleared before the read: a change that lands during it marks the set again.
            Volatile.Write(ref _footageDirty, 0);
            BuildEventFootage();
        }

        if (_footage is not { } footage || status.EventFootageDigest == footage.Digest || footage.Digest == _footageRefused)
        {
            return;
        }

        try
        {
            await _media.SetEventFootageAsync(footage, cancellation).ConfigureAwait(false);
        }
        catch (MediaRefusedException refused)
        {
            _footageRefused = footage.Digest;
            ControlLog.EventFootageRefused(_logger, _footageCameras, _footageRanges, refused.Message);
            _footageSends.Add(1, new KeyValuePair<string, object?>("outcome", "refused"));
            return;
        }
        catch (MediaUnavailableException)
        {
            _footageSends.Add(1, new KeyValuePair<string, object?>("outcome", "unavailable"));
            throw;
        }

        _footageRefused = null;
        _footageSends.Add(1, new KeyValuePair<string, object?>("outcome", "taken"));
    }

    private void BuildEventFootage()
    {
        StoredSettings settings = _settings.Snapshot();
        HashSet<string> stored = [.. _cameras.List().Select(camera => camera.Id)];

        // The oldest end any camera's window reaches; none when a camera has no bound.
        DateTimeOffset now = _time.GetUtcNow();
        DateTimeOffset? endedSince = null;
        foreach (string id in stored)
        {
            if (EventFootage.OldestEnd(settings.Resolve(id).Settings, now) is not { } oldest)
            {
                endedSince = null;
                break;
            }

            endedSince = endedSince is { } earlier && earlier < oldest ? earlier : oldest;
        }

        // Only the sources and kinds some stored camera counts are read; Protect still decides per camera.
        var counted = new HashSet<(string Source, string? Kind)>();
        foreach (string id in stored)
        {
            foreach (CountedEvent entry in settings.Resolve(id).Settings.CountedEvents)
            {
                if (entry is not null)
                {
                    counted.Add((EventSourceNames.Name(entry.Source), entry.Kind));
                }
            }
        }

        // A source counted with every kind takes in its single kinds.
        counted.RemoveWhere(pair => pair.Kind is not null && counted.Contains((pair.Source, null)));
        IReadOnlyList<EventFootageRow> rows = stored.Count == 0 ? [] : _events!.FootageRows(endedSince, counted, withIds: _rules?.Path == Alerts.RulePath.FilterRules);
        if (_rules is not null)
        {
            rows = _rules.Keeping(rows);
        }

        EventFootageSet set = EventFootage.Protect(rows, id => settings.Resolve(id).Settings, stored, now);
        Wire.EventFootage footage = ToWire(set);
        if (set.Coarsened && !_footageCoarsened)
        {
            // Said when the set goes over the cap, not at every rebuild while it stays over.
            ControlLog.EventFootageCoarsened(_logger, EventFootage.MaxRanges, set.RangeCount);
        }

        _footageCoarsened = set.Coarsened;

        _footage = footage;
        _footageCameras = set.Cameras.Count;
        _footageRanges = set.RangeCount;
        _footageBuiltAt = _time.GetTimestamp();
    }

    /// <summary>
    /// The set as the media core takes it, with its digest: SHA-256 of the serialized cameras, in the set's order (ordinal by
    /// camera id), so the same set always has the same digest. Starts are floored and ends ceiled to the millisecond, so
    /// rounding never protects less than the set says.
    /// </summary>
    public static Wire.EventFootage ToWire(EventFootageSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        var footage = new Wire.EventFootage();
        foreach (CameraEventFootage camera in set.Cameras)
        {
            var wire = new Wire.CameraEventFootage { CameraId = camera.CameraId };
            foreach (EventFootageRange range in camera.Ranges)
            {
                wire.StartUnixMs.Add(FloorMs(range.Start));
                wire.EndUnixMs.Add(CeilMs(range.End));
            }

            if (camera.OpenFrom is { } openFrom)
            {
                wire.OpenFromUnixMs = FloorMs(openFrom);
            }

            foreach (EventFootageRange range in camera.AlertRanges)
            {
                wire.AlertStartUnixMs.Add(FloorMs(range.Start));
                wire.AlertEndUnixMs.Add(CeilMs(range.End));
            }

            if (camera.AlertOpenFrom is { } alertOpenFrom)
            {
                wire.AlertOpenFromUnixMs = FloorMs(alertOpenFrom);
            }

            footage.Cameras.Add(wire);
        }

        footage.Digest = ByteString.CopyFrom(SHA256.HashData(footage.ToByteArray()));
        return footage;
    }

    private static long FloorMs(DateTimeOffset at)
    {
        (long ms, long rest) = Math.DivRem(at.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks, TimeSpan.TicksPerMillisecond);
        return rest < 0 ? ms - 1 : ms;
    }

    private static long CeilMs(DateTimeOffset at)
    {
        (long ms, long rest) = Math.DivRem(at.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks, TimeSpan.TicksPerMillisecond);
        return rest > 0 ? ms + 1 : ms;
    }

    /// <summary>
    /// Whether this push must wait for an admin. A hold is decided when the database is behind the media
    /// core and its configuration would stop a camera the media core runs (or the database is behind a
    /// second time in this process's life: another control plane pushes). It is then kept in the control
    /// database, so neither the edits that raise the database's version past the media core's nor a
    /// restart of the control plane end it. While it is kept, every push that would stop a camera the
    /// media core runs and the database does not list is held, whatever the versions. It ends when an
    /// admin confirms (<see cref="ConfirmReplacement"/>), or when nothing would stop any more (the cameras
    /// were added again, or the media core runs them no longer); one held for another control plane ends
    /// by a confirmation only. The version is never raised while held.
    /// <para>
    /// Only the camera list is read here, never a login: a pass that is held opens none.
    /// </para>
    /// </summary>
    /// <returns>True when the push is held.</returns>
    private bool Held(Wire.StatusReply status, long runs, long wanted)
    {
        StoredReplacementHold? kept = _database.ReplacementHold();
        if (kept is null && runs <= wanted)
        {
            Publish(Snapshot with { ReplacementHeld = null });
            return false;
        }

        HashSet<string> listed = [.. _cameras.List().Select(camera => camera.Id)];
        string[] wouldStop = [.. Running(status).Where(id => !listed.Contains(id)).Order(StringComparer.Ordinal)];

        // A confirmation is for the version the media core ran when it was given: one that moved on since disarms it.
        long confirmed = Interlocked.Read(ref _confirmedRuns);
        if (confirmed != 0 && confirmed != runs)
        {
            Interlocked.CompareExchange(ref _confirmedRuns, 0, confirmed);
            confirmed = 0;
        }

        if (kept is not null)
        {
            if (kept.AnotherControlPlane || wouldStop.Length > 0)
            {
                if (!_needsLoginRead)
                {
                    // Once, so that health can say which cameras need their login while the push is held.
                    Publish(Snapshot with { NeedsLogin = NeedsLogin(_cameras.ListWithSecrets()) });
                    _needsLoginRead = true;
                }

                Publish(Snapshot with { ReplacementHeld = new ReplacementHold(kept.Runs, wanted, wouldStop, kept.AnotherControlPlane, DateTimeOffset.FromUnixTimeMilliseconds(kept.SinceUnixMs)) });
                return true;
            }

            // Nothing would stop any more: the hold has nothing left to protect.
            _database.ClearReplacementHold();
            ControlLog.ReplacementReleased(_logger, kept.Runs);
            if (runs <= wanted)
            {
                Publish(Snapshot with { ReplacementHeld = null });
                return false;
            }
        }

        bool another = _raisedPast;
        if (wouldStop.Length == 0 && !another)
        {
            Publish(Snapshot with { ReplacementHeld = null });
            return false;
        }

        if (confirmed == runs)
        {
            Interlocked.Exchange(ref _confirmedRuns, 0);
            Publish(Snapshot with { ReplacementHeld = null });
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();
        _database.SetReplacementHold(new StoredReplacementHold(runs, wouldStop, another, now.ToUnixTimeMilliseconds()));

        // A new hold takes a new confirmation.
        Interlocked.Exchange(ref _confirmedRuns, 0);
        ControlLog.ReplacementHeld(_logger, runs, wanted, wouldStop.Length, another);
        _pushes.Add(1, new KeyValuePair<string, object?>("outcome", "held_for_confirmation"));
        Publish(Snapshot with { ReplacementHeld = new ReplacementHold(runs, wanted, wouldStop, another, now) });
        return true;
    }

    /// <summary>
    /// An admin confirms that the database's configuration replaces what the media core runs, as held in
    /// the control database. The hold is forgotten, and the next pass pushes; should the media core run
    /// another version by then and the push still stop cameras, that is held anew.
    /// </summary>
    /// <returns>The hold that was confirmed, or null when nothing was held.</returns>
    public ReplacementHold? ConfirmReplacement()
    {
        if (_database.ReplacementHold() is not { } kept || !_database.ClearReplacementHold())
        {
            return null;
        }

        Interlocked.Exchange(ref _confirmedRuns, kept.Runs);
        Changed();
        return new ReplacementHold(kept.Runs, _database.ConfigVersion, kept.WouldStop, kept.AnotherControlPlane, DateTimeOffset.FromUnixTimeMilliseconds(kept.SinceUnixMs));
    }

    private static PushOutcome OutcomeOf(Wire.ApplyReply reply, long sent) => reply.Outcome switch
    {
        Wire.ApplyOutcome.Applied => PushOutcome.Applied,
        Wire.ApplyOutcome.Superseded => PushOutcome.Superseded,
        Wire.ApplyOutcome.OlderVersion => PushOutcome.OlderVersion,

        // A media core older than the field: it says only which version runs.
        _ => reply.AppliedVersion > sent ? PushOutcome.OlderVersion : PushOutcome.Applied,
    };

    private static string Reason(string reason) => reason.Length == 0 ? "The media core gave no reason." : reason[..Math.Min(reason.Length, 300)];

    private static FrozenSet<string> NeedsLogin(IReadOnlyList<StoredCamera> stored) =>
        stored.Where(camera => camera.NeedsLogin).Select(camera => camera.Camera.Id).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The cameras the media core runs something for.</summary>
    private static HashSet<string> Running(Wire.StatusReply status)
    {
        var running = new HashSet<string>(StringComparer.Ordinal);
        running.UnionWith(status.Streams.Select(stream => stream.CameraId));
        running.UnionWith(status.Cameras.Where(camera => camera.HasRunsVersion).Select(camera => camera.CameraId));
        return running;
    }

    /// <summary>
    /// Lets go of the ids of deleted cameras that have no footage left. A listing is not proof of
    /// absence (Task 12's ruling), so only a whole answer counts: the media core answered for both
    /// roles with nothing, has measured its storage, runs nothing under the id, and reports nothing
    /// that puts its index in doubt. Anything else waits for the next check.
    /// </summary>
    private async Task ReleaseRetiredIdsAsync(Wire.StatusReply status, CancellationToken cancellation)
    {
        if (_lastRetiredCheck is { } last && _time.GetElapsedTime(last) < RetiredCheckInterval)
        {
            return;
        }

        _lastRetiredCheck = _time.GetTimestamp();
        if (status.Storage is null || status.Alerts.Any(alert => IndexInDoubt.Contains(alert.Kind)))
        {
            return;
        }

        IReadOnlyList<RetiredCameraId> retired = _cameras.RetiredIds();
        if (retired.Count == 0)
        {
            return;
        }

        HashSet<string> running = Running(status);
        running.UnionWith(status.Cameras.Select(camera => camera.CameraId));
        // An id retired only just now may still have an open segment, which has no index row until it
        // closes: such an id waits at least one check interval.
        DateTimeOffset now = _time.GetUtcNow();
        long until = now.AddDays(1).ToUnixTimeMilliseconds();
        foreach (RetiredCameraId id in retired.Where(id => !running.Contains(id.Id) && now - id.RetiredUtc >= RetiredCheckInterval))
        {
            try
            {
                Wire.SegmentsReply main = await _media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = id.Id, Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = until }, cancellation).ConfigureAwait(false);
                Wire.SegmentsReply sub = await _media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = id.Id, Role = Wire.StreamRole.Sub, FromUnixMs = 0, ToUnixMs = until }, cancellation).ConfigureAwait(false);
                if (main.IndexIncomplete || sub.IndexIncomplete)
                {
                    // Never asked for (accept_incomplete stays unset), and kept out all the same: a list that may be
                    // missing footage says nothing about this id, as a refusal does not. The ids wait for a whole index.
                    return;
                }

                if (main.Segments.Count == 0 && sub.Segments.Count == 0 && _cameras.ReleaseRetiredId(id.Id))
                {
                    ControlLog.RetiredIdReleased(_logger, id.Id);
                    _released.Add(1);
                }
            }
            catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
            {
                // An older media core, or one that went away meanwhile: the ids wait. The next pass says whether it answers.
                return;
            }
        }
    }

    private void Unreachable(MediaUnavailableException error)
    {
        Interlocked.Increment(ref _failures);
        _recording?.Lost(_time.GetUtcNow());
        MediaLinkSnapshot before = Snapshot;
        Publish(before with { Reachable = false, UnreachableSince = before.UnreachableSince ?? _time.GetUtcNow() });
        if (before.Reachable || (!_everAnswered && Volatile.Read(ref _failures) == 1))
        {
            ControlLog.MediaCoreUnreachable(_logger, error.Message);
        }
    }

    private void Publish(MediaLinkSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);

    private static string ExceptionTypes(Exception error)
    {
        var types = new List<string>();
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            types.Add(current.GetType().FullName ?? current.GetType().Name);
        }

        return string.Join(" <- ", types);
    }
}
