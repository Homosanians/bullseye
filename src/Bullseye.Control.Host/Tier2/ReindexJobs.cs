using System.Security.Cryptography;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// One re-index run: a module's current model over our tracks of one camera (or every camera with the module on,
/// <see cref="ReadGrant.AnyCamera"/>) that started in [<paramref name="From"/>, <paramref name="To"/>). <paramref name="State"/> is one
/// of <see cref="ReindexJobs.Queued"/>, <see cref="ReindexJobs.Running"/>, <see cref="ReindexJobs.Done"/> or
/// <see cref="ReindexJobs.Cancelled"/>. Of its <paramref name="Total"/> objects, <paramref name="Done"/> were read again,
/// <paramref name="Gone"/> had no footage left and <paramref name="Unchanged"/> were read with nothing found (both keep their old rows), and
/// <paramref name="Failed"/> failed, were dropped (module off, invalid) or went with their tracks in the events purge. <paramref name="ModelVersion"/>
/// is the version its answers carried, or the newest the module had stored when it was asked for (empty when none).
/// <paramref name="RequestedBy"/> is the admin's user id (<see cref="ReindexJobs.System"/> when none). For a module with scenes, its
/// <paramref name="Total"/> and counts include the scene moments walked again, one job each.
/// </summary>
public sealed record ReindexRun(
    string Id,
    string CameraId,
    string Module,
    DateTimeOffset From,
    DateTimeOffset To,
    string ModelVersion,
    string State,
    int Total,
    int Done,
    int Gone,
    int Failed,
    int Unchanged,
    string RequestedBy,
    DateTimeOffset Requested);

/// <summary>
/// One camera's scenes of one hour (its start, UTC) whose vectors are of one model and version, and when the newest of them was made
///: what <see cref="ReindexJobs.Stale"/> counts scenes by.
/// </summary>
public sealed record SceneVersionHour(string Camera, DateTimeOffset Hour, string Model, string ModelVersion, DateTimeOffset Made);

/// <summary>
/// A scene a re-index cannot walk into again (an event's, motion's or picture change's): its camera, its moment and its vector's
/// model and version. A re-index reads its moment again and gives the same scene the new vector (<see cref="ReindexJobs.Rescenes"/>).
/// </summary>
public sealed record SceneVersionMoment(string Camera, DateTimeOffset At, string Model, string ModelVersion);

/// <summary>One camera's hours holding a read of an older model than the module's newest: how many hours, and how many tracks in them.</summary>
public sealed record ReindexStaleCamera(string Camera, int Hours, int Objects);

/// <summary>
/// <c>GET reindex/stale</c>, per module with tier-2 work: its newest model and version (the one its latest read carries; null before any
/// read), and the UTC hours, by the start of their tracks, that hold reads of another, per camera and in all (the Intelligence page's count).
/// </summary>
public sealed record ReindexStaleModel(string Module, string? Model, string? ModelVersion, int Hours, IReadOnlyList<ReindexStaleCamera> Cameras);

