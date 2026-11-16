using System.Threading.Channels;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>What one change of a camera's privacy masks removed (scene and object ids), and the re-index run it queued, if any.</summary>
public sealed record MaskChange(string CameraId, IReadOnlyList<string> Scenes, IReadOnlyList<string> Objects, ReindexRun? Reindex)
{
    public static MaskChange None(string cameraId) => new(cameraId, [], [], null);
}

/// <summary>
/// Masks drawn later (1g Task 11, D17, D18): when a camera's privacy masks change (<see cref="PrivacyMasks.Changed"/>), what the module
/// made of the picture under them goes.
/// <list type="bullet">
/// <item>The camera's scenes made with other masks than its current ones (their <c>mask_revision</c>) go with their vectors, at every
/// handling: a mask drawn, changed or removed alike, since a scene is one vector of the whole frame.</item>
/// <item>The camera's objects that may hold what the change hides or reveals lose the module's vectors and attribute rows, and their
/// appearance event is emptied (<see cref="AppearanceIngest.Clear"/>): those with any box overlapping the changed area at all, as the AI
/// host lays boxes and masks (<see cref="MaskCover.Touches"/>), and those whose box at the best frame lies at least
/// <see cref="MaskCover.SkipShare"/> under the masks now. The others keep theirs. <b>The changed area</b> is the masks added, moved or
/// removed since the last handled change (<see cref="MaskChangeStore"/>; a camera never handled had none); when object answers were stored
/// meanwhile with masks not handled (the camera is dirty: masks changed and changed back while it waited), every mask it has now as well.</item>
/// <item>The vector index drops what went.</item>
/// <item>When something went or the area changed, and the module is on for the camera, one re-index run is queued over the camera's
/// tracks (<see cref="ReindexJobs.Start"/>, as the system, from the earliest held to now): the footage still held is read again with the
/// masks as they are now, so what a removed or shrunk mask hid is read for the first time, and what a new one half covers is skipped by
/// the worker and stays empty. The run of the camera's previous change, if still going, is cancelled first and the new one reaches back
/// as far. Nothing comes back by itself, only through that run.</item>
/// </list>
/// The change is taken on the thread that saved the zones and handled on this service's own, one camera at a time. What was handled is
/// kept in the log database: at start every camera whose masks differ from what was handled, or that is dirty, is handled, so a change
/// made while the box was down is not lost. A zone save that leaves the masks as they were removes only scenes of other masks. A camera
/// whose handling fails is logged and tried again every <see cref="RetryEvery"/>; nothing is recorded as handled until it all went.
/// </summary>
public sealed class MaskChangeHandler : BackgroundService
{
    /// <summary>How soon a camera whose handling failed is tried again (a plain constant: a failure is a database or queue fault).</summary>
    public static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(1);

    private const string SceneOwner = "scene";

    private readonly AppearanceIngest _objects;
    private readonly LogDatabase _logs;
    private readonly MaskChangeStore _store;
    private readonly Func<string, PrivacyMaskSet> _masks;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<string> _changed = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Lock _gate = new();
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _handling = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _marked = new(StringComparer.Ordinal);
    private Dictionary<string, MaskChangeState>? _states;

    /// <param name="objects">The module's ingest: it clears an object's rows and its event, and says when an object answer is stored.</param>
    /// <param name="masks">A camera's privacy masks as they are now, with their revision.</param>
    public MaskChangeHandler(AppearanceIngest objects, LogDatabase logs, Func<string, PrivacyMaskSet> masks, TimeProvider time, ILoggerFactory loggers)
    {
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _logs = logs ?? throw new ArgumentNullException(nameof(logs));
        _masks = masks ?? throw new ArgumentNullException(nameof(masks));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
        _store = new MaskChangeStore(logs, objects.ModuleId);
        _objects.ObjectAnswerWritten += Answered;
    }

    /// <summary>The module's scenes; without them, only objects are looked at.</summary>
    public SceneStore? Scenes { get; init; }

    /// <summary>The module's vector index, which drops what went; none when null.</summary>
    public VectorSearch? Index { get; init; }

    /// <summary>Where the re-index run is queued; without it, none is.</summary>
    public ReindexJobs? Reindex { get; init; }

    /// <summary>Whether the module is on for a camera. Without it, on: a run is queued wherever something went or the area changed.</summary>
    public Func<string, bool>? ModuleOn { get; init; }

