using System.Collections.Concurrent;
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
/// <item>The camera's scenes made with other masks (their <c>mask_revision</c>) go with their vectors: a mask drawn, changed or removed
/// alike, since a scene is one vector of the whole frame.</item>
/// <item>The camera's objects that may hold what the change hides or reveals lose the module's vectors and attribute rows, and their
/// appearance event is emptied (<see cref="AppearanceIngest.Clear"/>): those with any box of their path overlapping the changed area at
/// all (<see cref="MaskCover.Touches"/>), and those whose box at the best frame lies at least <see cref="MaskCover.SkipShare"/> under
/// the masks now. The others keep theirs. <b>The changed area</b> is the masks added, moved or removed since the last change this
/// service handled for the camera (it keeps the masks it last saw); with none kept (after a start), every mask the camera has now.</item>
/// <item>The vector index drops what went.</item>
/// <item>When something went or the area changed, and the module is on for the camera, one re-index run is queued over the camera's
/// tracks of ours (<see cref="ReindexJobs.Start"/>, as the system, from the earliest held to now): the footage still held is read again
/// with the masks as they are now, so what a removed or shrunk mask hid is read for the first time, and what a new one half covers is
/// skipped by the worker and stays empty; what is gone is counted there. The run of the camera's previous change, if still going, is
/// cancelled first. Nothing comes back by itself, only through that run.</item>
/// </list>
/// The change is taken on the thread that saved the zones and handled on this service's own, one camera at a time. A zone save that
/// leaves the masks as they were (the same revision as last handled) does nothing. An answer still on its way, made with the old
/// masks, is let go by the ingest itself (<see cref="AppearanceIngest.MaskRevision"/>). A failure is logged, and the camera is handled
/// again at its next change.
/// </summary>
public sealed class MaskChangeHandler : BackgroundService
{
    private const string SceneOwner = "scene";

    private readonly AppearanceIngest _objects;
    private readonly LogDatabase _logs;
    private readonly Func<string, PrivacyMaskSet> _masks;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<string> _changed = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<string, string> _handled = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _runs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<IReadOnlyList<ZonePoint>>> _seen = new(StringComparer.Ordinal);

    /// <param name="objects">The module's ingest: it clears an object's rows and its event.</param>
    /// <param name="masks">A camera's privacy masks as they are now, with their revision.</param>
    public MaskChangeHandler(AppearanceIngest objects, LogDatabase logs, Func<string, PrivacyMaskSet> masks, TimeProvider time, ILoggerFactory loggers)
    {
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _logs = logs ?? throw new ArgumentNullException(nameof(logs));
        _masks = masks ?? throw new ArgumentNullException(nameof(masks));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>The module's scenes; without them, only objects are looked at.</summary>
    public SceneStore? Scenes { get; init; }

    /// <summary>The module's vector index, which drops what went; none when null.</summary>
    public VectorSearch? Index { get; init; }

    /// <summary>Where the re-index run is queued; without it, none is.</summary>
    public ReindexJobs? Reindex { get; init; }

    /// <summary>Whether the module is on for a camera. Without it, on: a run is queued wherever something went.</summary>
    public Func<string, bool>? ModuleOn { get; init; }

    /// <summary>Takes note of a camera whose zones changed; never blocks and never throws (called on the saving thread).</summary>
    public void Changed(string cameraId)
    {
        if (cameraId is not null)
        {
            _changed.Writer.TryWrite(cameraId);
        }
    }

    /// <summary>Handles every camera noted so far, each once; returns how many it handled.</summary>
    public int ProcessPending()
    {
        var cameras = new List<string>();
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
            catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
            {
                ControlLog.MaskChangeNotHandled(_logger, camera, error.GetType().Name);
            }
        }

        return cameras.Count;
    }

    /// <summary>Removes what the module made on the camera under its masks as they are now, and queues the re-index (see the type's summary).</summary>
    public MaskChange Handle(string cameraId)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        PrivacyMaskSet set = _masks(cameraId);
        if (_handled.TryGetValue(cameraId, out string? handled) && handled == set.Revision)
        {
            return MaskChange.None(cameraId);
        }

        IReadOnlyList<Scene> scenes = Scenes?.DeleteOtherMasks(cameraId, set.Revision) ?? [];
        if (scenes.Count > 0)
        {
            DropFromIndex(SceneOwner, [.. scenes.Select(scene => scene.Id)]);
        }

        IReadOnlyList<IReadOnlyList<ZonePoint>> changed = _seen.TryGetValue(cameraId, out var before) ? ChangedArea(before, set.Masks) : set.Masks;
        List<string> masked = Objects(cameraId, set.Masks, changed);
        List<string> cleared = [.. masked.Where(_objects.Clear)];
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
            // which reaches back as far as it did.
            DateTimeOffset from = first;
            if (_runs.TryGetValue(cameraId, out string? last) && reindex.Cancel(last) is { State: ReindexJobs.Cancelled } given && given.From < from)
            {
                from = given.From;
            }

            run = reindex.Start(cameraId, _objects.ModuleId, from, now, new GrantRequester(null, null, null));
            _runs[cameraId] = run.Id;
        }

        _handled[cameraId] = set.Revision;
        _seen[cameraId] = set.Masks;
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
            while (await _changed.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                ProcessPending();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>The masks in one set and not the other, either way: those added, moved (both forms) or removed.</summary>
    internal static IReadOnlyList<IReadOnlyList<ZonePoint>> ChangedArea(IReadOnlyList<IReadOnlyList<ZonePoint>> before, IReadOnlyList<IReadOnlyList<ZonePoint>> now) =>
        [.. now.Where(mask => !before.Any(mask.SequenceEqual)), .. before.Where(mask => !now.Any(mask.SequenceEqual))];

    /// <summary>The start of the camera's earliest track of ours still held (rows or none): the re-index reads from there.</summary>
    private DateTimeOffset? EarliestTrack(string cameraId)
    {
        using SqliteConnection connection = _logs.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT min(start_ms) FROM objects WHERE camera_id = $camera AND source = $source;";
        command.Parameters.AddWithValue("$camera", cameraId);
        command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
        return command.ExecuteScalar() is long first ? DateTimeOffset.FromUnixTimeMilliseconds(first) : null;
    }

    /// <summary>
    /// The camera's objects that hold the module's rows or vectors and either touch the changed area with any box, or lie at least
    /// <see cref="MaskCover.SkipShare"/> under the masks at the best frame. Read row by row, so a long history's box paths are never all
    /// in memory.
    /// </summary>
    private List<string> Objects(string cameraId, IReadOnlyList<IReadOnlyList<ZonePoint>> masks, IReadOnlyList<IReadOnlyList<ZonePoint>> changed)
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
            if (MaskCover.Touches(path, changed) || MaskCover.Masked(path, DateTimeOffset.FromUnixTimeMilliseconds(start), best, masks))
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
