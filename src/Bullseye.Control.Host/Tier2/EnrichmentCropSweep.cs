using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// Every <see cref="Every"/>, deletes the crop files no row names (1f D12): a crash between a delete's commit and its file delete, or
/// between a file's write and its row. A file counts as named while <c>logs.enrichments.crop_ref</c> or
/// <c>control.faces_samples.crop_ref</c> holds its ref; a file written within <see cref="Grace"/> is left alone, its row may be on its
/// way. Then each capped module is held under its cap. Crops of rows follow their objects in the events purge (Q5), so this only
/// tidies what a crash left. Beside it, the static places no longer used are forgotten (<see cref="Places"/>); no crop or read goes with them.
/// </summary>
public sealed class EnrichmentCropSweep(EnrichmentCropStore crops, LogDatabase logs, ControlDatabase control, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>How often the sweep runs, a constant like the best frames' sweep.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>How old a file must be before the sweep may take it: far longer than a write and its row's commit.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.AiCategory);

    /// <summary>The clock the sweeps are paced by: the wall clock, so a test that counts the injected clock's timers is not thrown by it.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    /// <summary>The modules' static places, aged out at every sweep (<see cref="StaticPlaceStore.AgeOut"/>); null: none are kept.</summary>
    public StaticPlaceStore? Places { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, Pace);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                SweepOnce();
                AgePlaces();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One sweep; returns how many files no row named, and half-written files, were deleted. A database that cannot be read ends the sweep with nothing deleted.</summary>
    public int SweepOnce()
    {
        int deleted = 0;
        try
        {
            // The files first, then the rows: a row committed after the listing only keeps a file that was named anyway.
            IReadOnlyList<string> files = crops.WrittenBefore(time.GetUtcNow() - Grace);
            if (files.Count > 0)
            {
                HashSet<string> named = Named();
                string[] orphans = [.. files.Where(file => !named.Contains(file))];
                crops.Delete(orphans);
                deleted = orphans.Length;
            }

            // A write cut off half way (a crash between its write and its move) is never a crop.
            deleted += crops.DeletePartialsBefore(time.GetUtcNow() - Grace);
            crops.KeepUnderCap();
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            ControlLog.CropsNotSwept(_logger, error.GetType().Name);
        }

        return deleted;
    }

    /// <summary>Forgets the static places no longer used; how many went. A database that cannot be written forgets none this hour.</summary>
    public int AgePlaces()
    {
        try
        {
            return Places?.AgeOut(time.GetUtcNow()) ?? 0;
        }
        catch (SqliteException error)
        {
            ControlLog.StaticPlacesNotAged(_logger, error.GetType().Name);
            return 0;
        }
    }

    private HashSet<string> Named()
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        using (SqliteConnection connection = logs.Connect())
        {
            Collect(connection, "SELECT crop_ref FROM enrichments WHERE crop_ref IS NOT NULL;", named);
        }

        using (SqliteConnection connection = control.Connect())
        {
            Collect(connection, "SELECT crop_ref FROM faces_samples;", named);
        }

        return named;
    }

    private static void Collect(SqliteConnection connection, string query, HashSet<string> into)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = query;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
            {
                into.Add(reader.GetString(0));
            }
        }
    }
}
