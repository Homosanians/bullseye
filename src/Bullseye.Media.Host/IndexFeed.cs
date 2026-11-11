using System.Diagnostics.Metrics;
using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// What every recorder of a core shares on its way to the index: the index, how its failures are told
/// and counted, and whom to ask for a reconcile. Each recorder gets a sink of its own (<see cref="NewSink"/>).
/// <para>
/// A report the index refuses, or that throws, costs that report and nothing else: the recording has
/// already happened, the files are the truth, and what the index lacks is read back from them. Each
/// cause of failure (busy, full, corrupt, …) is logged at Warning at most once an hour (<see cref="LogEvery"/>, on
/// the core's clock), so a cause that comes back on another day is told again; every failure is counted.
/// </para>
/// </summary>
internal sealed class IndexFeed
{
    /// <summary>The same cause of failure is logged again only after this long.</summary>
    internal static readonly TimeSpan LogEvery = TimeSpan.FromHours(1);

    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly Action? _reconcile;
    private readonly Action? _verify;
    private readonly Action? _doubt;
    private readonly Counter<long>? _faults;
    private readonly Counter<long>? _repaired;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _causesLogged = new(StringComparer.Ordinal);
    private volatile bool _closed;

    /// <param name="index">Where the reports go.</param>
    /// <param name="logger">Where failures are told.</param>
    /// <param name="meter">Where failures are counted; null counts nothing.</param>
    /// <param name="reconcile">Asks for the index to be reconciled with the files: reports were lost. Null: nobody can.</param>
    /// <param name="verify">Asks for the index to be checked: it said it is damaged. Null: nobody can.</param>
    /// <param name="time">The clock that spaces the log lines of one cause; the system's when null.</param>
    /// <param name="doubt">Told of every report the index refused or threw on: the index may lack its row. Null: nobody is.</param>
    public IndexFeed(SegmentIndex index, ILogger logger, Meter? meter = null, Action? reconcile = null, Action? verify = null, TimeProvider? time = null, Action? doubt = null)
    {
        Index = index;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _reconcile = reconcile;
        _verify = verify;
        _doubt = doubt;
        _faults = meter?.CreateCounter<long>("bullseye.index.report_faults", unit: "{report}", description: "Reports of a recorder the segment index refused or threw on, by camera, stream and cause.");
        _repaired = meter?.CreateCounter<long>("bullseye.index.reports_repaired", unit: "{report}", description: "Reports the segment index never got, made good from the ones that followed, by camera, stream and what was missing.");
    }

    public SegmentIndex Index { get; }

    /// <summary>A sink for one recorder: its reports, in its order. Never share one between recorders.</summary>
    public IndexSink NewSink() => new(this);

    /// <summary>From now on every sink ignores what reaches it: the core has stopped waiting, and the index is about to be closed.</summary>
    public void Close() => _closed = true;

    public bool Closed => _closed;

    /// <summary>A report failed: counted, logged when its cause was not logged within <see cref="LogEvery"/>, and for a damaged index a check is asked for.</summary>
    public void Fault(string camera, StreamRole stream, Exception error)
    {
        string cause = CauseOf(error);
        Quietly(() => _doubt?.Invoke());
        Quietly(() =>
        {
            _faults?.Add(1, new("camera", camera), new("stream", Name(stream)), new("cause", cause));
            bool tell;
            long now = _time.GetTimestamp();
            lock (_gate)
            {
                tell = !_causesLogged.TryGetValue(cause, out long last) || _time.GetElapsedTime(last, now) >= LogEvery;
                if (tell)
                {
                    _causesLogged[cause] = now;
                }
            }

            if (tell)
            {
                HostLog.IndexReportFailed(_logger, error, camera, Name(stream), cause);
            }

            if (cause == "corrupt")
            {
                _verify?.Invoke();
            }
        });
    }

    /// <summary>A report the index never got was made good from the ones that followed.</summary>
    public void Repaired(SegmentId id, string missing)
    {
        Quietly(() =>
        {
            _repaired?.Add(1, new("camera", id.CameraId), new("stream", Name(id.Stream)), new("missing", missing));
            HostLog.IndexReportRepaired(_logger, id.CameraId, Name(id.Stream), missing, id.StartUtc);
        });
    }