/// <summary>
/// The re-index job: runs a module's current model again over the recorded footage of a chosen
/// camera and hours, at the lowest priority (<see cref="Tier2Classes.Reindex"/>, after every other class). A run is one
/// <c>reindex_runs</c> row in the control database; its work is one <c>reindex</c> job per track of ours (<see cref="AnalysisSources.ServerAnalytics"/>,
/// a label the module reads, not weak) that started in the range on a camera where the module is on, aimed at the track's moments (its reads'
/// times and its best frame within the range, at most the module's <see cref="ModuleTier2.Moments"/>), never its whole stay. A track that
/// is not over, or that waits for a live job of the module, is left out: that read is the live one's, which tells people of it.
/// <list type="bullet">
/// <item>Reads go through the read grants: a run over one camera is issued one <c>range</c> grant,
/// over every camera one <c>all</c> grant naming the cameras the module is on for, when the admin asks for it, both audited by <see cref="ReadGrants"/>; each of its jobs goes with
/// it (<see cref="GrantFor"/>), re-issued by the system before it runs out.</item>
/// <item>A done job replaces the object's rows of the module's kind (<see cref="EnrichmentStore.Replace"/>, by the module's results);
/// a job whose footage is gone leaves them and is counted (<see cref="Settled"/>).</item>
/// <item>Cancelling removes the run's jobs, the one running too: what that one reads is let go, so only finished objects are replaced.</item>
/// <item>A module that declares scenes: its interval moments in the range are walked again (<see cref="Walk"/>), one
/// <c>reindex</c> job each with no object, read in time order. A moment's answer replaces the interval scenes made before the run in its
/// slot (the module's results do it); a moment whose footage is gone, that failed or was cancelled keeps them, as an object keeps its
/// rows. Scenes made by events, motion or a picture change are never replaced.</item>
/// <item>A module's reads are the rows of its results' <see cref="ITier2Results.ReadKind"/> (its tier-2 kind when none) that a tier-2
/// job wrote (<see cref="Tier2Tracks.Source"/>): what a track wrote itself, such as a direction, names no model of the module.</item>
/// <item>A model change does not start a run by itself; <see cref="Stale"/> counts the hours holding an older version (owner).</item>
/// </list>
/// The run and its jobs live in two databases: a run is finished when none of its jobs is left. May be used from several threads.
/// </summary>
public sealed class ReindexJobs
{
    public const string Queued = "queued", Running = "running", Done = "done", Cancelled = "cancelled";

    /// <summary>The outcome of a job whose answer read nothing: the object keeps its rows (the owner decides later whether it should).</summary>
    public const string Unchanged = "unchanged";

    /// <summary><c>requested_by</c> of a run nobody signed in asked for.</summary>
    public const string System = "system";

    private const string Columns = "id, camera_id, module, from_ms, to_ms, model_version, state, total, done, gone, failed, unchanged, requested_by, requested_ms";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>How far the grant reaches past the range either way: <see cref="StreamOffsets.GrantPadding"/>.</summary>
    public static readonly TimeSpan GrantPadding = StreamOffsets.GrantPadding;

    private readonly ControlDatabase _control;
    private readonly LogDatabase _logs;
    private readonly Tier2JobStore _queue;
    private readonly ReadGrants _grants;
    private readonly IReadOnlyList<ModuleManifest> _modules;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();

    /// <summary>One stale reindex asked at a time: two at once would both find no run and start one each.</summary>
    private readonly Lock _staleGate = new();
    private readonly Dictionary<string, (string? Token, DateTimeOffset Issued)> _issued = new(StringComparer.Ordinal);

