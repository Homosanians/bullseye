using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The journal's last number, marked in the control database: a <c>logs.sqlite</c> put back from a copy is told at the next start and takes
/// another name, so that a number it gives again is never taken for the one a program has. Every start goes on far above the last number, so
/// one whose write was lost is not given again either.
/// </summary>
public sealed class EventJournalMarkTests : IDisposable
{
    private const long Ahead = EventJournalMark.Ahead;

    private readonly TempDirectory _directory = new();

    /// <summary>Before 1970 until a test sets it (<see cref="SetClock"/>), so that a start goes ahead from the last number alone.</summary>
    private readonly ManualTimeProvider _time = new(DateTimeOffset.UnixEpoch.AddDays(-1));
    private int _next;

    public void Dispose() => _directory.Dispose();

    private string Logs => Path.Combine(_directory.Path, LogDatabase.FileName);

    private string Copy => Path.Combine(_directory.Path, "copy.sqlite");

    private string Control => Path.Combine(_directory.Path, ControlDatabase.FileName);

    private string ControlCopy => Path.Combine(_directory.Path, "control-copy.sqlite");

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

    private void SetClock(DateTimeOffset now) => _time.StepWallClock(now - _time.GetUtcNow());

    private void PutBackTheCopy() => PutBack(Copy, Logs);

    private static void PutBack(string copy, string file)
    {
        File.Delete(file + "-wal");
        File.Delete(file + "-shm");
        File.Copy(copy, file, overwrite: true);
    }

    /// <summary>A copy of a database as it is now, while the box runs.</summary>
    private static void CopyTo(string file, SqliteConnection database)
    {
        using SqliteConnection connection = database;
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $file;";
        command.Parameters.AddWithValue("$file", file);
        command.ExecuteNonQuery();
    }

    private static int Do(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // The test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteNonQuery();
    }

    [Fact]
    public void Every_start_goes_on_far_above_the_last_number_and_marks_it()
    {
        (string name, long last) = Run(Start);
        Assert.Equal(Ahead, last);
        Run(box =>
        {
            Assert.Equal((name, 2 * Ahead), box.Events.Changes());
            Assert.Equal(2 * Ahead, box.Control.EventJournalMark());
            Write(box, 1);
            Assert.Equal((2 * Ahead) + 1, Assert.Single(box.Events.ChangedAfter(last, 10, live: true).Items).Change);
            return 0;
        });
    }

    [Fact]
    public void Numbers_whose_writes_were_lost_are_not_given_again()
    {
        (string name, long told) = Run(
            box =>
            {
                Write(box, 2);
                CopyTo(Copy, box.Logs.Connect());
                Write(box, 3);
                Assert.Equal(Ahead, box.Control.EventJournalMark());
                return box.Events.Changes();
            },
            stopCleanly: false);
        PutBackTheCopy();

        AllAfterTheRestartIsTold(name, told);
    }

    [Fact]
    public void Numbers_given_after_a_copy_of_both_databases_are_not_given_again_once_it_is_put_back()
    {
        (string name, long told) = Run(box =>
        {
            Write(box, 2);
            CopyTo(Copy, box.Logs.Connect());
            CopyTo(ControlCopy, box.Control.Connect());
            Write(box, 3);
            return box.Events.Changes();
        });
        PutBackTheCopy();
        PutBack(ControlCopy, Control);

        AllAfterTheRestartIsTold(name, told);
    }

    [Fact]
    public void Numbers_given_after_a_copy_older_than_the_last_start_are_not_given_again_once_it_is_put_back()
    {
        SetClock(LogsHarness.Start);
        Run(box =>
        {
            Write(box, 2);
            CopyTo(Copy, box.Logs.Connect());
            CopyTo(ControlCopy, box.Control.Connect());
            return 0;
        });
        _time.Advance(TimeSpan.FromHours(1));
        (string name, long told) = Run(box =>
        {
            Write(box, 5);
            return box.Events.Changes();
        });
        PutBackTheCopy();
        PutBack(ControlCopy, Control);
        _time.Advance(TimeSpan.FromHours(1));

        Run(box =>
        {
            Assert.Equal((name, _time.GetUtcNow().ToUnixTimeMilliseconds()), box.Events.Changes());
            Write(box, 7);
            Assert.Equal(7, box.Events.ChangedAfter(told, 100, live: true).Items.Count);
            return 0;
        });
    }

