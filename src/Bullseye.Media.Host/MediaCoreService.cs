using Bullseye.Media.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// Runs the media core for as long as the process lives: starts it, writes the status lines at the start and then
/// once a minute, and stops it in order when the host is told to stop (Ctrl+C or SIGTERM), so every open segment is
/// completed, and the index has every report, before the process ends. The index is opened before the core is made
/// (<see cref="OpenIndex"/>), and the core puts right what a crash left on the volume and reconciles the index with
/// the files itself, beside the recording.
/// </summary>
internal sealed class MediaCoreService(MediaCore core, TimeProvider time, RetentionExecutor? retention = null, ILogger<MediaCoreService>? logger = null, RunJournalService? journal = null, IHostApplicationLifetime? lifetime = null) : BackgroundService
{
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the core waits for the listener to end its calls once the host stops. The host stops the listener first, so
    /// viewers are told before their streams close; but a call that a hung peer holds open keeps the listener for the host's
    /// whole stop period, and the segments must not wait for that.
    /// </summary>
    internal static readonly TimeSpan ListenerGrace = TimeSpan.FromSeconds(1);

    /// <summary>How often a busy index file is tried before the start gives up, and how long it waits between two tries.</summary>
    internal const int BusyAttempts = 3;

    internal static readonly TimeSpan BusyPause = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The start of the volume, in its order. The index is opened first, which takes its lock file: a second process
    /// on the same volume is refused here, before it has touched anything, and in particular before it could rename or
    /// remove a partial file that the first process is writing. Opening it lists no segment (it is neither checked nor
    /// filled here: the core does both beside the recording, which never waits for a scan). What a crash or a power
    /// failure left half-named is not looked for here either: that lists the whole volume, minutes on a full one, so
    /// the core's upkeep does it beside the recording, before its first reconcile lists the volume (<see cref="IndexUpkeep"/>).
    /// <para>
    /// What cannot be opened is told apart by its cause. A file the process may not read or write (another user's, after
    /// the owner of the volume changed; read-only) is moved aside once and a new index made, as for a damaged one, so the
    /// recording goes on. A file another program holds busy is tried again a few times. Anything else (another version,
    /// another program's file, a second process on the volume, a full or failing disk) stops the start: the process
    /// exits 3, for recording would not work there either, or would touch what it must not.
    /// </para>
    /// </summary>
    /// <exception cref="SegmentIndexException">The index file is of another version, another program's, or in use: the process must not start.</exception>
    /// <exception cref="Microsoft.Data.Sqlite.SqliteException">The index file could not be opened or made, and moving it aside did not help.</exception>
    internal static SegmentIndex OpenIndex(FileSegmentStore store, ILogger logger, TimeProvider time) => OpenIndex(store, logger, time, out _);

    /// <param name="setAside">Where an index that could not be used was moved; null when none was.</param>
    internal static SegmentIndex OpenIndex(FileSegmentStore store, ILogger logger, TimeProvider time, out string? setAside)
    {
        string path = Path.Combine(store.Root, SegmentIndex.FileName);
        SegmentIndex index;
        IndexRecovery recovery;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                index = SegmentIndex.OpenOrRebuild(path, store, time, out recovery, fill: false, verify: false, setAsideUnopenable: true);
                break;
            }
            catch (Microsoft.Data.Sqlite.SqliteException error) when ((error.SqliteErrorCode & 0xFF) is 5 or 6 && attempt < BusyAttempts)
            {
                // BUSY or LOCKED: another program has the file open. It is never moved aside for that: it may be someone's open copy.
                HostLog.IndexBusy(logger, path, BusyPause.TotalSeconds);
                Task.Delay(BusyPause, time).GetAwaiter().GetResult();
            }
        }

        if (recovery.WholeBeforeFailure is { } failure)
        {
            HostLog.IndexWholeNotRead(logger, failure, IndexFeed.CauseOf(failure));
        }

        setAside = recovery.SetAside;
        if (setAside is not null)
        {
            HostLog.IndexSetAside(logger, path, setAside);
        }

        return index;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Told by the host in its order, or by the grace after the stop began, whichever is first.
        using var stop = new CancellationTokenSource(Timeout.InfiniteTimeSpan, time);
        using CancellationTokenRegistration inOrder = stoppingToken.Register(stop.Cancel);
        using CancellationTokenRegistration begun = (lifetime?.ApplicationStopping ?? CancellationToken.None).Register(() => stop.CancelAfter(ListenerGrace));
        CancellationToken stopping = stop.Token;
        core.Start();
        core.LogStatus();

        // Retention beside the recording, on a pool thread of its own: a pass at once, then one a minute.
        Task retaining = retention is { } executor ? Task.Run(() => executor.RunAsync(stopping), CancellationToken.None) : Task.CompletedTask;
        try
        {
            using var timer = new PeriodicTimer(StatusInterval, time);
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false))
            {
                core.LogStatus();
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
        finally
        {
            // The core's stop begins at once, so retention adds nothing to its budget. Retention was told to stop by the same
            // token: a batch still queued on the writing thread deletes nothing now, and a pass that meets the index closed ends quietly.
            Task ending = core.StopAsync();
            await StopRetentionAsync(retaining).ConfigureAwait(false);
            await ending.ConfigureAwait(false);

            // Only once every segment is completed: a stop that never gets here reads as unexpected at the next start.
            journal?.MarkStopped();
            core.LogStatus();
        }
    }

    /// <summary>
    /// Waits for the retention loop, told to stop by the same token, for at most its stop timeout, while the core stops
    /// beside it. A pass that is still in a removal held by the database is left to finish on its own: no file is deleted
    /// after the stop, and rows it leaves without files are removed at the next pass.
    /// </summary>
    private async Task StopRetentionAsync(Task retaining)
    {
        TimeSpan timeout = retention?.Options.StopTimeout ?? TimeSpan.Zero;
        try
        {
            await retaining.WaitAsync(timeout, time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            if (logger is not null)
            {
                HostLog.RetentionNotStopped(logger, timeout.TotalSeconds);
            }
        }
    }
}
