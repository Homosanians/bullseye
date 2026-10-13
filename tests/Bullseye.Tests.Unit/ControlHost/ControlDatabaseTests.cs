using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ControlDatabaseTests : IDisposable
{
    /// <summary>A second schema version that exists only in these tests: one more table.</summary>
    private const string SecondMigration = "CREATE TABLE notes (id TEXT PRIMARY KEY, body TEXT NOT NULL) WITHOUT ROWID;";

    private readonly TempDirectory _directory = new();

    private string DatabasePath => Path.Combine(_directory.Path, ControlDatabase.FileName);

    public void Dispose() => _directory.Dispose();

    private static string? Scalar(ControlDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }

    private static void Run(ControlDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_new_database_has_every_table_and_starts_at_configuration_version_zero()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal("5", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('meta', 'cameras', 'settings', 'users', 'sessions');"));
        Assert.Equal("1", Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("wal", Scalar(database, "PRAGMA journal_mode;"));
        Assert.Equal("1", Scalar(database, "PRAGMA foreign_keys;"));
        Assert.Equal(0, database.ConfigVersion);
    }

    [Fact]
    public void The_schema_version_of_this_release_is_the_number_of_its_migrations()
    {
        int migrations = ControlDatabase.Migrations.Count;

        Assert.Equal(ControlDatabase.SchemaVersion, migrations);
    }

    [Fact]
    public void Every_connection_waits_for_the_disk_on_commit_not_only_the_first()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        using SqliteConnection first = database.Connect();
        using SqliteConnection second = database.Connect();

        foreach (SqliteConnection connection in new[] { first, second })
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA synchronous;";

            // 2 is FULL. The level is a property of a connection, not of the file.
            Assert.Equal(2L, command.ExecuteScalar());
        }
    }

    [Fact]
    public void A_connection_that_comes_back_from_the_pool_is_told_again_to_wait_for_the_disk()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        using (SqliteConnection lowered = database.Connect())
        {
            using SqliteCommand command = lowered.CreateCommand();
            command.CommandText = "PRAGMA synchronous = OFF;";
            command.ExecuteNonQuery();
        }

        // The pool hands the same connection out again, with whatever was set on it.
        Assert.Equal("2", Scalar(database, "PRAGMA synchronous;"));
    }

    [Fact]
    public void The_configuration_version_only_grows_and_survives_a_restart()
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            using SqliteConnection connection = database.Connect();
            using SqliteTransaction transaction = connection.BeginTransaction();
            Assert.Equal(1, database.NextConfigVersion(connection, transaction));
            Assert.Equal(2, database.NextConfigVersion(connection, transaction));
            transaction.Commit();
        }

        using ControlDatabase again = ControlDatabase.Open(DatabasePath);
        Assert.Equal(2, again.ConfigVersion);
    }

    [Fact]
    public void A_version_that_was_rolled_back_was_never_taken()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        using (SqliteConnection connection = database.Connect())
        using (SqliteTransaction transaction = connection.BeginTransaction())
        {
            database.NextConfigVersion(connection, transaction);
            transaction.Rollback();
        }

        Assert.Equal(0, database.ConfigVersion);
    }

    [Fact]
    public void A_change_that_throws_takes_no_version_and_leaves_nothing_behind()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Throws<InvalidOperationException>(() => database.Write<int>((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{}', 0);";
            command.ExecuteNonQuery();
            database.NextConfigVersion(connection, transaction);
            throw new InvalidOperationException("the second half failed");
        }));

        Assert.Equal(0, database.ConfigVersion);
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM settings;"));
    }

    [Fact]
    public void Changes_from_many_threads_each_take_a_version_of_their_own()
    {
        const int Threads = 8;
        const int Each = 25;
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        var taken = new System.Collections.Concurrent.ConcurrentBag<long>();

        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, _ =>
        {
            for (int i = 0; i < Each; i++)
            {
                taken.Add(database.Write((connection, transaction) => database.NextConfigVersion(connection, transaction)));
                Assert.InRange(database.ConfigVersion, 1, Threads * Each);
            }
        });

        Assert.Equal(Enumerable.Range(1, Threads * Each).Select(i => (long)i), taken.Order());
        Assert.Equal(Threads * Each, database.ConfigVersion);
    }

    [Fact]
    public void Writers_that_bring_their_own_connection_wait_for_each_other_and_none_fails()
    {
        const int Threads = 6;
        const int Each = 10;
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        var taken = new System.Collections.Concurrent.ConcurrentBag<long>();

        // The way a store that does not go through Write makes a change: no lock of ours, only the database's.
        Parallel.For(0, Threads, new ParallelOptions { MaxDegreeOfParallelism = Threads }, _ =>
        {
            for (int i = 0; i < Each; i++)
            {
                using SqliteConnection connection = database.Connect();
                using SqliteTransaction transaction = connection.BeginTransaction();
                taken.Add(database.NextConfigVersion(connection, transaction));
                transaction.Commit();
            }
        });

        Assert.Equal(Enumerable.Range(1, Threads * Each).Select(i => (long)i), taken.Order());
    }

    [Fact]
    public void A_database_of_a_newer_release_is_refused_and_left_untouched()
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            Run(database, "UPDATE meta SET value = '99' WHERE key = 'schema_version';");
        }

        byte[] before = File.ReadAllBytes(DatabasePath);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ControlDatabase.Open(DatabasePath));

        Assert.Contains("99", error.Message, StringComparison.Ordinal);
        Assert.Contains("newer release", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, TempDirectory.ReadShared(DatabasePath));
        Assert.Empty(Directory.GetFiles(_directory.Path, "*.bak*"));
    }

    [Fact]
    public void A_schema_version_that_is_not_a_number_is_refused_and_not_taken_for_a_new_database()
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            Run(database, "UPDATE meta SET value = 'two' WHERE key = 'schema_version';");
        }

        byte[] before = File.ReadAllBytes(DatabasePath);

        Assert.Throws<InvalidDataException>(() => ControlDatabase.Open(DatabasePath));

        Assert.Equal(before, TempDirectory.ReadShared(DatabasePath));
    }

    [Fact]
    public void A_file_that_is_not_a_database_is_refused_and_left_as_it_is()
    {
        byte[] content = [.. Enumerable.Range(0, 4096).Select(i => (byte)(i * 7))];
        File.WriteAllBytes(DatabasePath, content);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ControlDatabase.Open(DatabasePath));

        Assert.Contains(DatabasePath, error.Message, StringComparison.Ordinal);
        Assert.Equal(content, TempDirectory.ReadShared(DatabasePath));
    }

    [Fact]
    public void Opening_a_database_of_this_release_again_makes_no_backup_and_keeps_what_is_in_it()
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            Run(database, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{}', 1);");
        }

        using ControlDatabase again = ControlDatabase.Open(DatabasePath);

        Assert.Equal("1", Scalar(again, "SELECT COUNT(*) FROM settings;"));
        Assert.Empty(Directory.GetFiles(_directory.Path, "*.bak*"));
    }

    [Fact]
    public void A_database_of_an_older_release_is_copied_and_then_brought_forward()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath))
        {
            Run(old, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{\"before\":true}', 1);");
        }

        using (ControlDatabase database = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations, SecondMigration]))
        {
            Assert.Equal("2", Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
            Assert.Equal("1", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'notes';"));
            Assert.Equal("{\"before\":true}", Scalar(database, "SELECT json FROM settings WHERE scope = 'global';"));
        }

        // The copy is a whole database of the old version, as it was before the migration.
        string backup = DatabasePath + ".v1.bak";
        Assert.Equal([backup], Directory.GetFiles(_directory.Path, "*.bak*"));
        string restored = Path.Combine(_directory.Path, "restored", ControlDatabase.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(restored)!);
        File.Copy(backup, restored);
        using ControlDatabase asItWas = ControlDatabase.Open(restored);
        Assert.Equal("1", Scalar(asItWas, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("0", Scalar(asItWas, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'notes';"));
        Assert.Equal("{\"before\":true}", Scalar(asItWas, "SELECT json FROM settings WHERE scope = 'global';"));
    }

    [Fact]
    public void A_migration_that_fails_leaves_the_old_version_whole()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath))
        {
            Run(old, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{}', 1);");
        }

        // The first statement works and the second cannot: both must be undone.
        string broken = SecondMigration + " INSERT INTO no_such_table (id) VALUES (1);";
        Assert.Throws<SqliteException>(() => ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations, broken]));

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        Assert.Equal("1", Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'notes';"));
        Assert.Equal("1", Scalar(database, "SELECT COUNT(*) FROM settings;"));
    }

    [Fact]
    public void Closing_one_database_leaves_another_open_database_working()
    {
        using ControlDatabase other = ControlDatabase.Open(Path.Combine(_directory.Path, "other", ControlDatabase.FileName));
        using SqliteConnection held = other.Connect();

        ControlDatabase.Open(DatabasePath).Dispose();

        using SqliteCommand command = held.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM cameras;";
        Assert.Equal(0L, command.ExecuteScalar());
    }
}
