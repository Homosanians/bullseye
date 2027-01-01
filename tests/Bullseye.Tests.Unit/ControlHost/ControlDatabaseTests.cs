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

        Assert.Equal("6", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('meta', 'cameras', 'retired_camera_ids', 'settings', 'users', 'sessions');"));
        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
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

    [Theory]
    [InlineData("abc")]
    [InlineData("-3")]
    [InlineData("1.5")]
    [InlineData("")]
    [InlineData("99999999999999999999")]
    public void A_configuration_version_that_is_not_a_number_is_refused_and_never_read_as_zero(string stored)
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            Run(database, "INSERT INTO meta (key, value) VALUES ('config_version', '7');");
            using (SqliteConnection connection = database.Connect())
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "UPDATE meta SET value = $value WHERE key = 'config_version';";
                command.Parameters.AddWithValue("$value", stored);
                command.ExecuteNonQuery();
            }

            // Found while running: no number is handed out, and what is stored stays.
            Assert.Throws<InvalidDataException>(() => database.ConfigVersion);
            Assert.Throws<InvalidDataException>(() => database.Write((c, t) => database.NextConfigVersion(c, t)));
            Assert.Equal(stored, Scalar(database, "SELECT value FROM meta WHERE key = 'config_version';"));
        }

        byte[] before = File.ReadAllBytes(DatabasePath);
        string[] files = Directory.GetFiles(_directory.Path);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ControlDatabase.Open(DatabasePath));

        Assert.Contains("configuration version", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, TempDirectory.ReadShared(DatabasePath));
        Assert.Equal(files, Directory.GetFiles(_directory.Path));
    }

    [Fact]
    public void The_last_configuration_version_is_not_followed_by_a_smaller_one()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        Run(database, "INSERT INTO meta (key, value) VALUES ('config_version', '9223372036854775806');");

        Assert.Equal(long.MaxValue, database.Write((c, t) => database.NextConfigVersion(c, t)));
        Assert.Throws<InvalidDataException>(() => database.Write((c, t) => database.NextConfigVersion(c, t)));

        Assert.Equal(long.MaxValue, database.ConfigVersion);
    }

    [Fact]
    public void The_configuration_version_can_be_raised_to_a_floor_and_is_never_lowered_by_it()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(0, database.EnsureConfigVersionAtLeast(0));
        Assert.Equal(40, database.EnsureConfigVersionAtLeast(40));
        Assert.Equal(40, database.EnsureConfigVersionAtLeast(12));
        Assert.Equal(40, database.ConfigVersion);
        Assert.Equal(41, database.Write((c, t) => database.NextConfigVersion(c, t)));
        Assert.Throws<ArgumentOutOfRangeException>(() => database.EnsureConfigVersionAtLeast(-1));

        Run(database, "UPDATE meta SET value = 'forty' WHERE key = 'config_version';");
        Assert.Throws<InvalidDataException>(() => database.EnsureConfigVersionAtLeast(50));
        Assert.Equal("forty", Scalar(database, "SELECT value FROM meta WHERE key = 'config_version';"));
    }

    [Fact]
    public void Raising_the_floor_from_many_threads_beside_changes_never_takes_a_version_back()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        var seen = new System.Collections.Concurrent.ConcurrentBag<long>();

        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, thread =>
        {
            for (int i = 1; i <= 20; i++)
            {
                seen.Add(thread % 2 == 0
                    ? database.EnsureConfigVersionAtLeast(i * 10)
                    : database.Write((c, t) => database.NextConfigVersion(c, t)));
            }
        });

        // Four threads took twenty versions each, all different, and the floor of 200 was reached before or among them.
        Assert.InRange(database.ConfigVersion, 200, 280);
        Assert.Equal(database.ConfigVersion, seen.Max());
    }

    [Fact]
    public void On_unix_the_database_its_lock_and_its_backup_are_for_their_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            // There are no modes on Windows: files take the access rules of their directory.
            return;
        }

        ControlDatabase.Open(DatabasePath).Dispose();
        ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations, SecondMigration]).Dispose();

        const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(DatabasePath));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(DatabasePath + ".lock"));
        Assert.Equal(OwnerOnly, File.GetUnixFileMode(DatabasePath + $".v{ControlDatabase.SchemaVersion}.bak"));
    }

    [Fact]
    public void A_database_is_open_once_and_a_second_opening_fails_at_once_and_says_why()
    {
        using (ControlDatabase first = ControlDatabase.Open(DatabasePath))
        {
            long started = Environment.TickCount64;
            IOException error = Assert.Throws<IOException>(() => ControlDatabase.Open(DatabasePath));

            Assert.InRange(Environment.TickCount64 - started, 0, 5000);
            Assert.Contains(DatabasePath, error.Message, StringComparison.Ordinal);
            Assert.Contains("already open", error.Message, StringComparison.Ordinal);

            // The one that has it is not disturbed.
            Assert.Equal(1, first.Write((c, t) => first.NextConfigVersion(c, t)));
        }

        using ControlDatabase afterwards = ControlDatabase.Open(DatabasePath);
        Assert.Equal(1, afterwards.ConfigVersion);
    }

    [Fact]
    public void A_newer_database_that_is_not_in_log_mode_is_refused_with_every_byte_and_every_file_as_it_was()
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            Run(database, "UPDATE meta SET value = '99' WHERE key = 'schema_version';");
        }

        // As a newer release might leave it: not in write-ahead-log mode. Turning the log on would rewrite its header.
        string plain = new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString();
        using (var connection = new SqliteConnection(plain))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = DELETE;";
            Assert.Equal("delete", command.ExecuteScalar());
        }

        byte[] before = File.ReadAllBytes(DatabasePath);
        string[] files = Directory.GetFiles(_directory.Path);

        Assert.Throws<InvalidDataException>(() => ControlDatabase.Open(DatabasePath));

        Assert.Equal(before, TempDirectory.ReadShared(DatabasePath));
        Assert.Equal(files, Directory.GetFiles(_directory.Path));
    }

    [Fact]
    public void A_refused_database_in_log_mode_has_no_new_files_beside_it()
    {
        using (ControlDatabase database = ControlDatabase.Open(DatabasePath))
        {
            Run(database, "UPDATE meta SET value = '99' WHERE key = 'schema_version';");
        }

        string[] files = Directory.GetFiles(_directory.Path);

        Assert.Throws<InvalidDataException>(() => ControlDatabase.Open(DatabasePath));

        Assert.Equal(files, Directory.GetFiles(_directory.Path));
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
            Assert.Equal((ControlDatabase.SchemaVersion + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
            Assert.Equal("1", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'notes';"));
            Assert.Equal("{\"before\":true}", Scalar(database, "SELECT json FROM settings WHERE scope = 'global';"));
        }

        // The copy is a whole database of the old version, as it was before the migration.
        string backup = DatabasePath + $".v{ControlDatabase.SchemaVersion}.bak";
        Assert.Equal([backup], Directory.GetFiles(_directory.Path, "*.bak*"));
        string restored = Path.Combine(_directory.Path, "restored", ControlDatabase.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(restored)!);
        File.Copy(backup, restored);
        using ControlDatabase asItWas = ControlDatabase.Open(restored);
        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(asItWas, "SELECT value FROM meta WHERE key = 'schema_version';"));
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
        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'notes';"));
        Assert.Equal("1", Scalar(database, "SELECT COUNT(*) FROM settings;"));
    }

    [Fact]
    public void A_version_4_database_is_migrated_to_the_latest_and_keeps_its_users_cameras_and_settings()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(4)]))
        {
            Run(old, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u1', 'Ann', 'ann', 'x', 'Admin', 7);");
            Run(old, "INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ('c1', 'Door', 'M', 'X', '192.0.2.1', x'00', 9);");
            Run(old, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{}', 5);");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("|active|{\"kind\":\"allExcept\",\"cameras\":[]}|{\"kind\":\"noneExcept\",\"cameras\":[]}|0", Scalar(database, "SELECT permissions || '|' || status || '|' || view_scope || '|' || edit_scope || '|' || must_change_password FROM users WHERE id = 'u1';"));
        Assert.Equal("Ann|Admin|7", Scalar(database, "SELECT name || '|' || role || '|' || created_ms FROM users WHERE id = 'u1';"));
        Assert.Equal("Door|192.0.2.1|9", Scalar(database, "SELECT name || '|' || host || '|' || created_ms FROM cameras WHERE id = 'c1';"));
        Assert.Equal("{}|5", Scalar(database, "SELECT json || '|' || updated_ms FROM settings WHERE scope = 'global';"));
    }

    [Theory]
    [InlineData("server", """["motion"]""")]
    [InlineData("camera", """["camera_events"]""")]
    [InlineData("both", """["motion","camera_events"]""")]
    public void A_stored_motion_source_becomes_the_wake_setting_once_at_both_layers_and_the_old_key_is_dropped(string source, string wake)
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(10)]))
        {
            Run(old, $$"""INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"detection.enabled":true,"detection.motion_source":"{{source}}"}', 5);""");
            Run(old, $$"""INSERT INTO settings (scope, json, updated_ms, revision) VALUES ('camera:c1', '{"detection.motion_source":"{{source}}","detection.rate_fps":3}', 6, 4);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c2', '{"detection.rate_fps":2}', 7);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        foreach (string scope in new[] { "global", "camera:c1" })
        {
            Assert.Equal(wake, Scalar(database, $"SELECT json_extract(json, '$.\"detection.wake\"') FROM settings WHERE scope = '{scope}';")?.Replace(" ", string.Empty, StringComparison.Ordinal));
            Assert.Equal("0", Scalar(database, $"SELECT json_type(json, '$.\"detection.motion_source\"') IS NOT NULL FROM settings WHERE scope = '{scope}';"));
        }

        // The other keys stay, a touched layer takes a new revision, and a layer without the old key is left as it was.
        Assert.Equal("1|3|5", Scalar(database, "SELECT json_extract(json, '$.\"detection.enabled\"') || '|' || json_extract((SELECT json FROM settings WHERE scope = 'camera:c1'), '$.\"detection.rate_fps\"') || '|' || (SELECT revision FROM settings WHERE scope = 'camera:c1') FROM settings WHERE scope = 'global';"));
        Assert.Equal("""{"detection.rate_fps":2}|1""", Scalar(database, "SELECT json || '|' || revision FROM settings WHERE scope = 'camera:c2';"));
        Bullseye.Control.Domain.Settings.SettingsLayer read = Bullseye.Control.Domain.Settings.SettingsCodec.Parse(Scalar(database, "SELECT json FROM settings WHERE scope = 'camera:c1';"), new List<Bullseye.Control.Domain.Settings.SettingProblem>());
        Assert.Equal(System.Text.Json.JsonSerializer.Deserialize<string[]>(wake), read.DetectionWake);
    }

    [Fact]
    public void A_stored_motion_source_the_release_never_wrote_is_dropped_so_the_wake_setting_is_inherited()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(10)]))
        {
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c1', '{"detection.motion_source":"sometimes"}', 6);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal("{}", Scalar(database, "SELECT json FROM settings WHERE scope = 'camera:c1';"));
    }

    [Fact]
    public void Stored_event_days_become_the_days_mode_at_both_layers_and_the_alert_days_and_share_are_dropped()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(11)]))
        {
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"retention.strategy":"space","retention.event_days":90,"retention.alert_hq_days":7,"retention.event_share":40}', 5);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms, revision) VALUES ('camera:c1', '{"retention.event_days":5000,"retention.total_days":14}', 6, 4);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c2', '{"retention.event_days":null}', 7);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c3', '{"retention.event_share":60}', 7);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c4', '{"retention.total_days":3}', 8);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        string Json(string scope) => Scalar(database, $"SELECT json || '|' || revision FROM settings WHERE scope = '{scope}';")!;

        // A number is the days mode for both streams, at most 3650; "same as the total days" is off; the old keys are gone.
        Assert.Equal("""{"retention.strategy":"space","retention.event_mode":"days","retention.event_hq_days":90,"retention.event_lq_days":90}|3""", Json("global"));
        Assert.Equal("""{"retention.total_days":14,"retention.event_mode":"days","retention.event_hq_days":3650,"retention.event_lq_days":3650}|5""", Json("camera:c1"));
        Assert.Equal("""{"retention.event_mode":"off"}|2""", Json("camera:c2"));
        Assert.Equal("""{}|2""", Json("camera:c3"));
        Assert.Equal("""{"retention.total_days":3}|1""", Json("camera:c4"));

        // What is left reads back as settings, with nothing refused.
        var problems = new List<Bullseye.Control.Domain.Settings.SettingProblem>();
        Bullseye.Control.Domain.Settings.SettingsLayer global = Bullseye.Control.Domain.Settings.SettingsCodec.Parse(
            Scalar(database, "SELECT json FROM settings WHERE scope = 'global';")!, problems);
        Assert.Empty(problems);
        Assert.Equal((Bullseye.Control.Domain.Settings.RetentionEventMode.Days, 90, 90), (global.RetentionEventMode, global.RetentionEventHqDays, global.RetentionEventLqDays));
    }

    [Fact]
    public void A_stored_old_standard_is_never_rewritten_and_still_keeps_event_footage_with_continuous_footage()
    {
        // The built-in default became the share mode; a server that saved the old Standard keeps it.
        const string stored = """{"retention.event_mode":"off","retention.event_space_percent":20,"retention.event_quality":"split"}""";
        using (ControlDatabase first = ControlDatabase.Open(DatabasePath))
        {
            Run(first, $"INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{stored}', 5);");
            Run(first, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c1', '{"retention.event_mode":"off"}', 6);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(stored, Scalar(database, "SELECT json FROM settings WHERE scope = 'global';"));
        Assert.Equal("""{"retention.event_mode":"off"}""", Scalar(database, "SELECT json FROM settings WHERE scope = 'camera:c1';"));
        var problems = new List<Bullseye.Control.Domain.Settings.SettingProblem>();
        Bullseye.Control.Domain.Settings.SettingsLayer global = Bullseye.Control.Domain.Settings.SettingsCodec.Parse(stored, problems);
        Assert.Empty(problems);
        Bullseye.Control.Domain.Settings.EffectiveSettings resolved = Bullseye.Control.Domain.Settings.SettingsResolver.Resolve(
            Bullseye.Control.Domain.Settings.BuiltInDefaults.Settings, global, null).Settings;
        Assert.Equal(Bullseye.Control.Domain.Settings.RetentionEventMode.Off, resolved.RetentionEventMode);
    }

    [Fact]
    public void Automatic_aac_becomes_the_wanted_audio_codecs_at_its_own_layer_and_the_old_key_is_dropped()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(12)]))
        {
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"audio.auto_aac":true,"recording.audio":true}', 5);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms, revision) VALUES ('camera:c1', '{"audio.auto_aac":false,"retention.total_days":14}', 6, 4);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c2', '{"audio.auto_aac":true}', 7);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c3', '{"audio.auto_aac":"sometimes"}', 7);""");
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('camera:c4', '{"retention.total_days":3}', 8);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        string Json(string scope) => Scalar(database, $"SELECT json || '|' || revision FROM settings WHERE scope = '{scope}';")!;

        // On is ["AAC"]; a camera's own off stays its own, as an empty list, so a global on does not reach it; anything else is dropped.
        Assert.Equal("""{"recording.audio":true,"camera.prefer.audio_codecs":["AAC"]}|2""", Json("global"));
        Assert.Equal("""{"retention.total_days":14,"camera.prefer.audio_codecs":[]}|5""", Json("camera:c1"));
        Assert.Equal("""{"camera.prefer.audio_codecs":["AAC"]}|2""", Json("camera:c2"));
        Assert.Equal("""{}|2""", Json("camera:c3"));
        Assert.Equal("""{"retention.total_days":3}|1""", Json("camera:c4"));

        // What is left reads back as settings, with nothing refused, and the camera that was off stays off under the global on.
        var problems = new List<Bullseye.Control.Domain.Settings.SettingProblem>();
        Bullseye.Control.Domain.Settings.SettingsLayer global = Bullseye.Control.Domain.Settings.SettingsCodec.Parse(
            Scalar(database, "SELECT json FROM settings WHERE scope = 'global';")!, problems);
        Bullseye.Control.Domain.Settings.SettingsLayer camera = Bullseye.Control.Domain.Settings.SettingsCodec.Parse(
            Scalar(database, "SELECT json FROM settings WHERE scope = 'camera:c1';")!, problems);
        Assert.Empty(problems);
        Assert.Empty(Bullseye.Control.Domain.Settings.SettingsResolver.Resolve(Bullseye.Control.Domain.Settings.BuiltInDefaults.Settings, global, camera).Settings.PreferAudioCodecs);
        Assert.Equal(["AAC"], Bullseye.Control.Domain.Settings.SettingsResolver.Resolve(Bullseye.Control.Domain.Settings.BuiltInDefaults.Settings, global, null).Settings.PreferAudioCodecs);
    }

    [Fact]
    public void A_global_automatic_aac_that_was_off_leaves_the_wanted_audio_codecs_unset()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(12)]))
        {
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"audio.auto_aac":false}', 5);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal("{}|2", Scalar(database, "SELECT json || '|' || revision FROM settings WHERE scope = 'global';"));
    }

    [Fact]
    public void A_global_layer_whose_event_days_chose_fixed_days_before_the_strategy_existed_keeps_fixed_days()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(11)]))
        {
            Run(old, """INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{"retention.event_days":60}', 5);""");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal("days|days|60", Scalar(database, """SELECT json_extract(json, '$."retention.strategy"') || '|' || json_extract(json, '$."retention.event_mode"') || '|' || json_extract(json, '$."retention.event_lq_days"') FROM settings WHERE scope = 'global';"""));
    }

    [Fact]
    public void Version_5_has_every_table_of_phase_1b()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        string[] expected = ["invites", "notification_rules", "notification_scopes", "push_subscriptions", "deliveries", "mail_server", "cases", "case_clips", "share_links", "share_viewers"];
        foreach (string name in expected)
        {
            Assert.Equal("1", Scalar(database, $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{name}';"));
        }
    }

    [Fact]
    public void Deleting_a_user_removes_their_invites_rules_subscriptions_and_deliveries_and_keeps_their_cases()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        Run(database, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u1', 'Ann', 'ann', 'x', 'Admin', 0);");
        Run(database, "INSERT INTO invites (token_hash, user_id, created_ms, expires_ms) VALUES (x'01', 'u1', 0, 1);");
        Run(database, "INSERT INTO notification_rules (user_id, trigger, push, email) VALUES ('u1', 'motion', 1, 0);");
        Run(database, "INSERT INTO notification_scopes (user_id, cameras) VALUES ('u1', '[]');");
        Run(database, "INSERT INTO push_subscriptions (id, user_id, endpoint, p256dh, auth, label, created_ms) VALUES ('p1', 'u1', 'https://push.example/1', x'01', x'02', 'phone', 0);");
        Run(database, "INSERT INTO deliveries (event_id, phase, user_id, channel, state, created_ms) VALUES ('e1', 'start', 'u1', 'push', 'pending', 0);");
        Run(database, "INSERT INTO cases (id, title, owner_id, owner_name, created_ms, updated_ms) VALUES ('k1', 'Case', 'u1', 'Ann', 0, 0);");

        Run(database, "DELETE FROM users WHERE id = 'u1';");

        foreach (string table in new[] { "invites", "notification_rules", "notification_scopes", "push_subscriptions", "deliveries" })
        {
            Assert.Equal("0", Scalar(database, $"SELECT COUNT(*) FROM {table};"));
        }

        Assert.Equal("1", Scalar(database, "SELECT COUNT(*) FROM cases;"));
        Assert.Equal("1", Scalar(database, "SELECT owner_id IS NULL FROM cases WHERE id = 'k1';"));
        Assert.Equal("Ann", Scalar(database, "SELECT owner_name FROM cases WHERE id = 'k1';"));
    }

    [Fact]
    public void Two_e_mail_addresses_that_differ_only_in_case_are_one()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        Run(database, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms, email, email_key) VALUES ('u1', 'A', 'a', 'x', 'Admin', 0, 'Ann@Example.org', 'ann@example.org');");

        // Users without an address do not collide with each other.
        Run(database, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u3', 'C', 'c', 'x', 'Admin', 0);");
        Run(database, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u4', 'D', 'd', 'x', 'Admin', 0);");

        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms, email, email_key) VALUES ('u2', 'B', 'b', 'x', 'Admin', 0, 'ANN@example.org', 'ann@example.org');"));
    }

    [Fact]
    public void The_secret_label_is_the_one_the_plan_fixed()
    {
        Assert.Equal("mail-credential", Bullseye.Security.SecretPurposes.MailCredential);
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

    [Fact]
    public void A_database_of_version_6_gains_the_live_view_tables_and_keeps_everything_else()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(6)]))
        {
            Run(old, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u1', 'Ann', 'ANN', 'x', 'Admin', 7);");
            Run(old, "INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ('c1', 'Door', 'M', 'X', '192.0.2.1', x'00', 9);");
            Run(old, "INSERT INTO settings (scope, json, updated_ms) VALUES ('global', '{}', 5);");
            Assert.Equal("0", Scalar(old, "SELECT COUNT(*) FROM sqlite_master WHERE name IN ('live_views', 'live_view_slots', 'live_order');"));
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(ControlDatabase.Migrations.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("3", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('live_views', 'live_view_slots', 'live_order');"));
        Assert.Equal("1", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND name = 'live_views_owner_deleted';"));
        Assert.Equal("Ann|Admin|7", Scalar(database, "SELECT name || '|' || role || '|' || created_ms FROM users WHERE id = 'u1';"));
        Assert.Equal("Door|192.0.2.1|9", Scalar(database, "SELECT name || '|' || host || '|' || created_ms FROM cameras WHERE id = 'c1';"));
        Assert.Equal("{}|5", Scalar(database, "SELECT json || '|' || updated_ms FROM settings WHERE scope = 'global';"));
    }

    [Fact]
    public void A_database_of_version_39_gives_each_lists_filter_its_module_and_keeps_everything_else()
    {
        const string AllOfFilters = """
            SELECT group_concat(id || '|' || name || '|' || IFNULL(owner_user_id, '') || '|' || visibility || '|' || IFNULL(built_in, '') || '|' || conditions || '|' || revision
                || '|' || IFNULL(created_by, '') || '|' || created_ms || '|' || updated_ms || '|' || IFNULL(note, ''), char(10)) FROM (SELECT * FROM filters ORDER BY id);
            """;
        const string AllOfPlaces = "SELECT group_concat(user_id || '|' || filter_id || '|' || position, char(10)) FROM (SELECT * FROM filter_places ORDER BY filter_id);";
        const string AllOfLists = "SELECT group_concat(id || '|' || module || '|' || name || '|' || IFNULL(rule_id, ''), char(10)) FROM (SELECT * FROM lists ORDER BY id);";
        const string Hanging = """
            SELECT (SELECT group_concat(id || '|' || filter_id || '|' || channels || '|' || updated_ms) FROM subscriptions) || char(10)
                || (SELECT group_concat(id || '|' || filter_id || '|' || params) FROM filter_rules) || char(10) || (SELECT group_concat(filter_id) FROM filter_audiences);
            """;
        string filters, places, lists, hanging;
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(39)]))
        {
            Run(old, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u1', 'Ann', 'ann', 'x', 'Admin', 7);");
            Run(old, """
                INSERT INTO filters (id, name, owner_user_id, visibility, conditions, revision, created_by, created_ms, updated_ms, note) VALUES
                ('f-door', 'Family', NULL, 'public', '{"version":1,"all":[]}', 1, 'u1', 1, 1, NULL),
                ('f-face', 'Family 2', NULL, 'public', '{"version":1,"all":[{"kind":"list_match","lists":["l-face"]}]}', 3, 'u1', 2, 5, 'Kept'),
                ('f-own', 'My own', 'u1', 'private', '{"version":1,"all":[]}', 1, 'u1', 4, 4, NULL),
                ('f-plate', 'Banned', NULL, 'public', '{"version":1,"all":[{"kind":"list_match","lists":["l-plate"]}]}', 1, NULL, 3, 3, NULL);
                """);
            Run(old, """
                INSERT INTO lists (id, module, name, rule_id, created_ms) VALUES
                ('l-built', 'faces', 'Built', '00000000000000000000000000000001', 1), ('l-face', 'faces', 'Family', 'f-face', 1), ('l-gone', 'faces', 'Gone', 'f-gone', 1),
                ('l-none', 'faces', 'None', NULL, 1), ('l-own', 'faces', 'Own', 'f-own', 1), ('l-plate', 'plates', 'Banned', 'f-plate', 1);
                """);
            Run(old, "INSERT INTO filter_places (user_id, filter_id, position) VALUES ('u1', 'f-face', 7), ('u1', 'f-plate', 8);");
            Run(old, """
                INSERT INTO subscriptions (id, user_id, filter_id, channels, set_by, created_ms, updated_ms) VALUES ('s1', 'u1', 'f-face', '["push"]', 'self', 1, 1), ('s2', 'u1', 'f-door', '[]', 'self', 1, 1);
                """);
            Run(old, "INSERT INTO filter_rules (id, filter_id, kind, params, created_ms, updated_ms) VALUES ('r1', 'f-plate', 'urgency', '{}', 1, 1);");
            Run(old, "INSERT INTO filter_audiences (filter_id, audience, channels, updated_ms) VALUES ('f-plate', 'everyone', '[\"push\"]', 1);");
            filters = Scalar(old, AllOfFilters)!;
            places = Scalar(old, AllOfPlaces)!;
            lists = Scalar(old, AllOfLists)!;
            hanging = Scalar(old, Hanging)!;
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        // A list whose filter is gone, or that names a private or a built-in one, makes nothing a module's.
        Assert.Equal("f-face|faces,f-plate|plates", Scalar(database, "SELECT group_concat(id || '|' || module) FROM (SELECT * FROM filters WHERE module IS NOT NULL ORDER BY id);"));
        Assert.Equal(filters, Scalar(database, AllOfFilters));
        Assert.Equal(places, Scalar(database, AllOfPlaces));
        Assert.Equal(lists, Scalar(database, AllOfLists));
        Assert.Equal(hanging, Scalar(database, Hanging));
    }

    /// <summary>The columns both tables of tokens have, every row, as text.</summary>
    private static string AllOfTokens(string table) => $"""
        SELECT group_concat(id || '|' || name || '|' || hash || '|' || created_by || '|' || created_by_name || '|' || created || '|' || IFNULL(last_used, '-') || '|' || IFNULL(revoked, '-'), char(10))
        FROM (SELECT * FROM {table} ORDER BY id);
        """;

    private static string HashOf(string secret) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)));

    [Fact]
    public void Mode_tokens_become_access_tokens_with_both_mode_rights()
    {
        string tokens;
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(40)]))
        {
            // The name of the revoked one is used again: names are unique among the live ones only.
            Run(old, $"""
                INSERT INTO mode_tokens (id, name, hash, created_by, created_by_name, created, last_used, revoked) VALUES
                ('t-live', 'Door keypad', '{HashOf("live")}', 'u1', 'Ann', '2026-11-24T08:00:00.0000000+00:00', NULL, NULL),
                ('t-used', 'Gantry tablet', '{HashOf("used")}', 'u1', 'Ann', '2026-11-25T08:00:00.0000000+00:00', '2026-12-01T09:30:00.1234567+00:00', NULL),
                ('t-revoked', 'door keypad', '{HashOf("revoked")}', 'u2', 'Ben', '2026-11-23T08:00:00.0000000+00:00', '2026-11-23T09:00:00.0000000+00:00', '2026-11-24T07:00:00.0000000+00:00');
                """);
            tokens = Scalar(old, AllOfTokens("mode_tokens"))!;
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(3, tokens.Split('\n').Length);
        Assert.Equal(tokens, Scalar(database, AllOfTokens("access_tokens")));
        Assert.Equal("3", Scalar(database, "SELECT COUNT(*) FROM access_tokens WHERE rights = 24 AND cameras IS NULL AND expires IS NULL;"));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'mode_tokens';"));
    }

    [Fact]
    public void A_file_of_version_41_gains_the_added_modules_with_its_tokens_and_filters_as_they_were()
    {
        const string Tokens = """
            SELECT group_concat(id || '|' || name || '|' || hash || '|' || rights || '|' || IFNULL(cameras, '-') || '|' || created_by || '|' || created_by_name || '|' || created
                || '|' || IFNULL(expires, '-') || '|' || IFNULL(last_used, '-') || '|' || IFNULL(revoked, '-') || '|' || IFNULL(replaced_by, '-'), char(10))
            FROM (SELECT * FROM access_tokens ORDER BY id);
            """;
        const string Filters = """
            SELECT group_concat(id || '|' || name || '|' || visibility || '|' || IFNULL(built_in, '-') || '|' || IFNULL(module, '-') || '|' || conditions || '|' || revision || '|' || created_ms
                || '|' || updated_ms, char(10)) FROM (SELECT * FROM filters ORDER BY id);
            """;
        const string Mode = """
            SELECT id || '|' || schedule || '|' || manual_mode || '|' || manual_set_at || '|' || manual_hold || '|' || manual_by_kind || '|' || manual_by_id || '|' || manual_by_name
                || '|' || last_mode || '|' || last_reason || '|' || IFNULL(last_until, '-') FROM mode_state;
            """;
        string tokens, filters;
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(41)]))
        {
            Run(old, "INSERT INTO mode_state VALUES (1, '[]', 'away', 't0', 'indefinite', 'token', 't-all', 'Door keypad', 'away', 'manual_held', NULL);");
            Run(old, $"""
                INSERT INTO access_tokens (id, name, hash, rights, cameras, created_by, created_by_name, created, expires, last_used, revoked, replaced_by) VALUES
                ('t-all', 'Door keypad', '{HashOf("all")}', 24, NULL, 'u1', 'Ann', '2026-12-24T08:00:00.0000000+00:00', NULL, NULL, NULL, NULL),
                ('t-none', 'Hall panel', '{HashOf("none")}', 1, '[]', 'u1', 'Ann', '2026-12-25T08:00:00.0000000+00:00', '2027-12-25T08:00:00.0000000+00:00', '2026-12-26T08:00:00.0000000+00:00', NULL, 't-all'),
                ('t-gone', 'Old panel', '{HashOf("gone")}', 3, '["dune"]', 'u2', 'Ben', '2026-12-23T08:00:00.0000000+00:00', NULL, NULL, '2026-12-24T07:00:00.0000000+00:00', NULL);
                """);
            Run(old, """
                INSERT INTO filters (id, name, owner_user_id, visibility, module, conditions, revision, created_by, created_ms, updated_ms) VALUES
                ('f-night', 'Night visitors', NULL, 'public', NULL, '{"version":1,"all":[]}', 4, 'u1', 1, 2), ('f-plate', 'Known', NULL, 'public', 'plates', '{"version":1,"all":[]}', 1, NULL, 3, 3);
                """);
            tokens = Scalar(old, Tokens)!;
            filters = Scalar(old, Filters)!;
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(42, ControlDatabase.SchemaVersion);
        Assert.Equal("42", Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(3, tokens.Split('\n').Length);
        Assert.Contains("f-night|Night visitors", filters, StringComparison.Ordinal);
        Assert.Equal(tokens, Scalar(database, Tokens));
        Assert.Equal(filters, Scalar(database, Filters));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM added_modules;"));

        // The mode's row is as it was, and takes a module as who switched.
        Assert.Equal("1|[]|away|t0|indefinite|token|t-all|Door keypad|away|manual_held|-", Scalar(database, Mode));
        Run(database, "UPDATE mode_state SET manual_by_kind = 'module';");
        Assert.Throws<SqliteException>(() => Run(database, "UPDATE mode_state SET manual_by_kind = 'someone';"));
        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO mode_state (id) VALUES (2);"));
    }

    [Theory]
    [InlineData(40)]
    [InlineData(33)]
    public void A_file_without_mode_tokens_migrates(int version)
    {
        ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(version)]).Dispose();

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM access_tokens;"));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'mode_tokens';"));
    }

    [Fact]
    public void A_move_that_lost_a_row_changes_nothing()
    {
        string tokens;
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(40)]))
        {
            // A table made by hand, without the rule that a hash is there once: the new table cannot take both rows.
            Run(old, $"""
                DROP TABLE mode_tokens;
                CREATE TABLE mode_tokens (id TEXT PRIMARY KEY, name TEXT NOT NULL, hash TEXT NOT NULL, created_by TEXT NOT NULL, created_by_name TEXT NOT NULL,
                    created TEXT NOT NULL, last_used TEXT, revoked TEXT);
                INSERT INTO mode_tokens (id, name, hash, created_by, created_by_name, created) VALUES
                ('t-one', 'Door keypad', '{HashOf("one")}', 'u1', 'Ann', '2026-11-24T08:00:00.0000000+00:00'),
                ('t-same', 'Gantry tablet', '{HashOf("one")}', 'u1', 'Ann', '2026-11-25T08:00:00.0000000+00:00'),
                ('t-two', 'Hall panel', '{HashOf("two")}', 'u1', 'Ann', '2026-11-26T08:00:00.0000000+00:00');
                """);
            tokens = Scalar(old, AllOfTokens("mode_tokens"))!;
        }

        Assert.Throws<SqliteException>(() => ControlDatabase.Open(DatabasePath));

        using ControlDatabase asItWas = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(40)]);
        Assert.Equal("40", Scalar(asItWas, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(3, tokens.Split('\n').Length);
        Assert.Equal(tokens, Scalar(asItWas, AllOfTokens("mode_tokens")));
        Assert.Equal("0", Scalar(asItWas, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'access_tokens';"));
    }

    [Fact]
    public void A_move_that_leaves_a_row_behind_is_counted_and_undone()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(40)]))
        {
            Run(old, $"""
                INSERT INTO mode_tokens (id, name, hash, created_by, created_by_name, created) VALUES
                ('t-one', 'Door keypad', '{HashOf("one")}', 'u1', 'Ann', '2026-11-24T08:00:00.0000000+00:00'),
                ('t-two', 'Hall panel', '{HashOf("two")}', 'u1', 'Ann', '2026-11-26T08:00:00.0000000+00:00');
                """);
        }

        // The same move, made to miss a row and say nothing of it: only the count can tell.
        string move = ControlDatabase.Migrations[40];
        string losing = move.Replace("FROM mode_tokens;", "FROM mode_tokens LIMIT 1;", StringComparison.Ordinal);
        Assert.NotEqual(move, losing);
        SqliteException refused = Assert.Throws<SqliteException>(() => ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(40), losing]));

        Assert.Contains("CHECK", refused.Message, StringComparison.Ordinal);
        using ControlDatabase asItWas = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(40)]);
        Assert.Equal("2", Scalar(asItWas, "SELECT COUNT(*) FROM mode_tokens;"));
    }

    [Fact]
    public void A_public_filters_name_is_unique_among_peoples_filters_and_within_each_module()
    {
        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        static string Insert(string id, string name, string module, string visibility = "'public'", string owner = "NULL", string builtIn = "NULL") =>
            $"INSERT INTO filters (id, name, owner_user_id, visibility, built_in, module, conditions, created_ms, updated_ms) VALUES ('{id}', '{name}', {owner}, {visibility}, {builtIn}, {module}, '{{}}', 1, 1);";
        Run(database, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u1', 'Ann', 'ann', 'x', 'Admin', 7);");

        Run(database, Insert("a", "Family", "NULL"));
        Run(database, Insert("b", "Family", "'faces'"));
        Run(database, Insert("c", "Family", "'plates'"));

        Assert.Throws<SqliteException>(() => Run(database, Insert("d", "family", "NULL")));
        Assert.Throws<SqliteException>(() => Run(database, Insert("e", "FAMILY", "'faces'")));
        // A module's filter is everyone's and no built-in.
        Assert.Throws<SqliteException>(() => Run(database, Insert("f", "Own", "'faces'", "'private'", "'u1'")));
        Assert.Throws<SqliteException>(() => Run(database, Insert("g", "Built", "'faces'", builtIn: "'system:x'")));
    }

    [Fact]
    public void A_database_of_version_27_names_its_rules_urgency_keeps_every_value_and_every_mute()
    {
        // Priority becomes urgency, urgent becomes critical. Not a rebuild of alert_rules: a dropped table would take its mutes.
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(27)]))
        {
            Run(old, "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('u1', 'Ann', 'ann', 'x', 'Admin', 7);");
            Run(old, """
                INSERT INTO alert_rules (id, name, conditions, trigger, priority, push, cooldown_ms, position, updated_ms)
                VALUES ('r-door', 'Door', '{}', 'enters', 'urgent', 1, 60000, 0, 5), ('r-yard', 'Yard', '{}', 'stays', 'normal', 0, NULL, 1, 6);
                """);
            Run(old, "INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ('u1', 'r-door', 99);");
            Run(old, """
                INSERT INTO filters (id, name, owner_user_id, visibility, conditions, created_ms, updated_ms, note) VALUES
                ('v1', 'Mine', 'u1', 'private', '{}', 1, 1, 'Rule limit removed: open the Door filter instead. Urgent limit removed: urgent events have their own lane.'),
                ('v2', 'Calm', 'u1', 'private', '{}', 1, 1, 'Normal limit removed: urgent events have their own lane, the rest follow it.'),
                ('v3', 'Plain', 'u1', 'private', '{}', 1, 1, 'Rule limit removed: it left out Urgent door.');
                """);
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);

        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("r-door|Door|critical|1|60000|0,r-yard|Yard|normal|0||1", Scalar(database, """
            SELECT group_concat(id || '|' || name || '|' || urgency || '|' || push || '|' || IFNULL(cooldown_ms, '') || '|' || position, ',')
            FROM (SELECT * FROM alert_rules ORDER BY id);
            """));
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM pragma_table_info('alert_rules') WHERE name = 'priority';"));
        Assert.Equal("u1|r-door|99", Scalar(database, "SELECT user_id || '|' || rule_id || '|' || until_ms FROM rule_mutes;"));
        Assert.Throws<SqliteException>(() => Run(database, "UPDATE alert_rules SET urgency = 'urgent' WHERE id = 'r-yard';"));
        Run(database, "DELETE FROM alert_rules WHERE id = 'r-door';");
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM rule_mutes;"));

        // The notes users read say Critical; a rule's own name is left as it is.
        Assert.Equal(
            "Rule limit removed: open the Door filter instead. Critical limit removed: critical events have their own lane.|"
            + "Normal limit removed: critical events have their own lane, the rest follow it.|Rule limit removed: it left out Urgent door.",
            Scalar(database, "SELECT group_concat(note, '|') FROM (SELECT note FROM filters WHERE id IN ('v1', 'v2', 'v3') ORDER BY id);"));
    }

    [Fact]
    public void A_database_of_version_7_gains_the_camera_audio_table_whose_rows_go_with_their_camera()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(7)]))
        {
            Run(old, "INSERT INTO cameras (id, name, manufacturer, model, host, secret, created_ms) VALUES ('c1', 'Door', 'M', 'X', '192.0.2.1', x'00', 9);");
            Assert.Equal("0", Scalar(old, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'camera_audio';"));
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        Run(database, "INSERT INTO camera_audio (camera_id, facts_json, read_ms) VALUES ('c1', '{}', 11);");

        Assert.Equal(ControlDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal("Door|9", Scalar(database, "SELECT name || '|' || created_ms FROM cameras WHERE id = 'c1';"));
        Assert.Equal("{}|11", Scalar(database, "SELECT facts_json || '|' || read_ms FROM camera_audio WHERE camera_id = 'c1';"));
        Run(database, "DELETE FROM cameras WHERE id = 'c1';");
        Assert.Equal("0", Scalar(database, "SELECT COUNT(*) FROM camera_audio;"));
    }

    [Fact]
    public void A_database_of_version_8_keeps_its_retired_ids_with_no_name_and_takes_a_name_for_new_ones()
    {
        using (ControlDatabase old = ControlDatabase.Open(DatabasePath, [.. ControlDatabase.Migrations.Take(8)]))
        {
            Run(old, "INSERT INTO retired_camera_ids (id, retired_ms) VALUES ('nvt-3', 12);");
        }

        using ControlDatabase database = ControlDatabase.Open(DatabasePath);
        Run(database, "INSERT INTO retired_camera_ids (id, retired_ms, name) VALUES ('yard', 13, 'Yard');");

        Assert.Equal("12|1", Scalar(database, "SELECT retired_ms || '|' || (name IS NULL) FROM retired_camera_ids WHERE id = 'nvt-3';"));
        Assert.Equal("Yard", Scalar(database, "SELECT name FROM retired_camera_ids WHERE id = 'yard';"));
    }
}
