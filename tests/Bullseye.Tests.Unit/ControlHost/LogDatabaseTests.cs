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

        Assert.Equal(
            [
                "alert_marks", "alert_marks_by_user",
                "alert_matches", "alert_matches_by_camera", "alert_matches_by_event", "alert_matches_by_rule", "alert_matches_by_time", "alert_matches_by_urgency",
                "audit", "audit_by_action", "audit_by_actor", "audit_by_actor_id", "audit_by_time",
                "embeddings", "embeddings_by_kind", "embeddings_by_module_time", "embeddings_by_owner", "embeddings_from_sub",
                "enrichment_text_rows", "enrichment_texts", "enrichment_texts_add", "enrichment_texts_config", "enrichment_texts_content",
                "enrichment_texts_data", "enrichment_texts_docsize", "enrichment_texts_drop", "enrichment_texts_idx",
                "enrichments", "enrichments_by_crop", "enrichments_by_key", "enrichments_by_module", "enrichments_by_object",
                "event_verdicts", "event_verdicts_critical",
                "events", "events_by_camera", "events_by_camera_type", "events_by_type", "events_cameras", "events_kinds", "events_open",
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
                "tier2_catchup", "tier2_catchup_by_hour", "tier2_catchup_by_owner", "tier2_jobs", "tier2_jobs_by_module", "tier2_jobs_by_object", "tier2_jobs_by_reindex", "tier2_jobs_next", "tier2_usage", "tier2_usage_by_module",
                "wrong_detections", "wrong_detections_by_alert",
            ],
            names);
        Assert.Equal(30, LogDatabase.SchemaVersion);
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

        Assert.Equal(30, LogDatabase.SchemaVersion);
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