    /// <param name="modules">The modules: those whose manifests declare tier-2 work can be re-indexed.</param>
    public ReindexJobs(ControlDatabase control, LogDatabase logs, Tier2JobStore queue, ReadGrants grants, IEnumerable<ModuleManifest> modules, TimeProvider time)
    {
        _control = control ?? throw new ArgumentNullException(nameof(control));
        _logs = logs ?? throw new ArgumentNullException(nameof(logs));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _grants = grants ?? throw new ArgumentNullException(nameof(grants));
        _modules = [.. (modules ?? throw new ArgumentNullException(nameof(modules))).Where(module => module.Tier2 is not null)];
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>Whether a module is on for a camera, by camera and module id. Without it, on everywhere.</summary>
    public Func<string, string, bool>? ModuleOn { get; init; }

    /// <summary>A user's name by their id, for what is shown and audited; null for one that is gone. Without it, the id.</summary>
    public Func<string, string?>? UserName { get; init; }

    /// <summary>
    /// The enrichment kind a module's reads are stored as, by module id (its results' <see cref="ITier2Results.ReadKind"/>); null for its
    /// tier-2 kind. Without it, the tier-2 kind.
    /// </summary>
    public Func<string, string?>? KindOf { get; init; }

    /// <summary>
    /// The scene moments a run walks again, by module id, camera (null for every camera) and range: <see cref="SceneScheduler.Walk"/>.
    /// Without it, a run reads no scenes.
    /// </summary>
    public Func<string, string?, DateTimeOffset, DateTimeOffset, IReadOnlyList<SceneMoment>>? Walk { get; init; }

    /// <summary>
    /// A module's scene vectors by camera, hour, model and version, with when the newest of each was made, by module id (its scene
    /// store's): <see cref="Stale"/> counts the hours holding scenes of an older model. Without it, none.
    /// </summary>
    public Func<string, IReadOnlyList<SceneVersionHour>>? SceneVersions { get; init; }

    /// <summary>
    /// The model and version a module uses now, by module id: for a module with a model choice, the set its setting chooses, by its vectors'
    /// model name (the set's name) and version (<see cref="Library.ModelUsage.ChosenSet"/>). <see cref="Stale"/> counts the hours holding
    /// anything else, so right after a switch every hour read by the set left counts. Null for a module with no choice in use: its newest
    /// read stands in. Without it, the newest read.
    /// </summary>
    public Func<string, (string Model, string Version)?>? Chosen { get; init; }

    /// <summary>
    /// A module's scenes that its walk does not make again (events', motion's, picture changes'), by module id, camera (null for every
    /// camera) and range: a run reads each one's moment again when its vector is of another model than the one the module uses now, and
    /// the answer gives that scene the new vector, so <see cref="Stale"/> reaches 0 once the run is done. Without it, they stay as they are.
    /// </summary>
    public Func<string, string?, DateTimeOffset, DateTimeOffset, IReadOnlyList<SceneVersionMoment>>? Rescenes { get; init; }

    /// <summary>The name of whoever asked for a run, as it is shown: the user's name, their id when it is gone, or the system.</summary>
    public string RequesterName(ReindexRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.RequestedBy == System ? "The system" : UserName?.Invoke(run.RequestedBy) ?? run.RequestedBy;
    }

    /// <summary>The module of that id that can be re-indexed (it declares tier-2 work); null otherwise.</summary>
    public ModuleManifest? ModuleOf(string id) => _modules.FirstOrDefault(module => string.Equals(module.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Starts a run over <paramref name="cameraId"/>'s tracks, or over every camera with the module on when null (the <c>all</c> grant:
    /// only for an explicit admin action), that started in [<paramref name="from"/>, <paramref name="to"/>). Issues its grant (audited, as
    /// <paramref name="requester"/>) and queues its jobs. A run with nothing to read is done at once.
    /// </summary>
    /// <exception cref="ArgumentException">The module cannot be re-indexed, or the range is empty.</exception>
    public ReindexRun Start(string? cameraId, string module, DateTimeOffset from, DateTimeOffset to, GrantRequester requester)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ModuleTier2 tier2 = ModuleOf(module)?.Tier2 ?? throw new ArgumentException("The module does no tier-2 work.", nameof(module));
        if (to <= from)
        {
            throw new ArgumentException("The range ends after it starts.", nameof(to));
        }

        if (cameraId is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(cameraId);
        }

        DateTimeOffset now = _time.GetUtcNow();
        string id = GlobalIds.New(now, Random);
        string kind = KindOf?.Invoke(module) ?? tier2.Kind;
        List<Tier2NewJob> jobs = [.. Targets(cameraId, module, tier2, kind, from, to)
            .Where(target => ModuleOn?.Invoke(target.Camera, module) ?? true)
            .Select(target => new Tier2NewJob(target.Object, target.Camera, module, Tier2Classes.Reindex, target.Moments[^1], target.Moments[0].AddMilliseconds(1), target.Moments, id))];
        SceneMoment[] scenes = ModuleOf(module)!.Scenes is not null && Walk is { } walk
            ? [.. walk(module, cameraId, from, to).Where(scene => ModuleOn?.Invoke(scene.Camera, module) ?? true)]
            : [];
        if (ModuleOf(module)!.Scenes is not null && Rescenes is { } rescenes)
        {
            // The scenes no walk makes again, of another model than the one used now: their own moments, once each.
            (string? model, string? modelVersion) = Chosen?.Invoke(module) is { } chosen ? chosen : NewestScene(SceneVersions?.Invoke(module) ?? []);
            var taken = scenes.Select(scene => (scene.Camera, scene.At)).ToHashSet();
            scenes = [.. scenes, .. rescenes(module, cameraId, from, to)
                .Where(scene => (scene.Model != model || scene.ModelVersion != modelVersion) && (ModuleOn?.Invoke(scene.Camera, module) ?? true)
                    && taken.Add((scene.Camera, scene.At)))
                .Select(scene => new SceneMoment(scene.Camera, scene.At))];
        }

        jobs.AddRange(scenes.Select(scene => new Tier2NewJob(null, scene.Camera, module, Tier2Classes.Reindex, scene.At, scene.At.AddMilliseconds(1), [scene.At], id)));
        string? version = Newest(module, kind).Version ?? NewestScene(SceneVersions?.Invoke(module) ?? []).Version;
        var run = new ReindexRun(id, cameraId ?? ReadGrant.AnyCamera, module, from, to, version ?? string.Empty, jobs.Count == 0 ? Done : Queued, jobs.Count, 0, 0, 0, 0,
            requester.UserId ?? System, now);

        // The grant first: the admin's action is audited whether or not there is anything to read. Then the jobs, then the run: a run
        // row is never there without its jobs, so nobody reading it in between finds it done with nothing left. A job settled before
        // the row is written counts on nothing; the run's total still says it was there.
        Issue(run, requester, reissue: false, [.. jobs.Select(job => job.CameraId)]);
        _queue.EnqueueAll(jobs);
        _control.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"INSERT INTO reindex_runs ({Columns}) VALUES ($id, $camera, $module, $from, $to, $version, $state, $total, 0, 0, 0, 0, $by, $at);";
            command.Parameters.AddWithValue("$id", run.Id);
            command.Parameters.AddWithValue("$camera", run.CameraId);
            command.Parameters.AddWithValue("$module", run.Module);
            command.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$to", to.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$version", run.ModelVersion);
            command.Parameters.AddWithValue("$state", run.State);
            command.Parameters.AddWithValue("$total", run.Total);
            command.Parameters.AddWithValue("$by", run.RequestedBy);
            command.Parameters.AddWithValue("$at", now.ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
        return run;
    }

    /// <summary>The run, its state brought up to date (finished when none of its jobs is left); null when there is none.</summary>
    public ReindexRun? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Read("WHERE id = $id", ("$id", id)).Select(Refresh).FirstOrDefault();
    }

    /// <summary>Every run kept, newest first.</summary>
    public IReadOnlyList<ReindexRun> List() => [.. Read("ORDER BY requested_ms DESC, id DESC").Select(Refresh)];

    /// <summary>A test's seam: called between <see cref="Page"/>'s read of the runs going and its read of the finished ones.</summary>
    internal Action? BetweenPageReads { get; set; }

    /// <summary>
    /// A page of the runs (the list needs paging): every run still waiting or running, however old, then up to
    /// <paramref name="limit"/> finished runs newest first, those asked before <paramref name="before"/> (the time and id of the last
    /// finished run of the page before) when one is given. <c>More</c> is true while older finished runs remain.
    /// </summary>
    public (IReadOnlyList<ReindexRun> Going, IReadOnlyList<ReindexRun> Finished, bool More) Page((long RequestedMs, string Id)? before, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // Brought up to date first, so a run that has just finished is listed among the finished below, not here.
        ReindexRun[] going = [.. Read("WHERE state IN ('queued', 'running') ORDER BY requested_ms DESC, id DESC").Select(Refresh).Where(run => run.State is Queued or Running)];
        BetweenPageReads?.Invoke();
        List<ReindexRun> finished = before is { } cursor
            ? Read(
                "WHERE state IN ('done', 'cancelled') AND (requested_ms < $ms OR (requested_ms = $ms AND id < $id)) ORDER BY requested_ms DESC, id DESC LIMIT $limit",
                ("$ms", cursor.RequestedMs), ("$id", cursor.Id), ("$limit", limit + 1))
            : Read("WHERE state IN ('done', 'cancelled') ORDER BY requested_ms DESC, id DESC LIMIT $limit", ("$limit", limit + 1));
        // A run that settled between the two reads is in both: it stays listed once, among those going (the next read moves it).
        HashSet<string> goingIds = [.. going.Select(run => run.Id)];
        finished.RemoveAll(run => goingIds.Contains(run.Id));
        bool more = finished.Count > limit;
        return (going, more ? finished[..limit] : finished, more);
    }

    /// <summary>
    /// Cancels a run: its jobs leave the queue, the running one too, whose answer is then let go. Objects already read stay replaced, the
    /// rest keep their rows, and the scene moments not read keep their scenes. A finished run is returned as it is; null when there is none.
    /// </summary>
    public ReindexRun? Cancel(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        int changed = _control.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE reindex_runs SET state = 'cancelled' WHERE id = $id AND state IN ('queued', 'running');";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery();
        });
        if (changed > 0)
        {
            _queue.DeleteRun(id);
            lock (_gate)
            {
                _issued.Remove(id);
            }
        }

