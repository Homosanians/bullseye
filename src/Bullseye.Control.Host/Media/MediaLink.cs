using System.Collections.Frozen;
using System.Diagnostics.Metrics;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Media;

/// <summary>What became of the last configuration the link pushed, or held back.</summary>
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

    /// <summary>Not sent: it would stop the recording of cameras whose login cannot be opened (<see cref="PushResult.Held"/>).</summary>
    Held,
}

/// <summary>One camera of a configuration the media core would not run as asked, with its reason in words for a person.</summary>
public sealed record CameraRefusal(string CameraId, string Reason);

/// <summary>The last push, or the last push held back.</summary>
/// <param name="Version">The version it was pushed as.</param>
/// <param name="Outcome">What became of it.</param>
/// <param name="Refused">The cameras the media core refused; empty unless <see cref="PushOutcome.Applied"/> or <see cref="PushOutcome.Superseded"/>.</param>
/// <param name="Held">The cameras it was held back for; empty unless <see cref="PushOutcome.Held"/>.</param>
/// <param name="Reason">Why it was refused whole; null unless <see cref="PushOutcome.Refused"/>.</param>
/// <param name="At">When.</param>
public sealed record PushResult(long Version, PushOutcome Outcome, IReadOnlyList<CameraRefusal> Refused, IReadOnlyList<string> Held, string? Reason, DateTimeOffset At);

/// <summary>Everything the link knows, taken at one moment: what the API's devices and health read.</summary>
/// <param name="Reachable">The media core answered the last pass.</param>
/// <param name="Status">What the media core last said; null until it answered once. Kept while it is unreachable.</param>
/// <param name="UnreachableSince">When it stopped answering; null while it answers.</param>
/// <param name="LastPush">The last push; null before the first.</param>
/// <param name="NeedsLogin">The cameras whose login did not open when the link last read them.</param>
/// <param name="DatabaseBehindAt">When the database was found behind the media core and its configuration replaced the media core's; null when it never was in this process's life.</param>
public sealed record MediaLinkSnapshot(
    bool Reachable,
    Wire.StatusReply? Status,
    DateTimeOffset? UnreachableSince,
    PushResult? LastPush,
    IReadOnlySet<string> NeedsLogin,
    DateTimeOffset? DatabaseBehindAt)
{
    public static MediaLinkSnapshot Initial { get; } = new(false, null, null, null, FrozenSet<string>.Empty, null);
}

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
/// source of truth, so its version is raised past the media core's and its configuration is pushed
/// and replaces what runs (cameras missing from it stop; their footage stays), with a warning in the
/// log and in health. An answer of <see cref="PushOutcome.OlderVersion"/> is met the same way, once per pass.
/// </para>
/// <para>
/// Logins. Camera passwords are opened only here, to build a push, and are in nothing the link keeps.
/// A camera whose login does not open (the key file is not the one it was sealed with) cannot be
/// pushed. When the media core still records it, the push is held back rather than stop that
/// recording; deleting the camera or giving it its login again lets the push go.
/// </para>
/// </summary>
public sealed class MediaLink : BackgroundService
{
    /// <summary>How often the media core is asked while it answers.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>The longest wait between two tries while the media core does not answer.</summary>
    public static readonly TimeSpan LongestBackoff = TimeSpan.FromSeconds(30);

    /// <summary>How often the ids of deleted cameras are checked for footage left under them.</summary>
    public static readonly TimeSpan RetiredCheckInterval = TimeSpan.FromMinutes(10);

    /// <summary>Alerts of the media core under which a segment listing is not to be trusted to be whole.</summary>
    private static readonly FrozenSet<string> IndexInDoubt = FrozenSet.Create(StringComparer.Ordinal, "index-rebuilt", "filesystem-unreadable", "storage-failing");

    private readonly IMediaCore _media;
    private readonly ControlDatabase _database;
    private readonly CameraStore _cameras;
    private readonly SettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _syncing = new(1, 1);
    private readonly TaskCompletionSource _firstPass = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Counter<long> _pushes;
    private readonly Histogram<double> _pushDuration;
    private readonly Counter<long> _released;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _dirty;
    private MediaLinkSnapshot _snapshot = MediaLinkSnapshot.Initial;

    // Touched only inside a pass, under _syncing.
    private bool _everAnswered;
    private bool _needsLoginRead;
    private long _heldVersion;
    private long? _lastRetiredCheck;
    private int _failures;

    public MediaLink(IMediaCore media, ControlDatabase database, CameraStore cameras, SettingsStore settings, TimeProvider time, ILoggerFactory loggers, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _media = media ?? throw new ArgumentNullException(nameof(media));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _cameras = cameras ?? throw new ArgumentNullException(nameof(cameras));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = loggers.CreateLogger(ControlLog.MediaCategory);
        _pushes = meter.CreateCounter<long>("bullseye.control.media.pushes", "{push}", "Configurations pushed to the media core, or held back, by outcome: applied, superseded, older_version, refused, held, unavailable.");
        _pushDuration = meter.CreateHistogram<double>("bullseye.control.media.push.duration", "s", "How long a push to the media core took, answer included.");
        _released = meter.CreateCounter<long>("bullseye.control.media.retired_ids.released", "{id}", "Ids of deleted cameras let go because no footage is left under them.");
        meter.CreateObservableGauge("bullseye.control.media.reachable", () => Snapshot.Reachable ? 1L : 0L, "{state}", "1 while the media core answers, 0 while it does not.");
        meter.CreateObservableGauge("bullseye.control.media.applied.version", () => Snapshot.Status?.AppliedVersion ?? 0L, "{version}", "The configuration version the media core last said it runs.");
        meter.CreateObservableGauge("bullseye.control.media.cameras.refused", () => (long)(Snapshot.LastPush?.Refused.Count ?? 0), "{camera}", "Cameras the media core refused in the last push.");
    }