    [Theory]
    [InlineData(-3650)]
    [InlineData(null)]
    public void A_clock_that_stands_before_the_numbers_does_not_take_them_back(int? daysFromTheLastStart)
    {
        SetClock(LogsHarness.Start);
        (string name, long last) = Run(box =>
        {
            Write(box, 2);
            return box.Events.Changes();
        });
        Assert.Equal(LogsHarness.Start.ToUnixTimeMilliseconds() + 2, last);

        SetClock(daysFromTheLastStart is { } days ? LogsHarness.Start.AddDays(days) : DateTimeOffset.UnixEpoch);

        Assert.Equal((name, last + Ahead), Run(Start));
        Assert.Equal((name, last + (2 * Ahead)), Run(Start));
    }

    [Fact]
    public void A_clock_far_ahead_leaves_numbers_that_every_reader_holds_exactly_and_later_starts_go_on_from_them()
    {
        var far = new DateTimeOffset(9999, 1, 1, 0, 0, 0, TimeSpan.Zero);
        SetClock(far);
        (string name, long last) = Run(Start);
        Assert.Equal(far.ToUnixTimeMilliseconds(), last);

        SetClock(LogsHarness.Start);

        Assert.Equal((name, last + Ahead), Run(Start));
        Assert.Equal((name, last + (2 * Ahead)), Run(Start));
        Assert.True(last + (1_000_000 * Ahead) < 1L << 53, "A million more starts must still leave whole numbers a JSON reader holds exactly.");
    }

    /// <summary>A program that has the lost number <paramref name="told"/> gets every write of the next run, in the journal it knows.</summary>
    private void AllAfterTheRestartIsTold(string name, long told)
    {
        Assert.Equal(Ahead + 5, told);
        Run(box =>
        {
            Assert.Equal((name, (2 * Ahead) + 2), box.Events.Changes());
            Write(box, 7);
            EventPage page = box.Events.ChangedAfter(told, 100, live: true);
            Assert.Equal(Enumerable.Range(3, 7).Select(n => (2 * Ahead) + n), page.Items.Select(item => item.Change));
            return 0;
        });
    }

    [Fact]
    public void A_journal_that_lost_the_numbers_it_went_ahead_becomes_another_journal()
    {
        string name = Run(box =>
        {
            Write(box, 2);
            return box.Events.Changes().Journal;
        });
        File.Copy(Logs, Copy);
        Assert.Equal((name, (2 * Ahead) + 2), Run(Start, stopCleanly: false));
        PutBackTheCopy();

        (string other, long last) = Run(Start);

        Assert.NotEqual(name, other);
        Assert.Equal((3 * Ahead) + 2, last);
    }

