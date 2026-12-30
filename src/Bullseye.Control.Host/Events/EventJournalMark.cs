using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// Tells a journal that was put back from a copy. Such a journal gives numbers again that it gave before, so a program that stopped at one of
/// them would go on from there and miss changes. The highest number is therefore marked in the control database too
/// (<see cref="ControlDatabase.EventJournalMark"/>): at the start, once an hour, and at the stop, when a file is most likely changed by hand. A
/// journal found below the mark takes another name (<see cref="EventStore.BecomeAnotherJournal"/>), and with it every number a program
/// has is known to be of a journal that is gone. A new, empty journal in place of one that was lost is below the mark too.
/// </summary>
/// <remarks>
/// The mark never falls: while the logs are refused or missing nothing is known of the journal, and it may come back. What the mark cannot
/// tell, writes lost with the power or both databases put back from one copy, is why the numbers also go ahead at every start
/// (<see cref="Ahead"/>). A copy older than the last start is not covered by that: the run before went ahead from it too.
/// </remarks>
public sealed class EventJournalMark(ControlDatabase control, LogDatabase logs, EventStore events, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>How often the mark is raised while the box runs.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>
    /// How far the numbers go ahead at every start, so that none given in one run is given again in another: the last writes of a run may be
    /// lost with the power while a program has their numbers already. Far more than the changes that can be lost so. JSON readers hold a whole
    /// number exactly up to 2^53, which is nine thousand million starts away.
    /// </summary>
    public const long Ahead = 1_000_000;

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);
    private ITimer? _timer;

    /// <summary>
    /// Compares the journal with the mark, takes its numbers ahead, and raises the mark. Run once at the start, before anything writes an
    /// event: one write could already lift an older journal to the mark and hide it. In this order: numbers taken ahead first would hide it
    /// too, and with the mark raised last, going ahead that was itself lost leaves the journal below the mark.
    /// </summary>
    public void Settle()
    {
        if (logs.Problem is not null)
        {
            return;
        }

        if (events.BecomeAnotherJournal(control.EventJournalMark()))
        {
            ControlLog.EventJournalRenamed(_logger);
        }

        try
        {
            events.SkipNumbers(Ahead);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.EventJournalNotAhead(_logger, error.GetType().Name);
        }

        Raise();
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _timer = time.CreateTimer(_ => Raise(), null, Every, Every);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _timer?.Dispose();
        Raise();
        return Task.CompletedTask;
    }

    public void Dispose() => _timer?.Dispose();

    /// <summary>Raises the mark. One that cannot be written stops nothing: it stays lower, and the next try raises it.</summary>
    private void Raise()
    {
        try
        {
            control.RaiseEventJournalMark(events.Changes().Last);
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException or InvalidDataException)
        {
            ControlLog.EventJournalNotMarked(_logger, error.GetType().Name);
        }
    }
}