    public void AskForReconcile() => Quietly(() => _reconcile?.Invoke());

    internal static string Name(StreamRole stream) => stream == StreamRole.Main ? "main" : "sub";

    /// <summary>A word for what went wrong, from a fixed list: it is a tag, so it never carries text from the error.</summary>
    internal static string CauseOf(Exception error) => error switch
    {
        SqliteException sqlite => (sqlite.SqliteErrorCode & 0xFF) switch
        {
            5 or 6 => "busy",
            13 => "full",
            11 or 26 => "corrupt",
            10 => "io",
            3 or 8 or 23 => "refused",
            _ => "sqlite",
        },
        ObjectDisposedException => "closed",
        ArgumentException => "invalid",
        IOException => "io",
        _ => "other",
    };

    /// <summary>Whatever a log sink or a listener throws stays here: telling of a failure must not become one.</summary>
    internal static void Quietly(Action say)
    {
        try
        {
            say();
        }
#pragma warning disable CA1031 // There is nobody to tell that telling failed.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}

/// <summary>
/// The reports of one recorder, fed to the index. Reports are delivered on a pool thread, one at a time and in
/// the order they were made (see <see cref="SegmentEvents"/>); nothing here throws, and nothing waits for more
/// than one call of the index, which waits about a second for a database another program holds.
/// <para>
/// A recorder whose reports pile up can have some left out (<see cref="StreamRecorder.ReportsLost"/>). This sink
/// knows the one segment its recorder has open and makes good what follows from that: a segment opened while
/// another is still open was closed (its last growth is never left out, so its figures are right), and growth of a
/// segment never opened opens it. Whatever else was lost (a drop; a segment that was opened and closed with no
/// fragment) is in the files only, so a reconcile is asked for. A sink belongs to one recorder: two recorders of
/// one stream (a stream restarted in the middle of a segment) have two sinks, and never touch each other's segment.
/// </para>
/// </summary>
internal sealed class IndexSink
{
    private readonly IndexFeed _feed;
    private readonly Lock _gate = new();
    private SegmentId? _open;
    private Func<bool>? _takeReportsLost;

    public IndexSink(IndexFeed feed)
    {
        _feed = feed;
        Events = new SegmentEvents
        {
            Opened = (id, bytes) => Deliver(id.CameraId, id.Stream, () => Opened(id, bytes)),
            Grown = (id, growth) => Deliver(id.CameraId, id.Stream, () => Grown(id, growth)),
            Closed = (id, _) => Deliver(id.CameraId, id.Stream, () => Closed(id)),
            Dropped = drop => Deliver(drop.CameraId, drop.Stream, () => _feed.Index.Dropped(drop)),
        };
    }

    /// <summary>What the recorder is handed.</summary>
    public SegmentEvents Events { get; }

    /// <summary>Gives the sink the recorder's "reports were lost" flag, once the recorder exists; when it is found set, a reconcile is asked for.</summary>
    public void Attach(Func<bool> takeReportsLost) => Volatile.Write(ref _takeReportsLost, takeReportsLost);

    /// <summary>
    /// The recorder has ended and every report it made has been delivered: a segment still open here lost its
    /// close, and is closed with what the index has of it. Called by the core, never during a delivery.
    /// </summary>
    public void Finish()
    {
        SegmentId? open;
        lock (_gate)
        {
            open = _open;
        }

        if (open is { } segment)
        {
            Deliver(segment.CameraId, segment.Stream, () => CloseOpenUnless(null));
        }
        else if (Volatile.Read(ref _takeReportsLost) is { } take && take())
        {
            _feed.AskForReconcile();
        }
    }

    private void Deliver(string camera, StreamRole stream, Action work)
    {
        if (_feed.Closed)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                work();
            }
        }
#pragma warning disable CA1031 // Whatever the index throws, the recording goes on; see the class comment.
        catch (Exception error)
#pragma warning restore CA1031
        {
            if (!_feed.Closed)
            {
                _feed.Fault(camera, stream, error);
            }
        }

        if (Volatile.Read(ref _takeReportsLost) is { } take && take())
        {
            _feed.AskForReconcile();
        }
    }

    /// <summary>Called under the sink's lock.</summary>
    private void Opened(SegmentId id, long bytes)
    {
        CloseOpenUnless(id);
        _open = id;
        _feed.Index.Opened(id, bytes);
    }

