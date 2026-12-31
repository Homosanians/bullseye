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
/// (<see cref="Ahead"/>). Nothing of this stops a start: a program that reads the list again is better than a recorder that does not run. Not
/// told is a start whose numbers were lost with the power when the mark could not be written at that start either.
/// </remarks>
public sealed class EventJournalMark(ControlDatabase control, LogDatabase logs, EventStore events, TimeProvider time, ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>How often the mark is raised while the box runs.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(1);

    /// <summary>
    /// The least the numbers go ahead at every start, so that none given in one run is given again in another: the last writes of a run may be
    /// lost with the power while a program has their numbers already. Far more than the changes that can be lost so.
    /// <para>
    /// A start also takes them at least to the clock's milliseconds since 1970. That covers a copy older than the last start, from which the
    /// run before went ahead by the same step: the clock has gone on since, and faster than changes come. It holds while the clock is right and
    /// the numbers are not above it. They are after a start that comes within the milliseconds of this step, some seventeen minutes, of the one
    /// before, and that lead adds up: each further quick start puts them as much ahead again. With a clock set back this step alone counts.
    /// </para>
    /// <para>
    /// JSON readers hold a whole number exactly up to 2^53. The clock's milliseconds stay below a thirtieth of that until the year 9999, which
    /// leaves thousands of millions of starts.
    /// </para>
    /// </summary>
    public const long Ahead = 1_000_000;

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);
    private ITimer? _timer;

    /// <summary>The journal is older than the mark, or may be, and could not be given another name: the next start has to find it so again.</summary>
    private volatile bool _stillOlder;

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

        bool markIsNumber = true;
        try
        {
            markIsNumber = Compare();
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.EventJournalNotRenamed(_logger, error.GetType().Name);
            _stillOlder = true;
            Raise();
            return;
        }

        try
        {
            events.GoAhead(Ahead, time.GetUtcNow().ToUnixTimeMilliseconds());
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException)
        {
            ControlLog.EventJournalNotAhead(_logger, error.GetType().Name);
        }

        Raise(afresh: !markIsNumber);
    }

    /// <summary>
    /// Gives a journal below the mark another name. With a mark that is no number nothing is known of the journal, so it gets one too.
    /// False for such a mark: it has to be written afresh.
    /// </summary>
    private bool Compare()
    {
        long mark;
        try
        {
            mark = control.EventJournalMark();
        }
        catch (InvalidDataException)
        {
            events.BecomeAnotherJournal(0);
            ControlLog.EventJournalMarkUnreadable(_logger);
            return false;
        }

        if (events.Changes().Last < mark)
        {
            events.BecomeAnotherJournal(mark);
            ControlLog.EventJournalRenamed(_logger);
        }

        return true;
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

    /// <summary>
    /// Raises the mark to the journal's last number. One that cannot be written stops nothing: it stays lower, and the next try raises it.
    /// While the journal is still older the mark is kept above it instead: the numbers of this run pass the old mark, and the next start would
    /// take the journal for the one that goes on.
    /// </summary>
    /// <param name="afresh">Writes over the mark that stands, which is no number.</param>
    private void Raise(bool afresh = false)
    {
        try
        {
            long last = events.Changes().Last;
            if (afresh)
            {
                control.WriteEventJournalMarkAfresh(last);
            }
            else
            {
                control.RaiseEventJournalMark(_stillOlder ? last + Ahead : last);
            }
        }
        catch (Exception error) when (error is SqliteException or IOException or InvalidOperationException or InvalidDataException)
        {
            ControlLog.EventJournalNotMarked(_logger, error.GetType().Name);
        }
    }
}
