using System.Text.Json;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// Every <see cref="Every"/> (the best frames' sweep's cadence: both follow the footage), deletes smart search's derived rows that
/// outlived what they describe (1g D10):
/// <list type="bullet">
/// <item>a scene, with its vector, whose end is before its camera's oldest footage (the main stream's, which a tier-2 job reads; the
/// sub stream's when the main has none). A camera with no footage at all, and one the media core does not answer for, keep theirs:
/// not knowing is not a reason to delete;</item>
/// <item>with <c>smart_search.vector_days</c> above 0 on a camera, its scenes that ended longer ago, and the image vectors of its
/// objects made longer ago (an object vector's <c>created_ms</c> is its crop's moment, D3). The attributes stay: they go with their
/// objects in the events purge.</item>
/// </list>
/// Only cameras that have scenes are asked for their footage, so with the module off and nothing stored the sweep costs one empty read
/// per setting layer. A failure on one camera is logged and the next sweep tries again. After a vector is deleted the log is emptied,
/// so no freed page keeps it.
/// </summary>
public sealed class SceneSweep(SceneStore scenes, LogDatabase logs, SettingsStore settings, IMediaCore media, TimeProvider time, ILoggerFactory loggers)
    : BackgroundService
{
    /// <summary>How often the sweep runs: the best frames' cadence, which follows the footage too.</summary>
    public static readonly TimeSpan Every = BestFrameSweep.Every;

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.AiCategory);

    /// <summary>The clock the sweeps are paced by: the wall clock, so a test that counts the injected clock's timers is not thrown by it.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, Pace);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One sweep; returns the ids of the scenes it deleted. No camera's failure ends it, nor the service.</summary>
    public async Task<IReadOnlyList<string>> SweepOnceAsync(CancellationToken cancellation)
    {
        var gone = new List<string>();
        int vectors = 0;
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
            return gone;
        }

        DateTimeOffset now = time.GetUtcNow();
        foreach (string camera in cameras)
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
            if (before is not { } cutoff)
            {
                continue;
            }

            try
            {
                gone.AddRange(scenes.DeleteEndedBefore(camera, cutoff));
            }
            catch (SqliteException error)
            {
                ControlLog.ScenesNotSwept(_logger, camera, error.GetType().Name);
            }
        }

        try
        {
            vectors = SweepObjectVectors(snapshot, now);
        }
        catch (SqliteException error)
        {
            ControlLog.ScenesNotSwept(_logger, "-", error.GetType().Name);
        }

        if (gone.Count + vectors > 0)
        {
            WalCheckpoint.Truncate(logs.Connect);
        }

        return gone;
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
    /// The image vectors of objects past <c>smart_search.vector_days</c>: per camera with a layer of its own, then on every other camera by
    /// the box's value. Through <c>embeddings_by_kind</c>, so only the old rows are read. Returns how many went.
    /// </summary>
    private int SweepObjectVectors(StoredSettings snapshot, DateTimeOffset now)
    {
        string[] own = [.. snapshot.Cameras.Keys];
        int deleted = 0;
        foreach (string camera in own)
        {
            int days = snapshot.Resolve(camera).Settings.SmartSearchVectorDays;
            if (days > 0)
            {
                deleted += DeleteObjectVectors(now - TimeSpan.FromDays(days), camera, null);
            }
        }

        int global = snapshot.ResolveGlobal().Settings.SmartSearchVectorDays;
        if (global > 0)
        {
            deleted += DeleteObjectVectors(now - TimeSpan.FromDays(global), null, JsonSerializer.Serialize(own));
        }

        return deleted;
    }

    /// <summary>Smart search's object image vectors made before <paramref name="before"/>, on one camera, or on every camera but <paramref name="except"/> (a JSON array).</summary>
    private int DeleteObjectVectors(DateTimeOffset before, string? camera, string? except) => logs.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM embeddings WHERE kind = $kind AND created_ms < $before AND owner_kind = 'object' AND module = $module
            AND EXISTS (SELECT 1 FROM objects o WHERE o.id = embeddings.owner_id
                AND ($camera IS NULL OR o.camera_id = $camera)
                AND ($except IS NULL OR o.camera_id NOT IN (SELECT value FROM json_each($except))));
            """;
        command.Parameters.AddWithValue("$kind", SceneStore.VectorKind);
        command.Parameters.AddWithValue("$module", SceneStore.Module);
        command.Parameters.AddWithValue("$before", before.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$camera", (object?)camera ?? DBNull.Value);
        command.Parameters.AddWithValue("$except", (object?)except ?? DBNull.Value);
        return command.ExecuteNonQuery();
    });
}