    /// <summary>Called under the sink's lock.</summary>
    private void Grown(SegmentId id, SegmentGrowth growth)
    {
        if (_open != id)
        {
            CloseOpenUnless(id);
            _open = id;
            _feed.Repaired(id, "open");
            _feed.Index.Opened(id, growth.SizeBytes);
        }

        _feed.Index.Grown(id, growth.SizeBytes, growth.DurationTicks, growth.AudioOnly ? null : growth.Keyframe, growth.Audio);
    }

    /// <summary>Called under the sink's lock.</summary>
    private void Closed(SegmentId id)
    {
        if (_open != id)
        {
            // Opened and every growth of it were lost (it had none, or all were): its file is all there is of it.
            CloseOpenUnless(id);
            _feed.Repaired(id, "open");
            _feed.AskForReconcile();
            return;
        }

        _open = null;
        SegmentIndex index = _feed.Index;
        index.Closed(id);

        // Closed does not throw for a row it could not write: the segment waits in memory for the next try.
        if (index.LastWriteFailure is { } waiting)
        {
            _feed.Fault(id.CameraId, id.Stream, waiting);
        }
    }

    /// <summary>A segment open here other than <paramref name="id"/> lost its close: it is closed now, with its last growth.</summary>
    private void CloseOpenUnless(SegmentId? id)
    {
        if (_open is { } open && open != id)
        {
            _open = null;
            _feed.Repaired(open, "close");
            _feed.Index.Closed(open);
        }
    }
}

/// <summary>
/// Keeps the index in step with the files beside the recording, on a thread of its own: at the start it checks
/// the index (<see cref="SegmentIndex.Verify"/>) and then reconciles it with the files
/// (<see cref="SegmentIndex.AddMissing"/>), which on a full volume takes minutes and holds up no recording.
/// A reconcile whose listing failed, or that failed outright, is tried again after a wait that grows; one is run
/// again whenever it is asked for (reports were lost). The check comes first so that a damaged index is marked
/// before the long scan writes into it. Nothing here ever drops a row.
/// </summary>
internal sealed class IndexUpkeep : IDisposable
{
    /// <summary>The first wait before a failed reconcile is tried again; each failure doubles it, up to <see cref="LongestRetry"/>.</summary>
    internal static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(30);

    internal static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The least time from the end of one reconcile to a reconcile asked for because reports were lost. The start-up
    /// reconcile and the retries after a failed one keep their own timing.
    /// </summary>
    internal static readonly TimeSpan AskedSpacing = TimeSpan.FromMinutes(10);

    private readonly SegmentIndex _index;
    private readonly ISegmentStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _asked = new(0);
    private readonly Counter<long>? _reconciles;
    private readonly Counter<long>? _added;
    private readonly Histogram<double>? _duration;
    private int _reconcileWanted = 1;
    private int _reconcileAsked;
    private int _verifyWanted = 1;
    private Task _run = Task.CompletedTask;
    private int _disposed;

    /// <summary>
    /// Taken off every moment kept as <see cref="SegmentIndex.WholeBefore"/>: a segment is named by the time of its first
    /// frame, which a recorder begins writing a moment after that frame was stamped, and on a camera's timeline that the
    /// box's clock pulls along (<see cref="StreamTimeline"/>) rather than on the clock itself.
    /// </summary>
    internal static readonly TimeSpan WholeMargin = TimeSpan.FromMinutes(1);

    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<TimeSpan>? _lag;

    /// <summary>Reports the index may have missed: lost on their way, or refused by it. Counted, so that a stop knows whether any came after the last clean reconcile.</summary>
    private long _doubts;

    /// <summary><see cref="_doubts"/> as it was when the last reconcile whose moment was kept began; -1 before one.</summary>
    private long _wholeDoubts = -1;

    /// <summary>False while partial files a crash left may still be given their final name: such a file can be older than any moment.</summary>
    private volatile bool _volumeRecovered;

