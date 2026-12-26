using System.Reflection;
using System.Security.Cryptography;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Hosting;

namespace Bullseye.Media.Host;

/// <summary>
/// Keeps the run journal (<see cref="RunJournalFile"/>), so that after any stop (a clean one, a kill, a power cut) the next run
/// knows when and why Bullseye was down. At the start it reads the journal of the run before and works out the outage
/// (<see cref="OutageReckoning"/>); then it writes a heartbeat every <see cref="OutageReckoning.HeartbeatInterval"/>, and
/// <see cref="MediaCoreService"/> marks the clean stop once the core has stopped. Outages stay in <see cref="Pending"/>, and in
/// the file across restarts, until the control plane acknowledges them.
/// <para>
/// The outage is written in the same write that first moves the heartbeat, so a kill in between cannot lose it or count it
/// twice. While the clock is behind the last heartbeat of the run before (not yet set after a boot), the journal before is
/// kept as it is and the reckoning is tried again at each heartbeat. A journal that cannot be written is said and the run goes
/// on: the journal never stops the recording.
/// </para>
/// <para>
/// The journal is changed under one lock and written under another, so that a reader of <see cref="Pending"/> (each status
/// call of the control plane) never waits on the disk. Each change takes a number; a write whose change is older than the
/// last one written is let go, so the file never steps back.
/// </para>
/// </summary>
internal sealed class RunJournalService : BackgroundService
{
    private const string BootIdPath = "/proc/sys/kernel/random/boot_id";

    private readonly Lock _gate = new();
    private readonly Lock _writeGate = new();
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly string _version;
    private readonly string? _bootId;
    private readonly ILogger? _logger;

    // Under _gate. The journal as on the disk (or as it should be): the run before's until the outage is worked out, then this run's.
    private RunJournal? _journal;
    private RunJournal? _previous;
    private bool _reckoned;
    private bool _stopped;
    private bool _clockBehindSaid;
    private long _changes;

    // Under _writeGate.
    private long _written;
    private bool _writeFailing;

    /// <param name="path">The journal file; its directory is made when it is missing.</param>
    /// <param name="version">This run's version, the entry assembly's informational version (<see cref="CurrentVersion"/>).</param>
    /// <param name="bootId">This boot's id (<see cref="CurrentBootId"/>); null where the system has none.</param>
    public RunJournalService(string path, TimeProvider time, string version, string? bootId, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(version);
        _path = Path.GetFullPath(path);
        _time = time;
        _version = version;
        _bootId = bootId;
        _logger = logger;
    }

    /// <summary>The outages the control plane has not acknowledged yet, oldest first; at most <see cref="OutageReckoning.MaxPending"/>.</summary>
    public IReadOnlyList<Outage> Pending
    {
        get
        {
            lock (_gate)
            {
                return [.. _journal?.Pending ?? []];
            }
        }
    }