    /// <summary>The cameras, for the pass at start. Without it, only the cameras with a recorded state are looked at.</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; init; }

    /// <summary>A camera's sub and main stream sizes, so boxes and masks are laid as the AI host lays them; null when not known.</summary>
    public Func<string, PictureSizes?>? Sizes { get; init; }

    /// <summary>Takes note of a camera whose zones changed; never blocks and never throws (called on the saving thread).</summary>
    public void Changed(string cameraId)
    {
        if (cameraId is not null)
        {
            _changed.Writer.TryWrite(cameraId);
        }
    }

    /// <summary>
    /// Notes every camera whose masks are not those last handled, or that is dirty (the pass at start): a change made while the box was
    /// down, or whose handling did not finish, is handled.
    /// </summary>
    public int CatchUp()
    {
        IReadOnlyDictionary<string, MaskChangeState> states = States();
        IEnumerable<string> cameras = (Cameras?.Invoke() ?? []).Concat(states.Keys).Distinct(StringComparer.Ordinal);
        int noted = 0;
        foreach (string camera in cameras)
        {
            MaskChangeState state = states.GetValueOrDefault(camera) ?? MaskChangeState.None;
            if (state.Dirty > 0 || state.Revision != _masks(camera).Revision)
            {
                Changed(camera);
                noted++;
            }
        }

        return noted;
    }

    /// <summary>Handles every camera noted so far and every one that failed before, each once; returns how many it handled.</summary>
    public int ProcessPending()
    {
        var cameras = new List<string>();
        lock (_gate)
        {
            cameras.AddRange(_failed);
            _failed.Clear();
        }

        while (_changed.Reader.TryRead(out string? camera))
        {
            if (!cameras.Contains(camera, StringComparer.Ordinal))
            {
                cameras.Add(camera);
            }
        }

        foreach (string camera in cameras)
        {
            try
            {
                Handle(camera);
            }
#pragma warning disable CA1031 // Whatever failed, the camera stays pending and is tried again; the service goes on with the others.
            catch (Exception error)
#pragma warning restore CA1031
            {
                ControlLog.MaskChangeNotHandled(_logger, camera, error.GetType().Name);
                lock (_gate)
                {
                    _failed.Add(camera);
                }
            }
        }

        return cameras.Count;
    }

    /// <summary>Whether a camera's handling failed and waits to be tried again.</summary>
    public bool HasFailures
    {
        get
        {
            lock (_gate)
            {
                return _failed.Count > 0;
            }
        }
    }

    /// <summary>Removes what the module made on the camera under its masks as they are now, and queues the re-index (see the type's summary).</summary>
    public MaskChange Handle(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        PrivacyMaskSet set = _masks(cameraId);
        string[] marked;
        MaskChangeState state;
        lock (_gate)
        {
            // Answers made with the masks being handled now (the run's own among them) are what this handling expects: never dirty.
            _handling[cameraId] = set.Revision;
            marked = _marked.TryGetValue(cameraId, out HashSet<string>? revisions) ? [.. revisions] : [];
            state = StateOf(cameraId);
        }

        try
        {
            return Handle(cameraId, set, state, marked);
        }
        finally
        {
            lock (_gate)
            {
                _handling.Remove(cameraId);
            }
        }
    }