    /// <summary>Everything the link knows, at one moment. Never waits.</summary>
    public MediaLinkSnapshot Snapshot => Volatile.Read(ref _snapshot);

    /// <summary>What the media core last said; null until it answered once. Kept while it is unreachable, with <see cref="Reachable"/> false.</summary>
    public Wire.StatusReply? LastStatus => Snapshot.Status;

    public bool Reachable => Snapshot.Reachable;

    /// <summary>Completes when the link's first pass is over, whatever came of it.</summary>
    public Task FirstPass => _firstPass.Task;

    /// <summary>The configuration changed: push it now, not at the next tick. Never waits; calls while a pass runs make one more pass.</summary>
    public void Changed()
    {
        Volatile.Write(ref _dirty, 1);
        Volatile.Read(ref _wake).TrySetResult();
    }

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

        bool connected = !Snapshot.Reachable;
        bool asked = Interlocked.Exchange(ref _dirty, 0) == 1;
        try
        {
            status = await PushWhenDueAsync(status, connected, asked, cancellation).ConfigureAwait(false);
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

        await ReleaseRetiredIdsAsync(status, cancellation).ConfigureAwait(false);
        Volatile.Write(ref _failures, 0);
        Publish(Snapshot with { Reachable = true, Status = status, UnreachableSince = null });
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
            if (runs > wanted)
            {
                long raised = _database.EnsureConfigVersionAtLeast(runs + 1);
                if (Running(status).Count > 0)
                {
                    // Said only when the push replaces something: a media core that runs no camera loses nothing.
                    ControlLog.DatabaseBehindMediaCore(_logger, runs, wanted, raised);
                    Publish(Snapshot with { DatabaseBehindAt = _time.GetUtcNow() });
                }

                wanted = raised;
            }

            bool due = connected || asked || attempt > 0 || runs != wanted;
            if (wanted == 0 || !due)
            {
                return status;
            }

            if (wanted == _heldVersion && !connected && !asked && attempt == 0)
            {
                // Held back for this version already, and nothing has changed since: no need to open every login again.
                return status;
            }

            // The version first, then one snapshot of each store: a change in between gets its own push.
            IReadOnlyList<StoredCamera> stored = _cameras.ListWithSecrets();
            StoredSettings settings = _settings.Snapshot();
            IReadOnlySet<string> needsLogin = NeedsLogin(stored);
            _needsLoginRead = true;
            HashSet<string> running = Running(status);
            string[] held = [.. needsLogin.Where(running.Contains).Order(StringComparer.Ordinal)];
            if (held.Length > 0)
            {
                if (_heldVersion != wanted)
                {
                    ControlLog.ConfigurationHeld(_logger, wanted, string.Join(", ", held));
                    _pushes.Add(1, new KeyValuePair<string, object?>("outcome", "held"));
                }

                _heldVersion = wanted;
                Publish(Snapshot with { NeedsLogin = needsLogin, LastPush = new PushResult(wanted, PushOutcome.Held, [], held, null, _time.GetUtcNow()) });
                return status;
            }

            _heldVersion = 0;
            Wire.DesiredConfiguration desired = DesiredConfigurationBuilder.Build(wanted, stored, settings);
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
                ControlLog.ConfigurationRefused(_logger, wanted, refused.Message);
                _pushes.Add(1, new KeyValuePair<string, object?>("outcome", "refused"));
                Publish(Snapshot with { NeedsLogin = needsLogin, LastPush = new PushResult(wanted, PushOutcome.Refused, [], [], refused.Message, _time.GetUtcNow()) });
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
                runs = Math.Max(reply.AppliedVersion, wanted);
                if (attempt == 0)
                {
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

            Publish(Snapshot with { NeedsLogin = needsLogin, LastPush = new PushResult(wanted, outcome, refusals, [], null, _time.GetUtcNow()) });
            return await _media.GetStatusAsync(cancellation).ConfigureAwait(false);
        }

        return status;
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
        long until = _time.GetUtcNow().AddDays(1).ToUnixTimeMilliseconds();
        foreach (RetiredCameraId id in retired.Where(id => !running.Contains(id.Id)))
        {
            try
            {
                Wire.SegmentsReply main = await _media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = id.Id, Role = Wire.StreamRole.Main, FromUnixMs = 0, ToUnixMs = until }, cancellation).ConfigureAwait(false);
                Wire.SegmentsReply sub = await _media.ListSegmentsAsync(new Wire.SegmentsRequest { CameraId = id.Id, Role = Wire.StreamRole.Sub, FromUnixMs = 0, ToUnixMs = until }, cancellation).ConfigureAwait(false);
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
