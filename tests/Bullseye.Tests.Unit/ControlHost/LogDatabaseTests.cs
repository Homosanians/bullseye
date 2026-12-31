using System.Text;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class LogDatabaseTests
{
    // The logs hold the owner's face vectors, verdicts, the tier-2 queue, splits and negatives (architecture review, 2026-12-02). The
    // invariants below hold for every refusal: the file keeps every byte, nothing beside it is renamed or made, and nothing is deleted.

    [Fact]
    public void A_logs_file_that_is_not_a_database_is_kept_as_it_is_and_refused()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        var logs = new CapturedLogs();
        using ILoggerFactory loggers = LoggerFactory.Create(builder => builder.AddProvider(logs));
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        File.WriteAllText(path, new string('x', 4096), Encoding.ASCII);
        byte[] before = File.ReadAllBytes(path);

        using (LogDatabase database = LogDatabase.Open(path, time, loggers.CreateLogger("test")))
        {
            Assert.Contains("not a database", database.Problem, StringComparison.Ordinal);
            Assert.Throws<LogDatabaseRefusedException>(() => database.Connect().Dispose());
            Assert.Throws<LogDatabaseRefusedException>(() => database.Write((_, _) => 0));
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        AssertOnlyTheFileAndItsLock(directory.Path);
        CapturedLogs.Line line = Assert.Single(logs.Lines);
        Assert.Equal(LogLevel.Error, line.Level);
    }

    [Fact]
    public void A_logs_file_of_a_newer_release_is_never_renamed_deleted_or_written()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase first = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            InsertRows(first, 4);
            Run(first, "UPDATE meta SET value = '99' WHERE key = 'schema_version';");
        }

        byte[] before = File.ReadAllBytes(path);

        // Twice: a second start finds what the first left, and leaves it too.
        for (int start = 0; start < 2; start++)
        {
            using LogDatabase second = LogDatabase.Open(path, time, NullLogger.Instance);
            Assert.Contains("schema version 99", second.Problem, StringComparison.Ordinal);
            Assert.Throws<LogDatabaseRefusedException>(() => second.Connect().Dispose());
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        AssertOnlyTheFileAndItsLock(directory.Path);
        Assert.Equal(4L, RawScalar(path, "SELECT COUNT(*) FROM events;"));
    }

    [Fact]
    public void A_logs_file_whose_version_is_not_a_number_is_kept_as_it_is_and_refused()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase first = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            InsertRows(first, 2);
            Run(first, "UPDATE meta SET value = 'seven' WHERE key = 'schema_version';");
        }

        byte[] before = File.ReadAllBytes(path);

        using (LogDatabase second = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.NotNull(second.Problem);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        AssertOnlyTheFileAndItsLock(directory.Path);
    }

    [Fact]
    public void A_missing_logs_file_is_made_and_no_copy_is_taken_of_a_new_or_current_one()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase made = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.Null(made.Problem);
            InsertRows(made, 1);
        }

        using (LogDatabase again = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.Null(again.Problem);
            Assert.Equal(1L, Scalar(again, "SELECT COUNT(*) FROM events;"));
        }

        Assert.Empty(Directory.GetFiles(directory.Path, "*.bak*"));
    }

    [Fact]
    public void The_copy_is_taken_before_migrating_and_holds_the_old_version_and_every_row()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 4);
        }

        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.Null(database.Problem);
            Assert.Equal(4L, Scalar(database, "SELECT COUNT(*) FROM events;"));
        }

        string copy = path + ".v3.bak";
        Assert.True(File.Exists(copy));
        Assert.Equal("3", RawScalar(copy, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(4L, RawScalar(copy, "SELECT COUNT(*) FROM events;"));

        // Migration four made the objects table: the copy is from before it.
        Assert.Equal(0L, RawScalar(copy, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'objects';"));
        Assert.False(File.Exists(copy + ".tmp"));
    }

    [Fact]
    public void A_failed_migration_rolls_back_keeps_every_row_and_keeps_the_copy()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 5);
        }

        byte[] before = File.ReadAllBytes(path);

        // Migration four is real and runs; the fifth fails half way, after a statement that would delete the rows.
        IReadOnlyList<string> failing = [.. LogDatabase.Migrations.Take(4), "DELETE FROM events; CREATE TABLE broken (;"];
        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance, failing))
        {
            Assert.Contains("migration", database.Problem, StringComparison.OrdinalIgnoreCase);
            Assert.Throws<LogDatabaseRefusedException>(() => database.Connect().Dispose());
        }

        // Undone whole: the file has every byte it had (review of PR 571).
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal("3", RawScalar(path, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(5L, RawScalar(path, "SELECT COUNT(*) FROM events;"));
        Assert.Equal(0L, RawScalar(path, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'objects';"));
        Assert.Equal(5L, RawScalar(path + ".v3.bak", "SELECT COUNT(*) FROM events;"));
        Assert.Empty(Directory.GetFiles(directory.Path, "*.unusable-*"));
    }

    [Fact]
    public void Without_the_space_for_a_copy_the_migration_is_refused_and_the_file_is_left_as_it_is()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 3);
        }

        byte[] before = File.ReadAllBytes(path);

        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance, LogDatabase.Migrations, _ => 0))
        {
            Assert.Contains("space", database.Problem, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        AssertOnlyTheFileAndItsLock(directory.Path);
    }

    [Fact]
    public void Old_copies_beyond_two_go_oldest_first_and_nothing_but_copies_is_deleted()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(4)]))
        {
            InsertRows(old, 2);
        }

        foreach (int version in new[] { 1, 2, 3 })
        {
            string copy = path + FormattableString.Invariant($".v{version}.bak");
            File.WriteAllText(copy, "copy " + version);
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddHours(version - 10));
        }

        string[] others =
        [
            Path.Combine(directory.Path, "control.sqlite.v1.bak"),
            path + ".v2.bak.tmp",
            path + ".v1.bak.keep",
            path + ".vX.bak",
            path + ".unusable-1",
            Path.Combine(directory.Path, "other-" + LogDatabase.FileName + ".v1.bak"),
        ];
        foreach (string other in others)
        {
            File.WriteAllText(other, "not ours to delete");
        }

        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.Null(database.Problem);
            Assert.Equal(2L, Scalar(database, "SELECT COUNT(*) FROM events;"));
        }

        Assert.Equal(2, LogDatabase.BackupsKept);
        Assert.False(File.Exists(path + ".v1.bak"));
        Assert.False(File.Exists(path + ".v2.bak"));
        Assert.Equal("copy 3", File.ReadAllText(path + ".v3.bak"));
        Assert.Equal(2L, RawScalar(path + ".v4.bak", "SELECT COUNT(*) FROM events;"));
        foreach (string other in others)
        {
            Assert.Equal("not ours to delete", File.ReadAllText(other));
        }
    }

    [Fact]
    public void A_refused_open_deletes_no_copy()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase first = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Run(first, "UPDATE meta SET value = '99' WHERE key = 'schema_version';");
        }

        foreach (int version in new[] { 1, 2, 3, 4 })
        {
            File.WriteAllText(path + FormattableString.Invariant($".v{version}.bak"), "copy " + version);
        }

        using (LogDatabase refused = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.NotNull(refused.Problem);
        }

        Assert.Equal(4, Directory.GetFiles(directory.Path, LogDatabase.FileName + ".v*.bak").Length);
    }

    [Fact]
    public void The_copy_just_taken_stays_when_older_copies_hold_higher_versions()
    {
        // Review of PR 571: v20 and v21 copies are there and a v15 file was put back; its migration's copy is the newest written, and stays.
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(15)]))
        {
            InsertRows(old, 3);
        }

        foreach ((int version, int hoursAgo) in new[] { (20, 48), (21, 24) })
        {
            string copy = path + FormattableString.Invariant($".v{version}.bak");
            File.WriteAllText(copy, "copy " + version);
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddHours(-hoursAgo));
        }

        using (LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance))
        {
            Assert.Null(database.Problem);
        }

        Assert.Equal(3L, RawScalar(path + ".v15.bak", "SELECT COUNT(*) FROM events;"));
        Assert.Equal("copy 21", File.ReadAllText(path + ".v21.bak"));
        Assert.False(File.Exists(path + ".v20.bak"));
    }

    [Fact]
    public void A_logs_file_a_crash_left_open_is_read_through_its_log_and_a_newer_one_is_kept_as_it_is()
    {
        // The version is only in the log a crash left beside the file: the look reads it there, and refuses without writing either.
        using var directory = new TempDirectory();
        string crashed = CrashedWithLog(directory.Path, "UPDATE meta SET value = '99' WHERE key = 'schema_version';");
        byte[] file = File.ReadAllBytes(crashed);
        byte[] log = File.ReadAllBytes(crashed + "-wal");

        using (LogDatabase database = LogDatabase.Open(crashed, new ManualTimeProvider(LogsHarness.Start), NullLogger.Instance))
        {
            Assert.Contains("schema version 99", database.Problem, StringComparison.Ordinal);
        }

        Assert.Equal(file, File.ReadAllBytes(crashed));
        Assert.Equal(log, File.ReadAllBytes(crashed + "-wal"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(crashed)!, "*.bak*"));
    }

    [Fact]
    public void A_logs_file_a_crash_left_open_is_copied_with_the_rows_of_its_log_before_its_migration()
    {
        using var directory = new TempDirectory();
        string crashed = CrashedWithLog(directory.Path, FormattableString.Invariant(
            $"INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms) VALUES ('{7:x12}0000000000000000', 'system', 'camera_offline', 'gate', 'warning', 7, 8, 'm', '{{}}', 7);"));

        using (LogDatabase database = LogDatabase.Open(crashed, new ManualTimeProvider(LogsHarness.Start), NullLogger.Instance))
        {
            Assert.Null(database.Problem);
            Assert.Equal(3L, Scalar(database, "SELECT COUNT(*) FROM events;"));
        }

        Assert.Equal(3L, RawScalar(crashed + ".v3.bak", "SELECT COUNT(*) FROM events;"));
    }

    [Fact]
    public void No_refusal_names_the_data_directory()
    {
        // Review of PR 571: the reason reaches health; the path is in the Error line only.
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 1);
        }

        List<string?> problems = [];
        using (LogDatabase failed = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(4), "CREATE TABLE broken (;"]))
        {
            problems.Add(failed.Problem);
        }

        using (LogDatabase full = LogDatabase.Open(path, time, NullLogger.Instance, LogDatabase.Migrations, _ => 0))
        {
            problems.Add(full.Problem);
        }

        string corrupt = Path.Combine(directory.Path, "corrupt-" + LogDatabase.FileName);
        File.WriteAllText(corrupt, new string('x', 4096), Encoding.ASCII);
        using (LogDatabase unreadable = LogDatabase.Open(corrupt, time, NullLogger.Instance))
        {
            problems.Add(unreadable.Problem);
        }

        Assert.All(problems, problem =>
        {
            Assert.NotNull(problem);
            Assert.DoesNotContain(directory.Path, problem, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>
    /// A version-3 logs file as a crash leaves it: <paramref name="sql"/> committed to its log and never folded into the file, the
    /// file, its log and the log's index copied while the connection was open. Returns the copy's path, in a directory of its own.
    /// </summary>
    private static string CrashedWithLog(string directory, string sql)
    {
        string live = Path.Combine(directory, "live", LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(live, new ManualTimeProvider(LogsHarness.Start), NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 2);
        }

        string crashed = Path.Combine(directory, "crashed", LogDatabase.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(crashed)!);
        var builder = new SqliteConnectionStringBuilder { DataSource = live, Pooling = false };
        using (var connection = new SqliteConnection(builder.ToString()))
        {
            connection.Open();
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA wal_autocheckpoint = 0; " + sql;
                command.ExecuteNonQuery();
            }

            foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                using var from = new FileStream(live + suffix, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = new FileStream(crashed + suffix, FileMode.CreateNew, FileAccess.Write);
                from.CopyTo(to);
            }
        }

        Assert.True(new FileInfo(crashed + "-wal").Length > 0);
        return crashed;
    }

    /// <summary>The database and its lock file, and nothing else: no file set aside, no copy, no log left beside it.</summary>
    private static void AssertOnlyTheFileAndItsLock(string directory) =>
        Assert.Equal(
            [LogDatabase.FileName, LogDatabase.FileName + ".lock"],
            Directory.GetFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    /// <summary>A value read straight from a closed file, apart from any <see cref="LogDatabase"/>, without the means to change it or make a file beside it.</summary>
    private static object? RawScalar(string file, string sql)
    {
        var builder = new SqliteConnectionStringBuilder { DataSource = new Uri(file).AbsoluteUri + "?immutable=1", Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        using var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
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

        Assert.Equal(
            [
                "alert_marks", "alert_marks_by_user",
                "alert_matches", "alert_matches_by_camera", "alert_matches_by_event", "alert_matches_by_rule", "alert_matches_by_time", "alert_matches_by_urgency",
                "audit", "audit_by_action", "audit_by_actor", "audit_by_actor_id", "audit_by_time",
                "embeddings", "embeddings_by_kind", "embeddings_by_module_time", "embeddings_by_owner", "embeddings_from_sub",
                "enrichment_text_rows", "enrichment_texts", "enrichment_texts_add", "enrichment_texts_config", "enrichment_texts_content",
                "enrichment_texts_data", "enrichment_texts_docsize", "enrichment_texts_drop", "enrichment_texts_idx",
                "enrichments", "enrichments_by_crop", "enrichments_by_key", "enrichments_by_module", "enrichments_by_object",
                "event_changes",
                "event_verdicts", "event_verdicts_critical",
                "events", "events_by_camera", "events_by_camera_type", "events_by_type", "events_cameras", "events_changes", "events_kinds", "events_live_changes", "events_open",
                "faces_group_splits", "faces_group_splits_by_object", "faces_group_splits_with_objects",
                "faces_matched_samples", "faces_matched_samples_by_identity", "faces_matched_samples_with_objects",
                "faces_not_person", "faces_not_person_by_identity", "faces_not_person_with_objects",
                "mask_changes", "meta",
                "notice_log", "notice_log_by_subscription", "notice_log_by_time", "notice_log_by_user",
                "object_links", "object_links_by_b",
                "objects", "objects_by_camera", "objects_by_event", "objects_by_label", "objects_by_review_item", "objects_long_detector", "objects_open", "objects_open_detector",
                "recheck_counts",
                "review_items", "review_items_by_camera",
                "seen_kinds",
                "skipped_spans", "skipped_spans_by_camera", "skipped_spans_by_job",
                "smart_search_scenes", "smart_search_scenes_by_camera", "smart_search_scenes_by_end", "smart_search_text_vectors", "smart_search_text_vectors_by_use",
                "tier2_catchup", "tier2_catchup_by_hour", "tier2_catchup_by_owner", "tier2_jobs", "tier2_jobs_by_object", "tier2_jobs_by_reindex", "tier2_jobs_turn", "tier2_usage", "tier2_usage_by_module",
                "wrong_detections", "wrong_detections_by_alert",
            ],
            names);
        Assert.Equal(33, LogDatabase.SchemaVersion);
    }

    [Fact]
    public void The_urgency_migration_names_matches_and_verdicts_by_urgency_and_keeps_every_value()
    {
        // Priority becomes urgency and urgent becomes critical, in the matches and the verdicts; a verdict's urgent filters are
        // its critical ones. Every row stays, with every other value.
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(15)]))
        {
            Run(old, """
                INSERT INTO alert_matches (id, rule_id, rule_name, priority, camera_id, event_id, start_ms, trigger, updated_ms)
                VALUES ('m1', 'r-door', 'Door', 'urgent', 'gate', 'e1', 1, 'enters', 1), ('m2', 'r-yard', 'Yard', 'normal', 'yard', 'e2', 2, 'stays', 2);
                INSERT INTO event_verdicts (event_id, priority, keeps, filters, urgent, updated_ms)
                VALUES ('e1', 'urgent', 1, '["f-door"]', '["f-door"]', 3), ('e2', 'normal', 0, '["f-yard"]', '[]', 4);
                """);
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance);

        Assert.Equal("m1|Door|critical|enters,m2|Yard|normal|stays",
            Scalar(database, "SELECT group_concat(id || '|' || rule_name || '|' || urgency || '|' || trigger, ',') FROM (SELECT * FROM alert_matches ORDER BY id);"));
        Assert.Equal("""e1|critical|1|["f-door"]|["f-door"]|3,e2|normal|0|["f-yard"]|[]|4""",
            Scalar(database, "SELECT group_concat(event_id || '|' || urgency || '|' || keeps || '|' || filters || '|' || critical || '|' || updated_ms, ',') FROM (SELECT * FROM event_verdicts ORDER BY event_id);"));
        Assert.Equal(0L, Scalar(database, "SELECT COUNT(*) FROM pragma_table_info('event_verdicts') WHERE name IN ('priority', 'urgent');"));
        Assert.Throws<SqliteException>(() => Run(database, "UPDATE event_verdicts SET urgency = 'urgent' WHERE event_id = 'e2';"));
        Assert.Equal(1L, Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'event_verdicts_critical';"));
    }

    [Fact]
    public void Migration_four_adds_the_type_indexes_and_the_object_tables_and_keeps_every_row()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 25);
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance);

        Assert.Equal(25L, Scalar(database, "SELECT COUNT(*) FROM events;"));
        Assert.Equal(LogDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(
            ["events_by_camera_type", "events_by_type"],
            Names(database, "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'events' AND name IN ('events_by_type', 'events_by_camera_type') ORDER BY name;"));
        Assert.Equal(
            ["object_links", "objects", "review_items"],
            Names(database, "SELECT name FROM sqlite_master WHERE type = 'table' AND name IN ('objects', 'object_links', 'review_items') ORDER BY name;"));
    }

    [Fact]
    public void A_version_three_logs_file_is_migrated_in_place()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(3)]))
        {
            InsertRows(old, 3);
            Assert.Equal("3", Scalar(old, "SELECT value FROM meta WHERE key = 'schema_version';"));
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance);

        Assert.Equal(LogDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(3L, Scalar(database, "SELECT COUNT(*) FROM events;"));
        Assert.False(File.Exists(path + ".unusable-" + LogsHarness.Start.ToUnixTimeMilliseconds()));
    }

    [Fact]
    public void A_version_two_logs_file_is_migrated_through_three_to_four()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(2)]))
        {
            InsertRows(old, 5);
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance);

        Assert.Equal(LogDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(5L, Scalar(database, "SELECT COUNT(*) FROM events;"));
        Assert.Equal(
            ["events_by_camera_type", "events_by_type", "events_kinds"],
            Names(database, "SELECT name FROM sqlite_master WHERE type = 'index' AND name IN ('events_kinds', 'events_by_type', 'events_by_camera_type') ORDER BY name;"));
    }

    [Fact]
    public void The_object_tables_are_empty_after_the_migration()
    {
        using var harness = new LogsHarness();

        Assert.Equal(0L, Scalar(harness.Database, "SELECT COUNT(*) FROM objects;"));
        Assert.Equal(0L, Scalar(harness.Database, "SELECT COUNT(*) FROM object_links;"));
        Assert.Equal(0L, Scalar(harness.Database, "SELECT COUNT(*) FROM review_items;"));
    }

    [Fact]
    public void The_object_tables_refuse_a_severity_or_an_end_reason_they_do_not_know()
    {
        using var harness = new LogsHarness();

        Assert.Throws<SqliteException>(() => Run(harness.Database, "INSERT INTO review_items (id, camera_id, start_ms, severity, updated_ms) VALUES ('a', 'gate', 1, 'loud', 1);"));
        Assert.Throws<SqliteException>(() => Run(harness.Database, "INSERT INTO objects (id, camera_id, source, label, start_ms, end_reason, updated_ms) VALUES ('a', 'gate', 'onvif_profile_m', 'person', 1, 'gone', 1);"));
        Run(harness.Database, "INSERT INTO objects (id, camera_id, source, label, start_ms, end_reason, updated_ms) VALUES ('a', 'gate', 'onvif_profile_m', 'person', 1, 'idle', 1);");
        Assert.Equal("[]", Scalar(harness.Database, "SELECT zones_entered FROM objects WHERE id = 'a';"));
    }

    [Fact]
    public void The_1d_migration_adds_review_marks_wrong_detections_the_detector_index_and_the_ptz_column_after_the_1c_entries()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(5)]))
        {
            Run(old, "INSERT INTO objects (id, camera_id, source, label, start_ms, updated_ms) VALUES ('a', 'gate', 'onvif_profile_m', 'person', 1, 1);");
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(6)]);

        Assert.Equal(33, LogDatabase.SchemaVersion);
        Assert.Equal("6", Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(
            ["review_marks", "wrong_detections"],
            Names(database, "SELECT name FROM sqlite_master WHERE type = 'table' AND name IN ('review_marks', 'wrong_detections') ORDER BY name;"));
        Assert.Equal(
            ["objects_open_detector"],
            Names(database, "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = 'objects' AND name = 'objects_open_detector';"));

        // The object kept from before has the column with its default, and a mark is one per item and user.
        Assert.Equal(0L, Scalar(database, "SELECT ptz_away FROM objects WHERE id = 'a';"));
        Run(database, "INSERT INTO review_marks (review_item_id, user_id, reviewed_ms) VALUES ('r', 'u', 1);");
        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO review_marks (review_item_id, user_id, reviewed_ms) VALUES ('r', 'u', 2);"));
        Run(database, "INSERT INTO wrong_detections (id, review_item_id, user_id, camera_id, marked_ms, objects) VALUES ('w1', 'r', 'u', 'gate', 1, '[]');");
        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO wrong_detections (id, review_item_id, user_id, camera_id, marked_ms, objects) VALUES ('w2', 'r', 'u', 'gate', 1, '[]');"));
    }

    [Fact]
    public void The_feed_migration_keys_reviewed_marks_on_the_feed_row_and_names_the_row_of_a_wrong_detection()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(LogsHarness.Start);
        string path = Path.Combine(directory.Path, LogDatabase.FileName);
        using (LogDatabase old = LogDatabase.Open(path, time, NullLogger.Instance, [.. LogDatabase.Migrations.Take(7)]))
        {
            Run(old, "INSERT INTO alert_matches (id, rule_id, rule_name, priority, camera_id, event_id, start_ms, trigger, updated_ms) VALUES ('m', 'r', 'Gate', 'normal', 'gate', 'e', 1, 'enters', 1);");
        }

        using LogDatabase database = LogDatabase.Open(path, time, NullLogger.Instance);

        Assert.Equal(LogDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), Scalar(database, "SELECT value FROM meta WHERE key = 'schema_version';"));
        Assert.Equal(0L, Scalar(database, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'review_marks';"));
        Assert.Equal(1L, Scalar(database, "SELECT COUNT(*) FROM alert_matches;"));
        Run(database, "INSERT INTO alert_marks (alert_id, user_id, reviewed_ms) VALUES ('m', 'u', 1);");
        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO alert_marks (alert_id, user_id, reviewed_ms) VALUES ('m', 'u', 2);"));
        Run(database, "INSERT INTO wrong_detections (id, review_item_id, alert_id, user_id, camera_id, marked_ms, objects) VALUES ('w1', 'r', 'm', 'u', 'gate', 1, '[]');");
        Assert.Throws<SqliteException>(() => Run(database, "INSERT INTO wrong_detections (id, review_item_id, alert_id, user_id, camera_id, marked_ms, objects) VALUES ('w2', 'r', 'm2', 'u', 'gate', 1, '[]');"));
    }

    private static void InsertRows(LogDatabase database, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Run(database, FormattableString.Invariant($"INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms) VALUES ('{i:x12}0000000000000000', 'system', 'camera_offline', 'gate', 'warning', {i}, {i + 1}, 'm', '{{}}', {i});"));
        }
    }

    private static void Run(LogDatabase database, string sql) =>
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            return command.ExecuteNonQuery();
        });

    private static object? Scalar(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static List<string> Names(LogDatabase database, string sql)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        List<string> names = [];
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    [Fact]
    public void A_second_opening_of_the_same_file_is_refused_while_the_first_is_open()
    {
        using var harness = new LogsHarness();

        Assert.Throws<IOException>(() => LogDatabase.Open(harness.Database.FilePath, harness.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance));
    }
}