    private MaskChange Handle(string cameraId, PrivacyMaskSet set, MaskChangeState state, string[] marked)
    {
        // Scenes of other masks go whatever else is due: one made under a revision handled in between is caught here.
        IReadOnlyList<Scene> scenes = Scenes?.DeleteOtherMasks(cameraId, set.Revision) ?? [];
        if (scenes.Count > 0)
        {
            DropFromIndex(SceneOwner, [.. scenes.Select(scene => scene.Id)]);
        }

        // Dirty: answers were stored with masks that are neither those handled nor those now (a change and a change back while this
        // waited). Answers with the masks now are not: they hide what the masks hide. After a restart the revisions are not known, the
        // count is: then dirty.
        bool dirty = marked.Length > 0 ? marked.Any(revision => revision != set.Revision) : state.Dirty > 0;
        if (state.Revision == set.Revision && !dirty)
        {
            if (state.Dirty > 0)
            {
                Record(cameraId, set, state, state.RunId, marked);
            }

            return new MaskChange(cameraId, [.. scenes.Select(scene => scene.Id)], [], null);
        }

        IReadOnlyList<IReadOnlyList<ZonePoint>> changed = ChangedArea(state.Masks, set.Masks);
        if (dirty)
        {
            // Answers were stored with masks never handled here: whatever the masks now hide may be in them.
            changed = [.. changed, .. set.Masks.Where(mask => !changed.Any(mask.SequenceEqual))];
        }

        PictureSizes? sizes = Sizes?.Invoke(cameraId);
        if (changed.Count > 0 && Sizes is not null && sizes is null)
        {
            // Boxes and masks are laid as the AI host lays them, which needs the streams' sizes (not known before the media link's first
            // word): the camera waits, as after a failure, and is never recorded as handled with one aspect taken for both.
            lock (_gate)
            {
                _failed.Add(cameraId);
            }

            ControlLog.MaskChangeNotHandled(_logger, cameraId, "StreamSizesUnknown");
            return new MaskChange(cameraId, [.. scenes.Select(scene => scene.Id)], [], null);
        }

        List<string> cleared = [.. Objects(cameraId, set.Masks, changed, sizes).Where(_objects.Clear)];
        DateTimeOffset? earliest = EarliestTrack(cameraId);
        foreach (Scene scene in scenes)
        {
            earliest = earliest is { } held && held <= scene.From ? held : scene.From;
        }

        ReindexRun? run = null;
        DateTimeOffset now = _time.GetUtcNow();
        if ((scenes.Count > 0 || cleared.Count > 0 || changed.Count > 0) && Reindex is { } reindex && earliest is { } first && first < now
            && (ModuleOn?.Invoke(cameraId) ?? true))
        {
            // Masks are often tuned over several saves: the run of the camera's last change, if still going, gives way to this one,
            // which reaches back as far as it did. Cancelling again a run cancelled before (a handling that failed after) changes nothing.
            DateTimeOffset from = first;
            if (state.RunId is { } last && reindex.Cancel(last) is { State: ReindexJobs.Cancelled } given && given.From < from)
            {
                from = given.From;
            }

            run = reindex.Start(cameraId, _objects.ModuleId, from, now, new GrantRequester(null, null, null));
        }

        Record(cameraId, set, state, run?.Id ?? state.RunId, marked);
        if (scenes.Count > 0 || cleared.Count > 0 || run is not null)
        {
            ControlLog.MaskChangeHandled(_logger, cameraId, scenes.Count, cleared.Count, run is not null);
        }

        return new MaskChange(cameraId, [.. scenes.Select(scene => scene.Id)], cleared, run);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            CatchUp();
        }
#pragma warning disable CA1031 // The pass at start is tried again at the next change of each camera.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.MaskChangeNotHandled(_logger, "*", error.GetType().Name);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                ProcessPending();
                Task changed = _changed.Reader.WaitToReadAsync(stoppingToken).AsTask();
                if (HasFailures)
                {
                    await Task.WhenAny(changed, Task.Delay(RetryEvery, _time, stoppingToken)).ConfigureAwait(false);
                }
                else
                {
                    await changed.ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override void Dispose()
    {
        _objects.ObjectAnswerWritten -= Answered;
        base.Dispose();
    }

    /// <summary>The masks in one set and not the other, either way: those added, moved (both forms) or removed.</summary>
    internal static IReadOnlyList<IReadOnlyList<ZonePoint>> ChangedArea(IReadOnlyList<IReadOnlyList<ZonePoint>> before, IReadOnlyList<IReadOnlyList<ZonePoint>> now) =>
        [.. now.Where(mask => !before.Any(mask.SequenceEqual)), .. before.Where(mask => !now.Any(mask.SequenceEqual))];

    /// <summary>
    /// An object answer was stored with these masks: when they are not the ones last handled for the camera, it is dirty, and is handled
    /// again whatever its revision then. Never throws (called on the ingest's thread); a failure to mark it is logged.
    /// </summary>
    private void Answered(string cameraId, string maskRevision)
    {
        try
        {
            lock (_gate)
            {
                MaskChangeState state = StateOf(cameraId);
                if (state.Revision == maskRevision
                    || (_handling.TryGetValue(cameraId, out string? handling) && handling == maskRevision))
                {
                    return;
                }

                // Each revision is counted once: the answers of a change still waiting to be handled cost one write, not one each.
                if (!_marked.TryGetValue(cameraId, out HashSet<string>? marked))
                {
                    marked = new HashSet<string>(StringComparer.Ordinal);
                    _marked[cameraId] = marked;
                }

                if (!marked.Add(maskRevision))
                {
                    return;
                }

                long dirty = _store.MarkDirty(cameraId);
                States()[cameraId] = state with { Dirty = dirty };
            }

            Changed(cameraId);
        }
#pragma warning disable CA1031 // The answer is stored; the next change of the camera's masks looks at it all the same.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.MaskChangeNotHandled(_logger, cameraId, error.GetType().Name);
        }
    }