        return Find(id);
    }

    /// <summary>
    /// The grant a job of a run is sent with: the run's, issued again by the system when less than a job's grant life
    /// (<see cref="ReadGrants.JobLifetime"/>) is left of it, so no job starts on a grant about to end. Null when the job's run is not running.
    /// </summary>
    public string? GrantFor(Tier2QueuedJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.ReindexId is not { } id)
        {
            return null;
        }

        DateTimeOffset now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_issued.TryGetValue(id, out (string? Token, DateTimeOffset Issued) held) && now < held.Issued + ReadGrants.WideLifetime - ReadGrants.JobLifetime)
            {
                return held.Token;
            }
        }

        ReindexRun? run = Read("WHERE id = $id", ("$id", id)).FirstOrDefault();
        return run is { State: Queued or Running } ? Issue(run, new GrantRequester(null, null, null), reissue: true) : null;
    }

    /// <summary>
    /// Counts a job of a run that left the queue: <see cref="Done"/> (read again, <paramref name="modelVersion"/> the version its reads
    /// carried), <see cref="Unchanged"/> (read, nothing found), <see cref="Tier2JobStore.FootageGone"/>, or any other reason it was dropped
    /// (counted failed). The run is finished when none of its jobs is left.
    /// </summary>
    public void Settled(Tier2QueuedJob job, string outcome, string? modelVersion)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(outcome);
        if (job.ReindexId is not { } id)
        {
            return;
        }

        _control.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE reindex_runs SET state = 'running', done = done + $done, gone = gone + $gone, unchanged = unchanged + $unchanged,
                    failed = failed + $failed, model_version = coalesce($version, model_version)
                WHERE id = $id AND state IN ('queued', 'running');
                """;
            bool done = outcome == Done, gone = outcome is Tier2JobStore.FootageGone or Tier2JobStore.CameraGone, unchanged = outcome == Unchanged;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$done", done ? 1 : 0);
            command.Parameters.AddWithValue("$gone", gone ? 1 : 0);
            command.Parameters.AddWithValue("$unchanged", unchanged ? 1 : 0);
            command.Parameters.AddWithValue("$failed", done || gone || unchanged ? 0 : 1);
            command.Parameters.AddWithValue("$version", (object?)modelVersion ?? DBNull.Value);
            return command.ExecuteNonQuery();
        });
        Finish(id);
    }

    /// <summary>
    /// Per module with tier-2 work, the hours holding reads of a model other than the one it uses now, and the hours holding scenes whose
    /// vector is of another (a model change does not re-index by itself; the Intelligence page shows this count). The model it
    /// uses now is the set its model choice names (<see cref="Chosen"/>); without one, its reads' newest, its scenes' when it has no reads.
    /// </summary>
    public IReadOnlyList<ReindexStaleModel> Stale() =>
        [.. _modules.Select(module =>
        {
            (string? model, string? version, SortedDictionary<string, (HashSet<long> Hours, int Objects)> hours) = StaleOf(module);
            List<ReindexStaleCamera> cameras = [.. hours.Select(each => new ReindexStaleCamera(each.Key, each.Value.Hours.Count, each.Value.Objects))];
            return new ReindexStaleModel(module.Id, model, version, cameras.Sum(camera => camera.Hours), cameras);
        })];

    /// <summary>
    /// Starts a run per camera over that camera's own stale hours (<see cref="Stale"/>), from its oldest to the end of its newest: what a
    /// switch of a module's set asks for, so the count reaches 0 once they are done, whatever each camera keeps (a
    /// camera's kept days already decide which hours hold anything). Cameras with the module off, and modules with nothing stale, get none.
    /// </summary>
    /// <exception cref="ArgumentException">The module cannot be re-indexed.</exception>
    /// <remarks>
    /// Idempotent: a camera whose stale span a run of the module still queued or running already covers gets that run back, not a second
    /// one (a second press, or two admins at once).
    /// </remarks>
    public IReadOnlyList<ReindexRun> StartStale(string module, GrantRequester requester)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ModuleManifest manifest = ModuleOf(module) ?? throw new ArgumentException("The module does no tier-2 work.", nameof(module));
        lock (_staleGate)
        {
            DateTimeOffset now = _time.GetUtcNow();
            ReindexRun[] going = [.. List().Where(run => run.Module == module && run.State is Queued or Running)];
            var runs = new List<ReindexRun>();
            foreach ((string camera, (HashSet<long> hours, _)) in StaleOf(manifest).Cameras)
            {
                if (hours.Count == 0 || ModuleOn?.Invoke(camera, module) == false)
                {
                    continue;
                }

                DateTimeOffset from = DateTimeOffset.FromUnixTimeMilliseconds(hours.Min() * 3_600_000);
                DateTimeOffset end = DateTimeOffset.FromUnixTimeMilliseconds((hours.Max() + 1) * 3_600_000);
                DateTimeOffset to = end < now ? end : now;
                runs.Add(going.FirstOrDefault(run => run.CameraId == camera && run.From <= from && run.To >= to)
                    ?? Start(camera, module, from, to, requester));
            }

            return runs;
        }
    }

    /// <summary>Whether a run of the module is queued or running: its older hours are being read again.</summary>
    public bool Going(string module) => List().Any(run => run.Module == module && run.State is Queued or Running);

    /// <summary>A module's stale hours by camera, and the model and version they are counted against (see <see cref="Stale"/>).</summary>
    private (string? Model, string? Version, SortedDictionary<string, (HashSet<long> Hours, int Objects)> Cameras) StaleOf(ModuleManifest module)
    {
        string kind = KindOf?.Invoke(module.Id) ?? module.Tier2!.Kind;
        IReadOnlyList<SceneVersionHour> sceneHours = module.Scenes is not null ? SceneVersions?.Invoke(module.Id) ?? [] : [];
        (string? model, string? version) = Newest(module.Id, kind);
        (string? sceneModel, string? sceneVersion) = NewestScene(sceneHours);
        if (Chosen?.Invoke(module.Id) is { } chosen)
        {
            (model, version) = chosen;
            (sceneModel, sceneVersion) = chosen;
        }

        var hours = new SortedDictionary<string, (HashSet<long> Hours, int Objects)>(StringComparer.Ordinal);
        if ((model ?? sceneModel) is null)
        {
            return (null, null, hours);
        }

        (HashSet<long> Hours, int Objects) Of(string camera) =>
            hours.TryGetValue(camera, out var held) ? held : hours[camera] = ([], 0);
        if (model is not null && version is not null)
        {
            using SqliteConnection connection = _logs.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT o.camera_id, o.start_ms / 3600000, count(DISTINCT o.id)
                FROM enrichments e JOIN objects o ON o.id = e.object_id
                WHERE e.module = $module AND e.kind = $kind AND e.source = $source AND (e.model <> $model OR e.model_version <> $version)
                GROUP BY o.camera_id, o.start_ms / 3600000;
                """;
            command.Parameters.AddWithValue("$module", module.Id);
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$model", model);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$source", Tier2Tracks.Source);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                (HashSet<long> held, int objects) = Of(reader.GetString(0));
                held.Add(reader.GetInt64(1));
                hours[reader.GetString(0)] = (held, objects + reader.GetInt32(2));
            }
        }

        foreach (SceneVersionHour scene in sceneHours.Where(scene => scene.Model != sceneModel || scene.ModelVersion != sceneVersion))
        {
            Of(scene.Camera).Hours.Add(scene.Hour.ToUnixTimeMilliseconds() / 3_600_000);
        }

        return (model ?? sceneModel, model is not null ? version : sceneVersion, hours);
    }

    /// <summary>The model and version of the newest scene vector made; none without scenes.</summary>
    private static (string? Model, string? Version) NewestScene(IReadOnlyList<SceneVersionHour> scenes) =>
        scenes.Count == 0 ? (null, null) : scenes.MaxBy(scene => scene.Made) is { } newest ? (newest.Model, newest.ModelVersion) : (null, null);

    /// <summary>
    /// Deletes the finished and cancelled runs asked for more than <paramref name="kept"/> ago (the event log's days: their tracks are
    /// gone by then); returns how many.
    /// </summary>
    public int Sweep(TimeSpan kept) => _control.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM reindex_runs WHERE state IN ('done', 'cancelled') AND requested_ms < $before;";
        command.Parameters.AddWithValue("$before", (_time.GetUtcNow() - kept).ToUnixTimeMilliseconds());
        return command.ExecuteNonQuery();
    });

    /// <summary>
    /// Issues the run's grant. The admin's own is audited as theirs; one the system issues again (near its end, or after a restart) is
    /// audited as the system's, naming the run and the admin who started it. A run over every camera reads only the cameras of its jobs, each one the
    /// module was on for when the run started (<paramref name="cameras"/>; issued again, those its jobs left in the queue are of): never a camera another
    /// module opened.
    /// </summary>
    private string? Issue(ReindexRun run, GrantRequester requester, bool reissue, IReadOnlyCollection<string>? cameras = null)
    {
        DateTimeOffset from = run.From - GrantPadding;
        DateTimeOffset to = run.To + GrantPadding;
        string purpose = reissue ? $"re-index run {run.Id}, started by {RequesterName(run)}" : ReadGrants.ReindexPurpose;
        string? token = run.CameraId == ReadGrant.AnyCamera
            ? _grants.ForAll(cameras ?? _queue.CamerasOfRun(run.Id), from, to, requester, purpose)
            : _grants.ForRange(run.CameraId, from, to, requester, purpose);
        lock (_gate)
        {
            _issued[run.Id] = (token, _time.GetUtcNow());
        }

        return token;
    }

    private ReindexRun Refresh(ReindexRun run) =>
        run.State is Queued or Running && Finish(run.Id) ? Read("WHERE id = $id", ("$id", run.Id)).FirstOrDefault() ?? run : run;

    /// <summary>
    /// Marks a running run done when none of its jobs is left; true when it did. Jobs that left without being counted (their tracks
    /// went in the events purge, which takes their jobs with them) are counted failed, so the counts add up to the total.
    /// </summary>
    private bool Finish(string id)
    {
        if (_queue.CountOfRun(id) > 0)
        {
            return false;
        }

        int changed = _control.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE reindex_runs SET state = 'done', failed = failed + max(0, total - done - gone - unchanged - failed)
                WHERE id = $id AND state IN ('queued', 'running');
                """;
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery();
        });
        if (changed > 0)
        {
            lock (_gate)
            {
                _issued.Remove(id);
            }
        }

        return changed > 0;
    }

    /// <summary>The module's newest model and version: those of its latest read of the kind that a tier-2 job wrote.</summary>
    private (string? Model, string? Version) Newest(string module, string kind)
    {
        using SqliteConnection connection = _logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT model, model_version FROM enrichments WHERE module = $module AND kind = $kind AND source = $source
            ORDER BY created_ms DESC, id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$module", module);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$source", Tier2Tracks.Source);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : (null, null);
    }

    /// <summary>
    /// The query of <see cref="Targets"/>: a camera's tracks, or every camera's, that are over and wait for no live job of the module.
    /// The index of the lookup is named, as Bullseye never runs ANALYZE: by another it would walk the module's queue for each track.
    /// </summary>
    internal const string TargetsQuery = """
        SELECT id, camera_id, start_ms, label, weak, best_frame_at_ms FROM objects
        WHERE source = $source AND ($camera IS NULL OR camera_id = $camera) AND start_ms >= $from AND start_ms < $to
            AND end_ms IS NOT NULL
            AND NOT EXISTS (SELECT 1 FROM tier2_jobs j INDEXED BY tier2_jobs_by_object WHERE j.object_id = objects.id AND j.module = $module AND j.klass IN ($alert, $detection))
        ORDER BY start_ms, id;
        """;

    /// <summary>
    /// Our tracks the module reads that started in the range, each with its moments newest first: its reads' times and its best frame that
    /// fall in the range, at most the module's <see cref="ModuleTier2.Moments"/>; its start when none does. Not a track that has no end yet, nor
    /// one a live job of the module is still queued or running for: a read of old footage tells no one, and one made first settles the
    /// track, so its pass would be told to nobody.
    /// </summary>
    private List<(string Object, string Camera, IReadOnlyList<DateTimeOffset> Moments)> Targets(string? cameraId, string module, ModuleTier2 tier2,
        string kind, DateTimeOffset from, DateTimeOffset to)
    {
        long fromMs = from.ToUnixTimeMilliseconds();
        long toMs = to.ToUnixTimeMilliseconds();
        var found = new List<(string Id, string Camera, long Start, List<long> Moments)>();
        using SqliteConnection connection = _logs.Connect();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = TargetsQuery;
            command.Parameters.AddWithValue("$module", module);
            command.Parameters.AddWithValue("$alert", Tier2Classes.Alert);
            command.Parameters.AddWithValue("$detection", Tier2Classes.Detection);
            command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
            command.Parameters.AddWithValue("$camera", (object?)cameraId ?? DBNull.Value);
            command.Parameters.AddWithValue("$from", fromMs);
            command.Parameters.AddWithValue("$to", toMs);
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!Tier2Tracks.Wanted(tier2, reader.GetString(3), reader.GetInt64(4) != 0))
                {
                    continue;
                }

                List<long> moments = reader.IsDBNull(5) ? [] : [reader.GetInt64(5)];
                found.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), moments));
            }
        }

        using (SqliteCommand reads = connection.CreateCommand())
        {
            reads.CommandText = """
                SELECT at_ms FROM enrichments WHERE object_id = $object AND module = $module AND kind = $kind AND source = $source AND at_ms IS NOT NULL;
                """;
            SqliteParameter objectId = reads.Parameters.Add("$object", SqliteType.Text);
            reads.Parameters.AddWithValue("$module", module);
            reads.Parameters.AddWithValue("$kind", kind);
            reads.Parameters.AddWithValue("$source", Tier2Tracks.Source);
            foreach ((string id, _, _, List<long> moments) in found)
            {
                objectId.Value = id;
                using SqliteDataReader reader = reads.ExecuteReader();
                while (reader.Read())
                {
                    moments.Add(reader.GetInt64(0));
                }
            }
        }

        return [.. found.Select(each =>
        {
            long[] inRange = [.. each.Moments.Where(at => at >= fromMs && at < toMs).Distinct().OrderDescending().Take(Math.Max(1, tier2.Moments))];
            IReadOnlyList<DateTimeOffset> moments = inRange.Length > 0
                ? [.. inRange.Select(DateTimeOffset.FromUnixTimeMilliseconds)]
                : [DateTimeOffset.FromUnixTimeMilliseconds(each.Start)];
            return (each.Id, each.Camera, moments);
        })];
    }

    private List<ReindexRun> Read(string where, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = _control.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM reindex_runs {where};";
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var runs = new List<ReindexRun>();
        while (reader.Read())
        {
            runs.Add(new ReindexRun(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(3)),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetInt32(9),
                reader.GetInt32(10),
                reader.GetInt32(11),
                reader.GetString(12),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(13))));
        }

        return runs;
    }
}
