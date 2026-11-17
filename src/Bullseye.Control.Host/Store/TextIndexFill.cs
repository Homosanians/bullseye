using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Puts the reads there already were into the trigram index of read keys (log migration 22) after the box is open, a
/// batch per transaction, so a box with a million reads starts at once and the reads keep being written meanwhile (their triggers index a
/// new read; a read already in the index is passed over). Until it is done, <see cref="TextReadStore.Search"/> answers null and a search
/// uses the search key alone. It logs the count before and the count and time after, and marks the index full in <c>meta</c>. A failure
/// (the database busy too long, a full disk) is logged and tried again later, half a minute first and twice as long each time up to an
/// hour; it never stops the host.
/// </summary>
public sealed partial class TextIndexFill(LogDatabase database, TextReadStore reads, ILogger<TextIndexFill> logger) : BackgroundService
{
    /// <summary>The reads read per transaction: small enough that a read waiting to be written waits a moment, not the fill.</summary>
    public const int Batch = 5_000;

    /// <summary>The first wait after a failed fill; each next one is twice as long, up to <see cref="LongestWait"/>.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(30);

    /// <summary>The longest wait between two tries.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Run(() => RunAsync(Fill, (wait, cancellation) => Task.Delay(wait, cancellation), stoppingToken), stoppingToken);

    /// <summary>
    /// Fills the index until it is full, trying again after a failure (<paramref name="wait"/> between tries); returns when it is full or
    /// when stopped. Nothing it meets escapes it.
    /// </summary>
    internal async Task RunAsync(Func<CancellationToken, int> fill, Func<TimeSpan, CancellationToken, Task> wait, CancellationToken cancellation)
    {
        TimeSpan next = FirstWait;
        while (!cancellation.IsCancellationRequested)
        {
            try
            {
                if (!reads.IndexReady())
                {
                    fill(cancellation);
                }

                return;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (!cancellation.IsCancellationRequested)
            {
                FillFailed(logger, error, next.TotalSeconds);
            }

            try
            {
                await wait(next, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            next = next * 2 > LongestWait ? LongestWait : next * 2;
        }
    }

    /// <summary>Fills the index to the end; returns how many reads it put in.</summary>
    public int Fill(CancellationToken cancellation)
    {
        long count = Count();
        Filling(logger, count);
        var watch = Stopwatch.StartNew();
        int added = 0;
        string last = string.Empty;
        while (!cancellation.IsCancellationRequested)
        {
            (int put, string? next) = FillBatch(last);
            added += put;
            if (next is null)
            {
                MarkFull();
                double seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
                Filled(logger, added, seconds);
                return added;
            }

            last = next;
        }

        return added;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Filling the read text index with {Count} reads.")]
    private static partial void Filling(ILogger logger, long count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filled the read text index with {Count} reads in {Seconds} s.")]
    private static partial void Filled(ILogger logger, int count, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Filling the read text index failed; trying again in {Seconds} s. Searches use the search key alone until then.")]
    private static partial void FillFailed(ILogger logger, Exception error, double seconds);

    private long Count()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM enrichments WHERE search_key IS NOT NULL AND CASE WHEN json_valid(value) THEN json_extract(value, '$.text') END IS NOT NULL;";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>One batch of reads after <paramref name="after"/> (by id): those not in the index go in. The next id to go on from, null at the end.</summary>
    private (int Put, string? Next) FillBatch(string after)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteTransaction transaction = connection.BeginTransaction();
        var batch = new List<(string Id, string Key)>();
        string? last = null;
        int scanned = 0;
        using (SqliteCommand select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT n.id, n.search_key, CASE WHEN json_valid(n.value) THEN json_extract(n.value, '$.text') END IS NOT NULL
                       AND NOT EXISTS (SELECT 1 FROM enrichment_text_rows r WHERE r.id = n.id)
                FROM enrichments n WHERE n.id > $after ORDER BY n.id LIMIT $batch;
                """;
            select.Parameters.AddWithValue("$after", after);
            select.Parameters.AddWithValue("$batch", Batch);
            using SqliteDataReader reader = select.ExecuteReader();
            while (reader.Read())
            {
                scanned++;
                last = reader.GetString(0);
                if (!reader.IsDBNull(1) && reader.GetInt64(2) == 1)
                {
                    batch.Add((last, reader.GetString(1)));
                }
            }
        }

        using (SqliteCommand row = connection.CreateCommand())
        using (SqliteCommand text = connection.CreateCommand())
        {
            row.Transaction = transaction;
            row.CommandText = "INSERT INTO enrichment_text_rows (id) VALUES ($id) RETURNING row;";
            SqliteParameter id = row.Parameters.Add("$id", SqliteType.Text);
            text.Transaction = transaction;
            text.CommandText = "INSERT INTO enrichment_texts (rowid, key) VALUES ($row, $key);";
            SqliteParameter rowId = text.Parameters.Add("$row", SqliteType.Integer);
            SqliteParameter key = text.Parameters.Add("$key", SqliteType.Text);
            foreach ((string readId, string readKey) in batch)
            {
                id.Value = readId;
                rowId.Value = (long)row.ExecuteScalar()!;
                key.Value = readKey;
                text.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return (batch.Count, scanned < Batch ? null : last);
    }

    private void MarkFull()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"INSERT INTO meta (key, value) VALUES ('{TextReadStore.FilledKey}', '1') ON CONFLICT (key) DO UPDATE SET value = excluded.value;";
        command.ExecuteNonQuery();
    }
}
