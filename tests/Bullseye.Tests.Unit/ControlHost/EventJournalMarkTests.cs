using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The journal's last number, marked in the control database: a <c>logs.sqlite</c> put back from a copy is told at the next start and takes
/// another name, so that a number it gives again is never taken for the one a program has.
/// </summary>
public sealed class EventJournalMarkTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(LogsHarness.Start);
    private int _next;

    public void Dispose() => _directory.Dispose();

    private string Logs => Path.Combine(_directory.Path, LogDatabase.FileName);

    private string Copy => Path.Combine(_directory.Path, "copy.sqlite");

    /// <summary>One run of the box: both databases opened, the mark settled, and the parts stopped after <paramref name="during"/>.</summary>
    private T Run<T>(Func<Box, T> during, bool stopCleanly = true)
    {
        using var box = new Box(_directory.Path, _time);
        box.Mark.Settle();
        box.Mark.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        T result = during(box);
        if (stopCleanly)
        {
            box.Mark.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        return result;
    }

    private void Write(Box box, int count)
    {
        for (int n = 0; n < count; n++, _next++)
        {
            box.Events.Insert(LogsHarness.Event(_next.ToString("x12", System.Globalization.CultureInfo.InvariantCulture), LogsHarness.Start, LogsHarness.Start, "gate"));
        }
    }

    private static (string Journal, long Last) Start(Box box) => box.Events.Changes();

    private void PutBackTheCopy()
    {
        File.Delete(Logs + "-wal");
        File.Delete(Logs + "-shm");
        File.Copy(Copy, Logs, overwrite: true);
    }

    [Fact]
    public void A_journal_older_than_the_mark_becomes_another_journal()
    {
        string name = Run(box =>
        {
            Write(box, 3);
            return box.Events.Changes().Journal;
        });
        File.Copy(Logs, Copy);
        Run(box =>
        {
            Assert.Equal((name, 3L), box.Events.Changes());
            Write(box, 4);
            return 0;
        });
        PutBackTheCopy();

        (string other, long last) = Run(Start);

        Assert.NotEqual(name, other);
        Assert.Matches("^[0-9a-f]{32}$", other);

        // It goes on above the mark: below it, the next start would take it for an older one again, and end every cursor again.
        Assert.Equal(7, last);
        Assert.Equal((other, 7L), Run(Start));
        Run(box =>
        {
            Write(box, 1);
            Assert.Equal(8, Assert.Single(box.Events.ChangedAfter(7, 10, live: true).Items).Change);
            return 0;
        });
        Assert.Equal((other, 8L), Run(Start));
    }

    [Fact]
    public void A_journal_that_goes_on_keeps_its_name()
    {
        string name = Run(box =>
        {
            Write(box, 2);
            return box.Events.Changes().Journal;
        });

        for (int start = 0; start < 3; start++)
        {
            Assert.Equal(name, Run(box =>
            {
                Write(box, 1);
                return box.Events.Changes().Journal;
            }));
        }

        Assert.Equal((name, 5L), Run(Start));
    }

    [Fact]
    public void A_new_journal_beside_an_old_mark_is_another_journal_and_the_old_one_put_back_is_a_third()
    {
        string name = Run(box =>
        {
            Write(box, 3);
            return box.Events.Changes().Journal;
        });
        File.Copy(Logs, Copy);
        Run(box =>
        {
            Write(box, 2);
            return 0;
        });
        File.Delete(Logs);

        (string made, long last) = Run(Start);
        Assert.NotEqual(name, made);
        Assert.Equal(5, last);
        Assert.Equal((made, 5L), Run(Start));

        PutBackTheCopy();
        (string back, last) = Run(Start);
        Assert.NotEqual(name, back);
        Assert.NotEqual(made, back);
        Assert.Equal(5, last);
    }

    [Fact]
    public void The_mark_stays_while_the_journal_is_refused()
    {
        Run(box =>
        {
            Write(box, 3);
            return 0;
        });
        byte[] whole = File.ReadAllBytes(Logs);
        File.WriteAllText(Logs, new string('x', 4096));

        Assert.Equal(3, Run(box =>
        {
            Assert.NotNull(box.Logs.Problem);
            _time.Advance(EventJournalMark.Every * 2);
            return box.Control.EventJournalMark();
        }));

        File.WriteAllBytes(Logs, whole);
        Assert.Equal(3, Run(Start).Last);
    }

    [Fact]
    public void The_mark_is_raised_at_the_start_once_an_hour_and_at_the_stop()
    {
        Run(
            box =>
            {
                Write(box, 1);
                Assert.Equal(0, box.Control.EventJournalMark());
                _time.Advance(EventJournalMark.Every);
                Assert.Equal(1, box.Control.EventJournalMark());
                Write(box, 2);
                Assert.Equal(1, box.Control.EventJournalMark());
                _time.Advance(EventJournalMark.Every);
                Assert.Equal(3, box.Control.EventJournalMark());
                Write(box, 1);
                return 0;
            },
            stopCleanly: false);

        Run(box =>
        {
            Assert.Equal(4, box.Control.EventJournalMark());
            Write(box, 1);
            return 0;
        });

        using ControlDatabase control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        Assert.Equal(5, control.EventJournalMark());
    }

    [Fact]
    public void A_mark_that_cannot_be_written_does_not_stop_the_start()
    {
        using var box = new Box(_directory.Path, _time);
        Write(box, 3);
        void Do(string sql) => box.Control.Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
#pragma warning disable CA2100 // The test's own statements.
            command.CommandText = sql;
#pragma warning restore CA2100
            return command.ExecuteNonQuery();
        });
        Do("CREATE TRIGGER no_mark BEFORE INSERT ON meta BEGIN SELECT RAISE(ABORT, 'no'); END;");

        box.Mark.Settle();
        Assert.Equal(0, box.Control.EventJournalMark());

        Do("DROP TRIGGER no_mark;");
        box.Mark.Settle();
        Assert.Equal(3, box.Control.EventJournalMark());
    }

    [Fact]
    public void The_mark_never_falls()
    {
        using ControlDatabase control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));

        control.RaiseEventJournalMark(9);
        control.RaiseEventJournalMark(4);

        Assert.Equal(9, control.EventJournalMark());
    }

    [Fact]
    public async Task The_host_settles_the_journal_before_anything_can_write_to_it()
    {
        string name;
        using (var box = new Box(_directory.Path, _time))
        {
            Write(box, 3);
            name = box.Events.Changes().Journal;
            box.Control.RaiseEventJournalMark(10);
        }

        // Built and not started: nothing of it runs yet, and the journal has its other name already.
        ControlOptions options = ControlHostFixture.OptionsFor(_directory.Path, withAdmin: true);
        await using WebApplication app = ControlApp.Build(options, ControlHostFixture.UseTestServerWithoutNetwork, TextWriter.Null);

        (string other, long last) = app.Services.GetRequiredService<EventStore>().Changes();
        Assert.NotEqual(name, other);
        Assert.Equal(10, last);
    }

    private sealed class Box : IDisposable
    {
        public Box(string directory, ManualTimeProvider time)
        {
            Control = ControlDatabase.Open(Path.Combine(directory, ControlDatabase.FileName));
            Logs = LogDatabase.Open(Path.Combine(directory, LogDatabase.FileName), time, NullLogger.Instance);
            Events = new EventStore(Logs, time);
            Mark = new EventJournalMark(Control, Logs, Events, time, NullLoggerFactory.Instance);
        }

        public ControlDatabase Control { get; }

        public LogDatabase Logs { get; }

        public EventStore Events { get; }

        public EventJournalMark Mark { get; }

        public void Dispose()
        {
            Mark.Dispose();
            Logs.Dispose();
            Control.Dispose();
        }
    }
}