    /// <summary>
    /// Records the camera as handled with these masks and the run named; the dirty count goes back to 0 unless an answer was marked
    /// meanwhile, and the revisions marked before the handling began are forgotten.
    /// </summary>
    private void Record(string cameraId, PrivacyMaskSet set, MaskChangeState state, string? runId, string[] marked)
    {
        lock (_gate)
        {
            long dirty = _store.Handled(cameraId, set.Revision, set.Masks, runId, state.Dirty);
            States()[cameraId] = new MaskChangeState(set.Revision, set.Masks, dirty, runId);
            if (_marked.TryGetValue(cameraId, out HashSet<string>? held))
            {
                held.ExceptWith(marked);
                if (held.Count == 0)
                {
                    _marked.Remove(cameraId);
                }
            }
        }
    }

    private MaskChangeState StateOf(string cameraId)
    {
        lock (_gate)
        {
            return States().GetValueOrDefault(cameraId) ?? MaskChangeState.None;
        }
    }

    /// <summary>The recorded states, read once.</summary>
    private Dictionary<string, MaskChangeState> States()
    {
        lock (_gate)
        {
            return _states ??= new Dictionary<string, MaskChangeState>(_store.All(), StringComparer.Ordinal);
        }
    }

    /// <summary>The start of the camera's earliest track still held (ids sort by start): the re-index reads from there.</summary>
    private DateTimeOffset? EarliestTrack(string cameraId)
    {
        using SqliteConnection connection = _logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT start_ms FROM objects INDEXED BY objects_by_camera WHERE camera_id = $camera ORDER BY id LIMIT 1;";
        command.Parameters.AddWithValue("$camera", cameraId);
        return command.ExecuteScalar() is long first ? DateTimeOffset.FromUnixTimeMilliseconds(first) : null;
    }

    /// <summary>
    /// The camera's objects that hold the module's rows or vectors and either touch the changed area, or lie at least
    /// <see cref="MaskCover.SkipShare"/> under the masks at the best frame. Read row by row, so a long history's box paths are never all
    /// in memory.
    /// </summary>
    private List<string> Objects(string cameraId, IReadOnlyList<IReadOnlyList<ZonePoint>> masks, IReadOnlyList<IReadOnlyList<ZonePoint>> changed,
        PictureSizes? sizes)
    {
        var masked = new List<string>();
        if (masks.Count == 0 && changed.Count == 0)
        {
            return masked;
        }

        using SqliteConnection connection = _logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT o.id, o.start_ms, o.best_frame_at_ms, o.box_path FROM objects o INDEXED BY objects_by_camera
            WHERE o.camera_id = $camera
              AND (EXISTS (SELECT 1 FROM embeddings e WHERE e.owner_kind = 'object' AND e.owner_id = o.id AND e.module = $module)
                OR EXISTS (SELECT 1 FROM enrichments n WHERE n.object_id = o.id AND n.module = $module));
            """;
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$module", _objects.ModuleId);
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            long start = reader.GetInt64(1);
            DateTimeOffset? best = reader.IsDBNull(2) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2));
            byte[]? path = reader.IsDBNull(3) ? null : (byte[])reader.GetValue(3);
            if (MaskCover.Touches(path, changed, sizes) || MaskCover.Masked(path, DateTimeOffset.FromUnixTimeMilliseconds(start), best, masks))
            {
                masked.Add(reader.GetString(0));
            }
        }

        return masked;
    }

    private void DropFromIndex(string ownerKind, IReadOnlyCollection<string> ids)
    {
        try
        {
            Index?.Remove(ownerKind, ids);
        }
#pragma warning disable CA1031 // The rows are gone: the index's failure is logged and the index catches up when it is next built.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.VectorIndexNotRefreshed(_logger, error.GetType().Name);
        }
    }
}
