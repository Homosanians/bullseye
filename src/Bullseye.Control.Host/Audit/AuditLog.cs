using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Audit;

/// <summary>
/// The batched audit writer (decision D18). <see cref="Write"/> puts an entry on a queue of
/// <see cref="QueueLength"/> and returns: it never waits for the disk, never blocks and never throws. One writer task
/// takes the queue's entries and writes them in one transaction every <see cref="BatchInterval"/>, or as soon as
/// <see cref="MaxBatch"/> wait. A full queue drops the new entry, counts it and says so in the log.
/// Entries with the same fold key within their window become one row whose count grows (<see cref="AuditStore"/>).
/// At stop the queue is flushed, as far as the host's stop allows. Once a day it removes rows older than
/// <c>logs.audit_days</c> (read from the resolved settings at each run, so a change applies without a restart)
/// and rows beyond <see cref="RowCap"/>.
/// </summary>
public sealed class AuditLog : IAuditLog, IHostedService, IDisposable
{
    /// <summary>How many entries wait at most.</summary>
    public const int QueueLength = 10_000;

    /// <summary>How long a batch collects entries, from the first.</summary>
    public static readonly TimeSpan BatchInterval = TimeSpan.FromSeconds(2);

    /// <summary>The most entries in one transaction.</summary>
    public const int MaxBatch = 200;

    /// <summary>The most rows the audit log keeps, whatever <c>logs.audit_days</c> says.</summary>
    public const int RowCap = 2_000_000;

    /// <summary>The longest description, with the cut mark.</summary>
    public const int MaxDescription = 300;

    /// <summary>The longest target, with the cut mark.</summary>
    public const int MaxTarget = 200;

    private const int MaxName = 120;
    private const int MaxId = 80;
    private const int MaxAddress = 64;
    private const string Cut = "…";
    private const int LogEveryDrops = 1000;

    private static readonly TimeSpan FirstPurgeAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PurgeEvery = TimeSpan.FromDays(1);

    private readonly AuditStore _store;
    private readonly SettingsStore _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<AuditEntry> _queue = Channel.CreateBounded<AuditEntry>(new BoundedChannelOptions(QueueLength)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false,
    });

    private readonly Counter<long> _written;
    private readonly Counter<long> _droppedCounter;
    private Task _writer = Task.CompletedTask;
    private ITimer? _purgeTimer;
    private long _dropped;
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    public AuditLog(AuditStore store, SettingsStore settings, TimeProvider time, ILoggerFactory loggers, Meter meter)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(meter);
        _store = store;
        _settings = settings;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        _written = meter.CreateCounter<long>("bullseye.control.audit.written", "{entry}", "Audit entries written to the log.");
        _droppedCounter = meter.CreateCounter<long>("bullseye.control.audit.dropped", "{entry}", "Audit entries dropped because the queue was full.");
        meter.CreateObservableGauge("bullseye.control.audit.queued", () => (long)_queue.Reader.Count, "{entry}", "Audit entries waiting to be written.");
    }

    /// <summary>How many entries were dropped because the queue was full.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public void Write(AuditEntry entry)
    {
        if (entry is null)
        {
            return;
        }

        try
        {
            AuditEntry bounded = Bound(entry) with { At = entry.At ?? _time.GetUtcNow() };
            if (_queue.Writer.TryWrite(bounded))
            {
                return;
            }
        }
#pragma warning disable CA1031 // The caller's work is never the audit's to stop.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Counted as dropped below.
        }

        long dropped = Interlocked.Increment(ref _dropped);
        _droppedCounter.Add(1);
        if (dropped % LogEveryDrops == 1)
        {
            ControlLog.AuditDropped(_logger, dropped, QueueLength);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _writer = Task.Run(RunAsync, CancellationToken.None);
        _purgeTimer = _time.CreateTimer(_ => PurgeNow(), null, FirstPurgeAfter, PurgeEvery);
        return Task.CompletedTask;
    }

    /// <summary>Stops taking entries, writes what waits, and ends. Gives up when the host's stop does.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _purgeTimer?.Dispose();
        _queue.Writer.TryComplete();
        try
        {
            await _writer.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The host's time is up: what is still queued is lost.
        }
    }

    public void Dispose() => _purgeTimer?.Dispose();

    /// <summary>The purge a day's timer runs; public for a test to run without waiting a day.</summary>
    internal void PurgeNow()
    {
        try
        {
            int days = _settings.Snapshot().ResolveGlobal().Settings.LogsAuditDays;
            int removed = _store.Purge(_time.GetUtcNow() - TimeSpan.FromDays(days), RowCap);
            ControlLog.LogPurged(_logger, "audit", removed, days, RowCap);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.LogPurgeFailed(_logger, "audit", error.GetType().Name);
        }
    }

    /// <summary>Cuts a text to <paramref name="limit"/> characters, the last of them the cut mark, when it is longer.</summary>
    internal static string Limit(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        int keep = limit - Cut.Length;

        // Not between the halves of a character outside the basic plane.
        if (char.IsHighSurrogate(text[keep - 1]))
        {
            keep--;
        }

        return text[..keep] + Cut;
    }

    private static AuditEntry Bound(AuditEntry entry) => entry with
    {
        Description = Limit(entry.Description, MaxDescription),
        Target = entry.Target is null ? null : Limit(entry.Target, MaxTarget),
        ActorName = entry.ActorName is null ? null : Limit(entry.ActorName, MaxName),
        ActorId = entry.ActorId is null ? null : Limit(entry.ActorId, MaxId),
        CameraId = entry.CameraId is null ? null : Limit(entry.CameraId, MaxId),
        SourceAddress = entry.SourceAddress is null ? null : Limit(entry.SourceAddress, MaxAddress),
    };

    private async Task RunAsync()
    {
        ChannelReader<AuditEntry> reader = _queue.Reader;
        List<AuditEntry> batch = new(MaxBatch);
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            batch.Clear();
            using var window = new CancellationTokenSource(BatchInterval, _time);
            while (batch.Count < MaxBatch)
            {
                if (reader.TryRead(out AuditEntry? entry))
                {
                    batch.Add(entry);
                    continue;
                }

                try
                {
                    if (!await reader.WaitToReadAsync(window.Token).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            Flush(batch);
        }
    }

    private void Flush(List<AuditEntry> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        try
        {
            _store.Append(batch, _time.GetUtcNow());
            _written.Add(batch.Count);
        }
#pragma warning disable CA1031 // Whatever goes wrong, the one writer task must live on: a task that ended would leave every later entry unwritten.
        catch (Exception error)
#pragma warning restore CA1031
        {
            // The log is not worth stopping the box for: this batch is lost and the next is tried.
            // Said once for each kind of failure, so a disk that stays broken does not fill the log with the same line.
            if (_reported.Add(error.GetType().Name))
            {
                ControlLog.AuditNotWritten(_logger, batch.Count, error.GetType().Name);
            }
        }
    }
}