    /// <param name="clock">The clock the recorders stamp their segments by (the core's unified clock); the time's own when null.</param>
    /// <param name="lag">How far the camera timeline furthest behind that clock is behind it now, zero when none is; none when null.</param>
    public IndexUpkeep(SegmentIndex index, ISegmentStore store, TimeProvider time, ILogger logger, Meter? meter, Func<DateTimeOffset>? clock = null, Func<TimeSpan>? lag = null)
    {
        _index = index;
        _store = store;
        _time = time;
        _logger = logger;
        _clock = clock ?? time.GetUtcNow;
        _lag = lag;

        // Only a volume of files leaves partial files (RecoverVolume); any other store has none to give a name later.
        _volumeRecovered = store is not FileSegmentStore;
        _reconciles = meter?.CreateCounter<long>("bullseye.index.reconciles", unit: "{reconcile}", description: "Reconciles of the segment index with the files, by outcome: complete, listing_failed or failed.");
        _added = meter?.CreateCounter<long>("bullseye.index.rows_added", unit: "{row}", description: "Rows the reconcile made for segments the index lacked.");
        _duration = meter?.CreateHistogram<double>("bullseye.index.reconcile.duration", unit: "s", description: "How long one reconcile of the segment index with the files took.");
        meter?.CreateObservableGauge("bullseye.index.complete", () => _index.IsComplete ? 1 : 0, unit: "1", description: "1 when the segment index accounts for everything on disk, 0 until a reconcile with a clean listing has run.");
        meter?.CreateObservableGauge("bullseye.index.rows_waiting", () => _index.PendingWrites, unit: "{segment}", description: "Closed segments that wait in memory for their row, because writing it failed.");
    }

    public void Start() => _run = Task.Run(RunAsync);