    [Fact]
    public void Numbers_that_cannot_go_ahead_do_not_stop_the_start()
    {
        using var box = new Box(_directory.Path, _time);
        Write(box, 3);
        string name = box.Events.Changes().Journal;
        box.Logs.Write((connection, transaction) =>
            Do(connection, transaction, "CREATE TRIGGER no_numbers BEFORE UPDATE ON event_changes BEGIN SELECT RAISE(ABORT, 'no'); END;"));

        box.Mark.Settle();
        Assert.Equal((name, 3L), box.Events.Changes());
        Assert.Equal(3, box.Control.EventJournalMark());
        Assert.Contains("could not go ahead", box.Log.Text, StringComparison.Ordinal);

        box.Logs.Write((connection, transaction) => Do(connection, transaction, "DROP TRIGGER no_numbers;"));
        box.Mark.Settle();
        Assert.Equal((name, Ahead + 3), box.Events.Changes());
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
            Assert.Equal((name, (2 * Ahead) + 3), box.Events.Changes());
            Write(box, 4);
            return 0;
        });
        PutBackTheCopy();

        (string other, long last) = Run(Start);

        Assert.NotEqual(name, other);
        Assert.Matches("^[0-9a-f]{32}$", other);

        // It goes on above the mark: below it, the next start would take it for an older one again, and end every cursor again.
        Assert.Equal((3 * Ahead) + 7, last);
        Assert.Equal((other, (4 * Ahead) + 7), Run(Start));
        Run(box =>
        {
            Write(box, 1);
            Assert.Equal((5 * Ahead) + 8, Assert.Single(box.Events.ChangedAfter(last, 10, live: true).Items).Change);
            return 0;
        });
        Assert.Equal((other, (6 * Ahead) + 8), Run(Start));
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

        Assert.Equal((name, (5 * Ahead) + 5), Run(Start));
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
        Assert.Equal((3 * Ahead) + 5, last);
        Assert.Equal((made, (4 * Ahead) + 5), Run(Start));

        PutBackTheCopy();
        (string back, last) = Run(Start);
        Assert.NotEqual(name, back);
        Assert.NotEqual(made, back);
        Assert.Equal((5 * Ahead) + 5, last);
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

        Assert.Equal(Ahead + 3, Run(box =>
        {
            Assert.NotNull(box.Logs.Problem);
            _time.Advance(EventJournalMark.Every * 2);
            return box.Control.EventJournalMark();
        }));

        File.WriteAllBytes(Logs, whole);
        Assert.Equal((2 * Ahead) + 3, Run(Start).Last);
    }

    [Fact]
    public void The_mark_is_raised_at_the_start_once_an_hour_and_at_the_stop()
    {
        Run(
            box =>
            {
                Write(box, 1);
                Assert.Equal(Ahead, box.Control.EventJournalMark());
                _time.Advance(EventJournalMark.Every);
                Assert.Equal(Ahead + 1, box.Control.EventJournalMark());
                Write(box, 2);
                Assert.Equal(Ahead + 1, box.Control.EventJournalMark());
                _time.Advance(EventJournalMark.Every);
                Assert.Equal(Ahead + 3, box.Control.EventJournalMark());
                Write(box, 1);
                return 0;
            },
            stopCleanly: false);

        Run(box =>
        {
            Assert.Equal((2 * Ahead) + 4, box.Control.EventJournalMark());
            Write(box, 1);
            return 0;
        });

        using ControlDatabase control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        Assert.Equal((2 * Ahead) + 5, control.EventJournalMark());
    }

    [Fact]
    public void A_mark_that_cannot_be_written_does_not_stop_the_start()
    {
        using var box = new Box(_directory.Path, _time);
        Write(box, 3);
        box.Control.Write((connection, transaction) =>
            Do(connection, transaction, "CREATE TRIGGER no_mark BEFORE INSERT ON meta BEGIN SELECT RAISE(ABORT, 'no'); END;"));

        box.Mark.Settle();
        Assert.Equal(0, box.Control.EventJournalMark());

        box.Control.Write((connection, transaction) => Do(connection, transaction, "DROP TRIGGER no_mark;"));
        box.Mark.Settle();
        Assert.Equal((2 * Ahead) + 3, box.Control.EventJournalMark());
    }

    /// <summary>
    /// The run that could not rename it writes past the mark: whether it then ends without a word, after an hour or cleanly, the next start
    /// must still find the journal older.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task An_older_journal_that_cannot_be_renamed_does_not_stop_the_start_and_the_next_start_renames_it(bool anHour, bool stopCleanly)
    {
        string name = Run(box =>
        {
            Write(box, 3);
            CopyTo(Copy, box.Logs.Connect());
            Write(box, 4);
            return box.Events.Changes().Journal;
        });
        PutBackTheCopy();
        using (var box = new Box(_directory.Path, _time))
        {
            RefuseANewName(box);

            box.Mark.Settle();

            Assert.Equal((name, Ahead + 3), box.Events.Changes());
            Assert.Contains("could not be given another name", box.Log.Text, StringComparison.Ordinal);
            await box.Mark.StartAsync(CancellationToken.None);
            Write(box, 10);
            if (anHour)
            {
                _time.Advance(EventJournalMark.Every);
                Write(box, 10);
            }

            if (stopCleanly)
            {
                await box.Mark.StopAsync(CancellationToken.None);
            }

            AllowANewName(box);
        }

        string other = Run(Start).Journal;

        Assert.NotEqual(name, other);
        Assert.Equal(other, Run(Start).Journal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("many")]
    [InlineData("-4")]
    [InlineData("9223372036854775808")]
    public void A_mark_that_is_no_number_makes_another_journal_and_a_fresh_mark(string broken)
    {
        string name = Run(box =>
        {
            Write(box, 3);
            return box.Events.Changes().Journal;
        });
        BreakTheMark(broken);

        string other = Run(box =>
        {
            (string journal, long last) = box.Events.Changes();
            Assert.Equal((2 * Ahead) + 3, last);
            Assert.Equal(last, box.Control.EventJournalMark());
            Assert.Contains("is not a number", box.Log.Text, StringComparison.Ordinal);
            return journal;
        });

        Assert.NotEqual(name, other);
        Assert.Equal((other, (3 * Ahead) + 3), Run(Start));
    }

    [Fact]
    public async Task With_a_mark_that_is_no_number_and_a_name_that_cannot_be_written_the_next_start_renames_the_journal()
    {
        string name = Run(Start).Journal;
        BreakTheMark("many");
        using (var box = new Box(_directory.Path, _time))
        {
            RefuseANewName(box);

            box.Mark.Settle();
            await box.Mark.StopAsync(CancellationToken.None);

            Assert.Equal((name, Ahead), box.Events.Changes());
            AllowANewName(box);
        }

        string other = Run(Start).Journal;

        Assert.NotEqual(name, other);
        Assert.Equal(other, Run(Start).Journal);
    }

    private static void RefuseANewName(Box box) => box.Logs.Write((connection, transaction) =>
        Do(connection, transaction, "CREATE TRIGGER no_name BEFORE UPDATE OF journal ON event_changes BEGIN SELECT RAISE(ABORT, 'no'); END;"));

    private static void AllowANewName(Box box) => box.Logs.Write((connection, transaction) => Do(connection, transaction, "DROP TRIGGER no_name;"));

    private void BreakTheMark(string value)
    {
        using ControlDatabase control = ControlDatabase.Open(Control);
        Assert.Equal(1, control.Write((connection, transaction) =>
            Do(connection, transaction, $"UPDATE meta SET value = '{value}' WHERE key = 'event_journal_mark';")));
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
        SetClock(LogsHarness.Start);
        await using WebApplication app = ControlApp.Build(
            options,
            builder =>
            {
                ControlHostFixture.UseTestServerWithoutNetwork(builder);
                builder.Services.AddSingleton<TimeProvider>(_time);
            },
            TextWriter.Null);

        (string other, long last) = app.Services.GetRequiredService<EventStore>().Changes();
        Assert.NotEqual(name, other);
        Assert.Equal(LogsHarness.Start.ToUnixTimeMilliseconds(), last);
    }

    private sealed class Box : IDisposable
    {
        private readonly ILoggerFactory _loggers;

        public Box(string directory, ManualTimeProvider time)
        {
            _loggers = LoggerFactory.Create(builder => builder.AddProvider(Log));
            Control = ControlDatabase.Open(Path.Combine(directory, ControlDatabase.FileName));
            Logs = LogDatabase.Open(Path.Combine(directory, LogDatabase.FileName), time, NullLogger.Instance);
            Events = new EventStore(Logs, time);
            Mark = new EventJournalMark(Control, Logs, Events, time, _loggers);
        }

        public CapturedLogs Log { get; } = new();

        public ControlDatabase Control { get; }

        public LogDatabase Logs { get; }

        public EventStore Events { get; }

        public EventJournalMark Mark { get; }

        public void Dispose()
        {
            Mark.Dispose();
            Logs.Dispose();
            Control.Dispose();
            _loggers.Dispose();
        }
    }
}