    /// <summary>The entry assembly's informational version (<c>X.Y.Z[-pre]+sha</c>, <c>0.0.0-dev</c> unversioned); "unknown" when it has none.</summary>
    public static string CurrentVersion() =>
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The kernel's id of this boot, trimmed; null where there is none (not Linux) or it cannot be read.</summary>
    public static string? CurrentBootId()
    {
        try
        {
            return File.Exists(BootIdPath) ? File.ReadAllText(BootIdPath).Trim() : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Removes the outages with these ids from <see cref="Pending"/> and from the file. Unknown ids are let be.</summary>
    public void Acknowledge(IReadOnlyCollection<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        Change change;
        lock (_gate)
        {
            if (_journal is null || !_journal.Pending.Any(outage => ids.Contains(outage.Id)))
            {
                return;
            }

            _journal = _journal with { Pending = [.. _journal.Pending.Where(outage => !ids.Contains(outage.Id))] };
            change = Take(_journal);
        }

        Write(change);
    }

    /// <summary>
    /// Marks the clean stop with the time now; no heartbeat after it moves the mark, and it is on
    /// the disk when this returns, unless it cannot be written. Before the outage of the run before is
    /// worked out (the clock behind its journal) nothing is marked: the next run then reckons from that journal, one outage for both.
    /// </summary>
    public void MarkStopped()
    {
        Change change;
        lock (_gate)
        {
            if (!_reckoned || _journal is null)
            {
                return;
            }

            // Asked again, the mark keeps its time but is written again: the first caller may still be writing it, and this
            // one may end the process as soon as it returns.
            if (!_stopped)
            {
                _stopped = true;
                _journal = _journal with { StoppedUtc = _time.GetUtcNow() };
            }

            change = Take(_journal);
        }

        Write(change);
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        Change? change;
        lock (_gate)
        {
            _previous = RunJournalFile.Read(_path, out bool unreadable);
            if (unreadable && _logger is not null)
            {
                HostLog.RunJournalUnreadable(_logger);
            }

            _journal = _previous;
            change = Beat();
        }

        Write(change);
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(OutageReckoning.HeartbeatInterval, _time, stoppingToken).ConfigureAwait(false);
                Change? change;
                lock (_gate)
                {
                    change = Beat();
                }

                Write(change);
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping; the clean stop is marked by MediaCoreService once the core has stopped.
        }
    }

    /// <summary>
    /// Under <see cref="_gate"/>: works out the outage when it is not yet, then moves the heartbeat. Returns the change to
    /// write, or null when there is nothing to write.
    /// </summary>
    private Change? Beat()
    {
        if (_stopped)
        {
            return null;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (!_reckoned)
        {
            Outage? outage = OutageReckoning.Reckon(_previous, _version, _bootId, now, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
            if (outage is null && _previous is not null)
            {
                // The clock is behind the journal before: keep it as it is and try again at the next heartbeat.
                if (!_clockBehindSaid && _logger is not null)
                {
                    DateTimeOffset last = _previous.StoppedUtc is { } stopped && stopped > _previous.HeartbeatUtc ? stopped : _previous.HeartbeatUtc;
                    HostLog.ClockBehindHeartbeat(_logger, last);
                }

                _clockBehindSaid = true;
                return null;
            }

            _reckoned = true;
            // From the journal as it is now, not as it was read: outages acknowledged while the clock was behind stay gone.
            List<Outage> pending = [.. _journal?.Pending ?? []];
            if (outage is not null)
            {
                pending.Add(outage);
            }

            // A control plane that never acknowledges (one older than this media core) must not grow the journal without end.
            if (pending.Count > OutageReckoning.MaxPending)
            {
                pending.RemoveRange(0, pending.Count - OutageReckoning.MaxPending);
            }

            _journal = new RunJournal(now, _version, _bootId, null, pending);
            if (outage is not null && _logger is not null)
            {
                LogLevel level = outage.Reason is OutageReason.Stopped or OutageReason.Updated ? LogLevel.Information : LogLevel.Warning;
                HostLog.WasDown(_logger, level, outage.StartUtc, outage.EndUtc, outage.Reason);
            }
        }
        else
        {
            _journal = _journal! with { HeartbeatUtc = now };
        }

        return Take(_journal);
    }

    /// <summary>Under <see cref="_gate"/>: numbers this state of the journal for <see cref="Write"/>.</summary>
    private Change Take(RunJournal journal) => new(journal, ++_changes);

    /// <summary>Outside <see cref="_gate"/>: writes the change, unless a later one is written already.</summary>
    private void Write(Change? change)
    {
        if (change is null)
        {
            return;
        }

        lock (_writeGate)
        {
            if (change.Number <= _written)
            {
                return;
            }

            _written = change.Number;
            try
            {
                RunJournalFile.Write(_path, change.Journal, _logger);
                _writeFailing = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!_writeFailing && _logger is not null)
                {
                    HostLog.RunJournalNotWritten(_logger, _path, error.Message);
                }

                _writeFailing = true;
            }
        }
    }

    /// <summary>A state of the journal to write, numbered in the order the states were made.</summary>
    private sealed record Change(RunJournal Journal, long Number);
}
