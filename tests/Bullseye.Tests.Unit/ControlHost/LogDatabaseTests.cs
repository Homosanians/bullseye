using System.Text;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class LogDatabaseTests
{
    [Fact]
    public void A_logs_file_that_is_not_a_database_is_set_aside_and_replaced()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        var logs = new CapturedLogs();
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.AddProvider(logs));
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        File.WriteAllText(path, new string('x', 4096), Encoding.ASCII);

        using (LogDatabase database = LogDatabase.Open(path, time, loggers.CreateLogger("test")))
        {
            using SqliteConnection connection = database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('events', 'audit', 'meta');";
            Assert.Equal(3L, command.ExecuteScalar());
        }

        string setAside = path + ".unusable-" + LogsHarness.Start.ToUnixTimeMilliseconds();
        Assert.Equal(new string('x', 4096), File.ReadAllText(setAside));
        CapturedLogs.Line line = Assert.Single(logs.Lines);
        Assert.Equal(LogLevel.Error, line.Level);
        Assert.Contains("unusable-", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_logs_file_of_a_newer_release_is_set_aside_too_and_not_written_to()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase first = LogDatabase.Open(path, time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance))
        {
            first.Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE meta SET value = '99' WHERE key = 'schema_version';";
                return command.ExecuteNonQuery();
            });
        }

        using LogDatabase second = LogDatabase.Open(path, time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.True(File.Exists(path + ".unusable-" + LogsHarness.Start.ToUnixTimeMilliseconds()));
        using SqliteConnection read = second.Connect();
        using SqliteCommand version = read.CreateCommand();
        version.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
        Assert.Equal(LogDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), version.ExecuteScalar());
    }

    [Fact]
    public void The_logs_database_runs_in_wal_with_normal_sync()
    {
        using var harness = new LogsHarness();

        using SqliteConnection connection = harness.Database.Connect();
        using SqliteCommand mode = connection.CreateCommand();
        mode.CommandText = "PRAGMA journal_mode;";
        using SqliteCommand sync = connection.CreateCommand();
        sync.CommandText = "PRAGMA synchronous;";

        Assert.Equal("wal", mode.ExecuteScalar());

        // 1 is NORMAL; 2 would be FULL, which the control database uses.
        Assert.Equal(1L, sync.ExecuteScalar());
    }

    [Fact]
    public void Migration_one_makes_the_events_and_audit_tables_and_their_indexes()
    {
        using var harness = new LogsHarness();

        using SqliteConnection connection = harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY name;";
        List<string> names = [];
        using (SqliteDataReader reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }
        }

        Assert.Equal(["audit", "audit_by_action", "audit_by_actor", "audit_by_actor_id", "audit_by_time", "events", "events_by_camera", "events_kinds", "events_open", "meta"], names);
        Assert.Equal(3, LogDatabase.SchemaVersion);
    }

    [Fact]
    public void A_second_opening_of_the_same_file_is_refused_while_the_first_is_open()
    {
        using var harness = new LogsHarness();

        Assert.Throws<IOException>(() => LogDatabase.Open(harness.Database.FilePath, harness.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
    }
}
