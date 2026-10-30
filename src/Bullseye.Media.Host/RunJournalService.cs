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
/// </summary>
internal sealed class RunJournalService : BackgroundService
{
    private const string BootIdPath = "/proc/sys/kernel/random/boot_id";

    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly string _version;
    private readonly string? _bootId;
    private readonly ILogger? _logger;

    // The journal as on the disk (or as it should be): the run before's until the outage is worked out, then this run's.
    private RunJournal? _journal;
    private RunJournal? _previous;
    private bool _reckoned;
    private bool _stopped;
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

    /// <summary>The outages the control plane has not acknowledged yet, oldest first.</summary>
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

    /// <summary>The entry assembly's informational version (<c>1.0.0+sha</c>); "unknown" when it has none.</summary>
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
        lock (_gate)
        {
            if (_journal is null || !_journal.Pending.Any(outage => ids.Contains(outage.Id)))
            {
                return;
            }

            _journal = _journal with { Pending = [.. _journal.Pending.Where(outage => !ids.Contains(outage.Id))] };
            Write(_journal);
        }
    }

    /// <summary>
    /// Marks the clean stop with the time now; no heartbeat after it moves the mark. Before the outage of the run before is
    /// worked out (the clock behind its journal) nothing is marked: the next run then reckons from that journal, one outage for both.
    /// </summary>
    public void MarkStopped()
    {
        lock (_gate)
        {
            if (_stopped || !_reckoned || _journal is null)
            {
                return;
            }

            _stopped = true;
            _journal = _journal with { StoppedUtc = _time.GetUtcNow() };
            Write(_journal);
        }
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _previous = RunJournalFile.Read(_path, out bool unreadable);
            if (unreadable && _logger is not null)
            {
                HostLog.RunJournalUnreadable(_logger);
            }

            _journal = _previous;
            Beat();
        }

        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(OutageReckoning.HeartbeatInterval, _time, stoppingToken).ConfigureAwait(false);
                lock (_gate)
                {
                    Beat();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping; the clean stop is marked by MediaCoreService once the core has stopped.
        }
    }

    /// <summary>Under the lock: works out the outage when it is not yet, then writes the heartbeat.</summary>
    private void Beat()
    {
        if (_stopped)
        {
            return;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (!_reckoned)
        {
            Outage? outage = OutageReckoning.Reckon(_previous, _version, _bootId, now, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
            if (outage is null && _previous is not null)
            {
                // The clock is behind the journal before: keep it as it is and try again at the next heartbeat.
                return;
            }

            _reckoned = true;
            // From the journal as it is now, not as it was read: outages acknowledged while the clock was behind stay gone.
            List<Outage> pending = [.. _journal?.Pending ?? []];
            if (outage is not null)
            {
                pending.Add(outage);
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

        Write(_journal);
    }

    private void Write(RunJournal journal)
    {
        try
        {
            RunJournalFile.Write(_path, journal, _logger);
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
