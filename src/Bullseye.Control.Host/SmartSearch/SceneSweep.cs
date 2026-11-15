using System.Text.Json;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// What one sweep deleted: the scenes' ids and the owners (objects) of the image vectors, so the index can drop them (D12), and how
/// many object-vector index rows it read to find them.
/// </summary>
public sealed record SceneSweepResult(IReadOnlyList<string> Scenes, IReadOnlyList<string> ObjectOwners, int ObjectVectorRowsRead);

/// <summary>
/// Every <see cref="Every"/> (the best frames' sweep's cadence: both follow the footage), deletes smart search's derived rows that
/// outlived what they describe (1g D10):
/// <list type="bullet">
/// <item>a scene, with its vector, whose end is before its camera's oldest footage (the main stream's, which a tier-2 job reads; the
/// sub stream's when the main has none). A camera with no footage at all, and one the media core does not answer for, keep theirs:
/// not knowing is not a reason to delete;</item>
/// <item>with the module's <c>vector_days</c> setting above 0 on a camera, its scenes that ended longer ago, and the image vectors of its
/// objects made longer ago (an object vector's <c>created_ms</c> is its crop's moment, D3). The attributes stay: they go with their
/// objects in the events purge.</item>
/// </list>
/// <para>
/// The object vectors are found through <c>embeddings_by_module_time</c> and <c>objects_by_camera</c> alone, so a row that stays is
/// never fetched. Each pass (a camera with its own layer, or the box's value for every other camera) reads only the window between the
/// cutoff it last finished at and its cutoff now, so a sweep reads only what aged since the last one. The windows start over after a
/// start and every <see cref="EventLogPurge.Every"/> (a vector written later with an older moment, by a re-index, is then reached), and
/// the box's when the cameras with their own layer change. Deletes go in batches of <see cref="Batch"/>, one write each.
/// </para>
/// Only cameras that have scenes are asked for their footage, so with the module off and nothing stored the sweep costs one empty read.
/// A failure on one camera is logged and the next sweep tries again.
/// </summary>
public sealed class SceneSweep(SceneStore scenes, LogDatabase logs, SettingsStore settings, IMediaCore media, TimeProvider time, ILoggerFactory loggers)
    : BackgroundService
{
    /// <summary>How often the sweep runs: the best frames' cadence, which follows the footage too.</summary>
    public static readonly TimeSpan Every = BestFrameSweep.Every;

    /// <summary>The most vector rows read in one write transaction, so ingest never waits long.</summary>
    public const int Batch = 1000;

    private const string BoxPass = "";

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.AiCategory);

    /// <summary>Per pass (a camera id, or <see cref="BoxPass"/>), the cutoff in ms up to which its window has been read.</summary>
    private readonly Dictionary<string, long> _sweptTo = new(StringComparer.Ordinal);
    private string _ownCameras = string.Empty;
    private DateTimeOffset _windowsSince = DateTimeOffset.MinValue;

    /// <summary>The vector index told what each sweep deleted (D12); none when null.</summary>
    public VectorSearch? Index { get; init; }

    /// <summary>The clock the sweeps are paced by: the wall clock, so a test that counts the injected clock's timers is not thrown by it.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, Pace);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                SceneSweepResult swept = await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
                try
                {
                    Index?.Swept(swept);
                }
                catch (SqliteException error)
                {
                    // The index reads the swept objects' remaining vectors again; failing that, it is rebuilt at the next start.
                    ControlLog.ScenesNotSwept(_logger, "-", error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One sweep. No camera's failure ends it, nor the service. Not to be run twice at once.</summary>
    public async Task<SceneSweepResult> SweepOnceAsync(CancellationToken cancellation)
    {
        var gone = new List<string>();
        var owners = new List<string>();
        int read = 0;
        StoredSettings snapshot;
        IReadOnlyList<string> cameras;
        try
        {
            snapshot = settings.Snapshot();
            cameras = scenes.Cameras();
        }
        catch (SqliteException error)
        {
            ControlLog.ScenesNotSwept(_logger, "-", error.GetType().Name);
            return new SceneSweepResult(gone, owners, read);
        }

        DateTimeOffset now = time.GetUtcNow();
        foreach (string camera in cameras)
        {
            try
            {
                await SweepScenesAsync(camera, snapshot, now, gone, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // see the comment below
            catch (Exception error)
#pragma warning restore CA1031
            {
                // The sweep runs on a timer with no caller to tell: whatever one camera throws (the database, the media core) is logged
                // and the next camera, and the next sweep, go on.
                ControlLog.ScenesNotSwept(_logger, camera, error.GetType().Name);
            }
        }

        try
        {
            read = SweepObjectVectors(snapshot, now, owners);
        }
#pragma warning disable CA1031 // as above: no caller to tell
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.ScenesNotSwept(_logger, "-", error.GetType().Name);
        }

        return new SceneSweepResult(gone, [.. owners.Distinct(StringComparer.Ordinal)], read);
    }

    private async Task SweepScenesAsync(string camera, StoredSettings snapshot, DateTimeOffset now, List<string> gone, CancellationToken cancellation)
    {
        DateTimeOffset? footage = await OldestFootageAsync(camera, cancellation).ConfigureAwait(false);
        int days = snapshot.Resolve(camera).Settings.SmartSearchVectorDays;
        DateTimeOffset? byDays = days > 0 ? now - TimeSpan.FromDays(days) : null;
        DateTimeOffset? before = (footage, byDays) switch
        {
            ({ } a, { } b) => a > b ? a : b,
            ({ } a, null) => a,
            (null, { } b) => b,
            _ => null,
        };
        if (before is { } cutoff)
        {
            gone.AddRange(scenes.DeleteEndedBefore(camera, cutoff));
        }
    }

    /// <summary>The start of the camera's oldest footage, the main stream's or else the sub's; null when there is none or no answer.</summary>
    private async Task<DateTimeOffset?> OldestFootageAsync(string camera, CancellationToken cancellation)
    {
        Wire.ExtentReply extent;
        try
        {
            extent = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = camera }, cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
        {
            return null;
        }

        Wire.StreamExtent? footage = extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Main && stream.Range is not null)
            ?? extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Sub && stream.Range is not null);
        return footage is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(footage.Range.StartUnixMs);
    }

    /// <summary>
    /// The image vectors of objects past the module's <c>vector_days</c> setting: per camera with a layer of its own, then on every other camera by
    /// the box's value, each over its window. Adds the owners deleted; returns how many index rows were read.
    /// </summary>
    private int SweepObjectVectors(StoredSettings snapshot, DateTimeOffset now, List<string> owners)
    {
        string[] own = [.. snapshot.Cameras.Keys.Order(StringComparer.Ordinal)];
        string ownJson = JsonSerializer.Serialize(own);
        // A clock set back (after a step forward) would leave every window in the future: they start over then too.
        if (now < _windowsSince || now - _windowsSince >= EventLogPurge.Every)
        {
            _sweptTo.Clear();
            _windowsSince = now;
        }

        if (ownJson != _ownCameras)
        {
            _sweptTo.Remove(BoxPass);
            _ownCameras = ownJson;
        }

        int read = 0;
        foreach (string camera in own)
        {
            int days = snapshot.Resolve(camera).Settings.SmartSearchVectorDays;
            if (days > 0)
            {
                read += SweepWindow(camera, (now - TimeSpan.FromDays(days)).ToUnixTimeMilliseconds(), camera, null, owners);
            }
        }

        int global = snapshot.ResolveGlobal().Settings.SmartSearchVectorDays;
        if (global > 0)
        {
            read += SweepWindow(BoxPass, (now - TimeSpan.FromDays(global)).ToUnixTimeMilliseconds(), null, ownJson, owners);
        }

        return read;
    }

    /// <summary>
    /// One pass: from the cutoff it last finished at to <paramref name="cutoff"/>, in batches; deletes the rows of
    /// <paramref name="camera"/>, or of every camera but those in <paramref name="except"/> (a JSON array).
    /// </summary>
    private int SweepWindow(string pass, long cutoff, string? camera, string? except, List<string> owners)
    {
        long from = _sweptTo.GetValueOrDefault(pass, long.MinValue);
        if (from >= cutoff)
        {
            return 0;
        }

        int read = 0;
        (long Created, string Owner, long Row)? after = null;
        while (true)
        {
            // The batch's owners are kept only once its write has committed: a rolled-back batch deleted nothing.
            var deleted = new List<string>();
            (int rows, (long, string, long)? last) = logs.Write((connection, transaction) =>
            {
                deleted.Clear();
                var matched = new List<long>();
                int count = 0;
                (long, string, long)? end = null;
                using (SqliteCommand select = connection.CreateCommand())
                {
                    select.Transaction = transaction;
                    select.CommandText = ObjectVectorCandidates(camera is not null, after is not null);
                    select.Parameters.AddWithValue("$module", scenes.Module);
                    select.Parameters.AddWithValue("$kind", SceneStore.VectorKind);
                    select.Parameters.AddWithValue("$from", from);
                    select.Parameters.AddWithValue("$to", cutoff);
                    select.Parameters.AddWithValue("$batch", Batch);
                    select.Parameters.AddWithValue("$camera", (object?)camera ?? DBNull.Value);
                    select.Parameters.AddWithValue("$except", (object?)except ?? "[]");
                    select.Parameters.AddWithValue("$c", after?.Created ?? 0L);
                    select.Parameters.AddWithValue("$o", after?.Owner ?? string.Empty);
                    select.Parameters.AddWithValue("$r", after?.Row ?? 0L);
                    using SqliteDataReader reader = select.ExecuteReader();
                    while (reader.Read())
                    {
                        count++;
                        end = (reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2));
                        if (reader.GetInt64(3) == 1)
                        {
                            matched.Add(reader.GetInt64(2));
                        }
                    }
                }

                foreach (long[] chunk in matched.Chunk(100))
                {
                    using SqliteCommand delete = connection.CreateCommand();
                    delete.Transaction = transaction;
                    string names = string.Join(", ", chunk.Select((_, n) => "$r" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
#pragma warning disable CA2100 // Only parameter names are put into the statement.
                    delete.CommandText = $"DELETE FROM embeddings WHERE rowid IN ({names}) RETURNING owner_id;";
#pragma warning restore CA2100
                    for (int n = 0; n < chunk.Length; n++)
                    {
                        delete.Parameters.AddWithValue("$r" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), chunk[n]);
                    }

                    using SqliteDataReader reader = delete.ExecuteReader();
                    while (reader.Read())
                    {
                        deleted.Add(reader.GetString(0));
                    }
                }

                return (count, end);
            });
            owners.AddRange(deleted);
            read += rows;
            if (rows < Batch || last is null)
            {
                break;
            }

            after = last;
        }

        _sweptTo[pass] = cutoff;
        return read;
    }

    /// <summary>
    /// The candidates of one batch in <c>embeddings_by_module_time</c>'s order (created, owner, rowid), each with whether it is to go:
    /// its object on the camera (through <c>objects_by_camera</c>), or on none of the cameras with their own layer.
    /// </summary>
    internal static string ObjectVectorCandidates(bool oneCamera, bool resume)
    {
        string go = oneCamera
            ? "EXISTS (SELECT 1 FROM objects o INDEXED BY objects_by_camera WHERE o.camera_id = $camera AND o.id = e.owner_id)"
            : "NOT EXISTS (SELECT 1 FROM json_each($except) j, objects o INDEXED BY objects_by_camera WHERE o.camera_id = j.value AND o.id = e.owner_id)";
        string after = resume ? " AND (e.created_ms, e.owner_id, e.rowid) > ($c, $o, $r)" : string.Empty;
        return $"""
            SELECT e.created_ms, e.owner_id, e.rowid, {go} FROM embeddings e INDEXED BY embeddings_by_module_time
            WHERE e.module = $module AND e.owner_kind = 'object' AND e.kind = $kind AND e.created_ms >= $from AND e.created_ms < $to{after}
            ORDER BY e.created_ms, e.owner_id, e.rowid LIMIT $batch;
            """;
    }
}