    /// <summary>Ends the work if it runs; what it holds is let go once it has ended (a scan that outlasted the stop keeps it until then).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _stop.Cancel();
        if (_run.IsCompleted)
        {
            _asked.Dispose();
            _stop.Dispose();
        }
    }

    /// <summary>Asks for a reconcile because reports were lost. It runs at once, or <see cref="AskedSpacing"/> after the last one ended, whichever is later.</summary>
    public void AskForReconcile()
    {
        Doubt();
        Interlocked.Exchange(ref _reconcileAsked, 1);
        Wake();
    }

    /// <summary>A report did not reach the index whole (it was lost, or the index refused it): the index may lack a row from now on until a reconcile.</summary>
    public void Doubt() => Interlocked.Increment(ref _doubts);

    /// <summary>
    /// True when a stop may keep its own moment as <see cref="SegmentIndex.WholeBefore"/>: a reconcile with a clean listing ran,
    /// its moment was kept, the partial files were all dealt with, and no report was missed since that reconcile began. The
    /// caller adds what only it knows: every recorder ended and every report it made was delivered.
    /// </summary>
    public bool WholeAtStop =>
        _volumeRecovered && Volatile.Read(ref _wholeDoubts) is var whole and >= 0 && whole == Interlocked.Read(ref _doubts);

    public void AskForCheck()
    {
        Interlocked.Exchange(ref _verifyWanted, 1);
        Wake();
    }

    /// <summary>Ends the work, waiting for it at most <paramref name="wait"/>. A scan in progress stops at its next file. False when it did not end in time.</summary>
    public async Task<bool> StopAsync(TimeSpan wait)
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await _run.WaitAsync(wait, _time).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private void Wake()
    {
        try
        {
            _asked.Release();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RunAsync()
    {
        CancellationToken stopping = _stop.Token;
        TimeSpan retry = FirstRetry;
        long? lastEnded = null;
        try
        {
            // The check first: it takes seconds, where the look over the volume below takes minutes on a full one, and until it
            // has passed the index vouches for no moment (SegmentIndex.WholeBefore), so a clip of earlier footage would wait for
            // both. It still comes before the reconcile, which is what writes into the index.
            if (Interlocked.Exchange(ref _verifyWanted, 0) == 1)
            {
                await Task.Factory.StartNew(Check, stopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
            }

            // What a crash left half-named is put right before the first reconcile lists the volume, and beside the recording:
            // its listing of the whole volume took minutes on a full one, all of them before anything recorded, when it ran at the start.
            if (_store is FileSegmentStore files)
            {
                await Task.Factory.StartNew(() => RecoverVolume(files, stopping), stopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
            }

            while (!stopping.IsCancellationRequested)
            {
                if (Interlocked.Exchange(ref _verifyWanted, 0) == 1)
                {
                    await Task.Factory.StartNew(Check, stopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
                }

                bool due = Interlocked.Exchange(ref _reconcileWanted, 0) == 1;
                bool asked = Interlocked.Exchange(ref _reconcileAsked, 0) == 1;
                if (asked && !due && lastEnded is { } last && _time.GetElapsedTime(last) < AskedSpacing)
                {
                    // A recorder that keeps overflowing does not get a whole-volume scan back to back: one at most every AskedSpacing.
                    await Task.Delay(AskedSpacing - _time.GetElapsedTime(last), _time, stopping).ConfigureAwait(false);
                }

                if (due || asked)
                {
                    bool done = await Task.Factory.StartNew(() => Reconcile(retry, stopping), stopping, TaskCreationOptions.LongRunning, TaskScheduler.Default).ConfigureAwait(false);
                    lastEnded = _time.GetTimestamp();
                    if (!done)
                    {
                        // Tried again after the wait, whatever is asked meanwhile: the next reconcile covers it.
                        await Task.Delay(retry, _time, stopping).ConfigureAwait(false);
                        retry = retry * 2 > LongestRetry ? LongestRetry : retry * 2;
                        Interlocked.Exchange(ref _reconcileWanted, 1);
                        continue;
                    }

                    retry = FirstRetry;
                }

                await _asked.WaitAsync(stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // The core is stopping.
        }
    }

    /// <summary>
    /// The partial files a crash or a power failure left, given their final name or removed (<see cref="FileSegmentStore.RecoverPartialFiles"/>),
    /// while the recorders write: a partial file one of them is beginning is left to it. A failure is told and the recording goes on.
    /// </summary>
    private void RecoverVolume(FileSegmentStore files, CancellationToken stopping)
    {
        long begun = _time.GetTimestamp();
        PartialFileRecovery recovery;
        try
        {
            recovery = files.RecoverPartialFiles(stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A recovery that cannot run is told; the recording goes on and the files stay for the next start.
        catch (Exception error)
#pragma warning restore CA1031
        {
            IndexFeed.Quietly(() => HostLog.VolumeRecoveryFailed(_logger, error));
            return;
        }

        _volumeRecovered = recovery.Failed.Count == 0;
        double seconds = _time.GetElapsedTime(begun).TotalSeconds;
        IndexFeed.Quietly(() =>
        {
            HostLog.VolumeLookedOver(_logger, seconds);
            if (recovery.Restored.Count + recovery.Removed.Count + recovery.Failed.Count > 0)
            {
                HostLog.VolumeRecovered(_logger, recovery.Restored.Count, recovery.Removed.Count, recovery.Failed.Count);
            }

            foreach (string file in recovery.Failed)
            {
                HostLog.PartialFileLeft(_logger, file);
            }
        });
    }

    private void Check()
    {
        try
        {
            if (!_index.Verify())
            {
                HostLog.IndexDamaged(_logger);
            }
        }
#pragma warning disable CA1031 // A check that cannot be made is told and the recording goes on.
        catch (Exception error) when (!_stop.IsCancellationRequested)
#pragma warning restore CA1031
        {
            HostLog.IndexCheckFailed(_logger, error);
        }
#pragma warning disable CA1031 // The index was closed under the check by the stop.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>True while the last reconcile failed, or its listing of the volume did, until one succeeds whole.</summary>
    public bool ReconcileFailing => Volatile.Read(ref _reconcileFailing);

    private bool _reconcileFailing;

    /// <summary>One reconcile. False when it is to be tried again after <paramref name="retry"/>.</summary>
    private bool Reconcile(TimeSpan retry, CancellationToken stopping)
    {
        long begun = _time.GetTimestamp();
        long doubts = Interlocked.Read(ref _doubts);
        TimeSpan lagFrom = Lag();
        DateTimeOffset listingFrom = _clock();
        IndexRecovery recovery;
        try
        {
            recovery = _index.AddMissing(new StoppableStore(_store, stopping));
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A busy, full or failing index is told and tried again; the recording goes on.
        catch (Exception error) when (!stopping.IsCancellationRequested)
#pragma warning restore CA1031
        {
            IndexFeed.Quietly(() =>
            {
                _reconciles?.Add(1, new KeyValuePair<string, object?>("outcome", "failed"));
                HostLog.IndexReconcileFailed(_logger, error, IndexFeed.CauseOf(error), retry.TotalSeconds);
            });
            Volatile.Write(ref _reconcileFailing, true);
            return false;
        }
#pragma warning disable CA1031 // The stop closed the index under the scan.
        catch (Exception)
#pragma warning restore CA1031
        {
            throw new OperationCanceledException(stopping);
        }

        double seconds = _time.GetElapsedTime(begun).TotalSeconds;
        IndexFeed.Quietly(() =>
        {
            _added?.Add(recovery.Added);
            _duration?.Record(seconds);
            _reconciles?.Add(1, new KeyValuePair<string, object?>("outcome", recovery.ListingFailure is null ? "complete" : "listing_failed"));
            HostLog.IndexReconciled(_logger, recovery.Added, seconds);
            if (recovery.ListingFailure is { } failure)
            {
                HostLog.IndexListingFailed(_logger, failure, retry.TotalSeconds);
            }
        });
        Volatile.Write(ref _reconcileFailing, recovery.ListingFailure is not null);
        // A report missed while the scan ran may be of a segment the listing had already passed: no moment is kept for this one.
        if (recovery.ListingFailure is null && _volumeRecovered && Interlocked.Read(ref _doubts) == doubts)
        {
            KeepWholeBefore(recovery, listingFrom, doubts, lagFrom);
        }

        return recovery.ListingFailure is null;
    }

    /// <summary>
    /// After a reconcile whose listing was clean, keeps the moment before which the index lacks no segment
    /// (<see cref="SegmentIndex.WholeBefore"/>): the moment the listing began, or the start of the oldest segment it left to
    /// its writer if that is earlier, less <see cref="WholeMargin"/> and less the furthest any camera's timeline was behind
    /// the clock at either end of the scan. Every file the listing showed and that was no writer's has its row; a segment
    /// begun after the listing began is stamped after the open one of its stream before it, or after the listing began when
    /// its stream had none, give or take its timeline's lag. A timeline that fell further behind than that within the scan
    /// and lost a row exactly at a rollover is not covered. A moment that cannot be written is told and the old one stays.
    /// </summary>
    private void KeepWholeBefore(IndexRecovery recovery, DateTimeOffset listingFrom, long doubts, TimeSpan lagFrom)
    {
        DateTimeOffset moment = recovery.OldestLeftToWriters is { } left && left < listingFrom ? left : listingFrom;
        TimeSpan lag = Lag();
        TimeSpan margin = WholeMargin + (lag > lagFrom ? lag : lagFrom);
        try
        {
            _index.MarkWholeBefore(moment - margin);
            Volatile.Write(ref _wholeDoubts, doubts);
        }
        catch (SqliteException error)
        {
            IndexFeed.Quietly(() => HostLog.IndexWholeNotKept(_logger, error, IndexFeed.CauseOf(error)));
        }
        catch (ObjectDisposedException)
        {
            // The stop closed the index.
        }
    }

    /// <summary>The lag of the timeline furthest behind the clock, never below zero; zero when it cannot be read.</summary>
    private TimeSpan Lag()
    {
        TimeSpan lag = TimeSpan.Zero;
        IndexFeed.Quietly(() => lag = _lag?.Invoke() ?? TimeSpan.Zero);
        return lag < TimeSpan.Zero ? TimeSpan.Zero : lag;
    }

    /// <summary>The store as the reconcile sees it: the listing, and the reading of each file, end at the stop.</summary>
    private sealed class StoppableStore(ISegmentStore inner, CancellationToken stopping) : ISegmentStore
    {
        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header) => throw new InvalidOperationException("The reconcile only lists and reads.");

        public IEnumerable<SegmentEntry> List()
        {
            foreach (SegmentEntry entry in inner.List())
            {
                stopping.ThrowIfCancellationRequested();
                yield return entry;
            }
        }

        public Stream? OpenRead(SegmentId id)
        {
            stopping.ThrowIfCancellationRequested();
            return inner.OpenRead(id);
        }

        public bool IsWriting(SegmentId id) => inner.IsWriting(id);

        public void Delete(SegmentId id) => throw new InvalidOperationException("The reconcile only lists and reads.");
    }
}
