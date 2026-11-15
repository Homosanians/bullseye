using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ZoneStoreTests : IDisposable
{
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTimeOffset Now = new(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly CapturedLogs _logs = new();
    private readonly ControlDatabase _database;
    private readonly CameraStore _cameras;
    private readonly ZoneStore _zones;

    public ZoneStoreTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _cameras = new CameraStore(_database, new SecretBox(Key, SecretPurposes.CameraCredential), _time);
        _zones = new ZoneStore(_database, _time, _logs.CreateLogger("test"));
        _cameras.Add(Camera("gate"), Secret());
        _cameras.Add(Camera("yard"), Secret());
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    private static CameraRecord Camera(string id) =>
        new(id, "Gate", "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10/onvif/device_service"), "main", "sub", Now);

    private static CameraSecret Secret() =>
        new("viewer", "sim-password", new Uri("rtsp://192.0.2.10:554/main"), new Uri("rtsp://192.0.2.10:554/sub"));

    private static Zone Zone(string id, string name, ZoneKind kind = ZoneKind.Zone, double? minBoxHeight = null, WeekSchedule? schedule = null) =>
        new(id, name, kind, [new ZonePoint(0.1, 0.2), new ZonePoint(0.9, 0.2), new ZonePoint(0.123456789, 0.987654321)], kind == ZoneKind.Zone ? ["person", "animal"] : [], schedule, minBoxHeight, "zone-blue");

    private long Count(string cameraId)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM zones WHERE camera_id = $camera;";
        command.Parameters.AddWithValue("$camera", cameraId);
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public void Put_replaces_the_whole_list_in_one_transaction()
    {
        string[] days = [.. Enumerable.Repeat("000000001111111111000000", 7)];
        Assert.True(WeekSchedule.TryParse(days, out WeekSchedule? schedule));
        Zone[] first = [Zone("z1", "Drive", schedule: schedule), Zone("z2", "Tree", ZoneKind.ObjectMask, minBoxHeight: 4.5), Zone("z3", "Road", ZoneKind.MotionMask)];

        Assert.True(_zones.Replace("gate", first));
        IReadOnlyList<Zone> kept = _zones.List("gate");

        // What was saved reads back the same, in the order it was saved.
        Assert.Equal(["z1", "z2", "z3"], kept.Select(zone => zone.Id));
        Assert.Equal(first[0].Points, kept[0].Points);
        Assert.Equal(["person", "animal"], kept[0].Labels);
        Assert.Equal(days, kept[0].Schedule!.Days);
        Assert.Equal((4.5, ZoneKind.ObjectMask), (kept[1].MinBoxHeight!.Value, kept[1].Kind));
        Assert.Null(kept[2].Schedule);
        Assert.Equal(["z1", "z2", "z3"], _zones.Ids("gate").Order(StringComparer.Ordinal));

        // A new list replaces the old one whole: what is not in it is gone.
        Assert.True(_zones.Replace("gate", [Zone("z2", "Hedge", ZoneKind.ObjectMask)]));
        Assert.Equal(["Hedge"], _zones.List("gate").Select(zone => zone.Name));

        // A list that fails halfway (two zones of one name, which the database refuses) leaves the kept list as it was.
        Assert.Throws<SqliteException>(() => _zones.Replace("gate", [Zone("z4", "Gate"), Zone("z5", "Gate")]));
        Assert.Equal(["Hedge"], _zones.List("gate").Select(zone => zone.Name));

        // Another camera's list is its own, and an empty list clears the camera's zones.
        Assert.True(_zones.Replace("yard", [Zone("y1", "Hedge")]));
        Assert.True(_zones.Replace("gate", []));
        Assert.Empty(_zones.List("gate"));
        Assert.Single(_zones.List("yard"));

        // No camera, nothing written.
        Assert.False(_zones.Replace("nowhere", [Zone("n1", "Drive")]));
        Assert.Equal(0, Count("nowhere"));
    }

    [Fact]
    public void A_row_that_cannot_be_read_is_left_out_with_a_warning_that_names_the_camera_and_the_zone()
    {
        Assert.True(_zones.Replace("gate", [Zone("z1", "Drive")]));
        using (SqliteConnection connection = _database.Connect())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('z2', 'gate', 'Broken', 'zone', '[[0.1],[0.2],[0.3]]', 'zone-blue', 0);";
            command.ExecuteNonQuery();
        }

        Assert.Equal(["z1"], _zones.List("gate").Select(zone => zone.Id));

        CapturedLogs.Line warning = Assert.Single(_logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        Assert.Contains("Camera=gate", warning.Values);
        Assert.Contains("ZoneId=z2", warning.Values);
    }

    private static string PointsText(int corners) =>
        "[" + string.Join(',', Enumerable.Range(0, corners).Select(i =>
        {
            double angle = 2 * Math.PI * i / corners;
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"[{0.5 + (0.4 * Math.Cos(angle)):R},{0.5 + (0.4 * Math.Sin(angle)):R}]");
        })) + "]";

    private static void Execute(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void The_old_kinds_become_the_kinds_named_by_what_they_do_and_nothing_is_lost()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        string days = "[" + string.Join(',', Enumerable.Repeat("\"000000001111111111000000\"", 7)) + "]";
        using (ControlDatabase old = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(29)]))
        using (SqliteConnection connection = old.Connect())
        {
            Execute(connection, $"""
                INSERT INTO zones (id, camera_id, name, kind, points, labels, schedule, min_box_height, color, updated_ms) VALUES
                    ('a1', 'gate', 'Gate', 'alert', '{PointsText(3)}', '["person","vehicle"]', '{days}', 5.5, 'series-1', 1),
                    ('e1', 'gate', 'Tree', 'exclude', '{PointsText(4)}', '[]', NULL, NULL, 'series-2', 2),
                    ('m1', 'gate', 'Clock', 'motion_mask', '{PointsText(5)}', '[]', NULL, NULL, 'series-3', 3),
                    ('a2', 'gate', 'Hedge', 'alert', '{PointsText(30)}', '["animal"]', NULL, NULL, 'series-4', 4);
                """);
        }

        using ControlDatabase database = ControlDatabase.Open(path);
        var zones = new ZoneStore(database, new ManualTimeProvider(Now), new CapturedLogs().CreateLogger("test"));
        IReadOnlyList<Zone> kept = zones.List("gate");

        // In the order they were saved; an alert zone is a zone, an exclusion zone an object mask of every label.
        Assert.Equal(["a1", "e1", "m1", "a2"], kept.Select(zone => zone.Id));
        Assert.Equal([ZoneKind.Zone, ZoneKind.ObjectMask, ZoneKind.MotionMask, ZoneKind.Zone], kept.Select(zone => zone.Kind));
        Assert.Empty(kept[1].Labels);

        // An alert zone's labels and hours stay for day one on a box that has not run it, and a zone of 30 points is still read.
        Assert.Equal(["person", "vehicle"], kept[0].Labels);
        Assert.Equal(Enumerable.Repeat("000000001111111111000000", 7), kept[0].Schedule!.Days);
        Assert.Equal((5.5, "series-1"), (kept[0].MinBoxHeight!.Value, kept[0].Color));
        Assert.Equal(30, kept[3].Points.Count);
    }

    [Fact]
    public void A_privacy_mask_is_kept_and_the_zones_from_before_it_keep_their_order_and_limits()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        using (ControlDatabase old = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(30)]))
        using (SqliteConnection connection = old.Connect())
        {
            Execute(connection, $"""
                INSERT INTO zones (id, camera_id, name, kind, points, labels, color, updated_ms) VALUES
                    ('m1', 'gate', 'Clock', 'motion_mask', '{PointsText(5)}', '[]', 'series-3', 3),
                    ('z1', 'gate', 'Drive', 'zone', '{PointsText(3)}', '[]', 'series-1', 1);
                """);
            Assert.Throws<SqliteException>(() => Execute(connection, $"INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('p0', 'gate', 'Window', 'privacy_mask', '{PointsText(3)}', 'series-2', 0);"));
        }

        using ControlDatabase database = ControlDatabase.Open(path);
        var zones = new ZoneStore(database, new ManualTimeProvider(Now), new CapturedLogs().CreateLogger("test"));
        Assert.Equal(["m1", "z1"], zones.List("gate").Select(zone => zone.Id));

        new CameraStore(database, new SecretBox(Key, SecretPurposes.CameraCredential), _time).Add(Camera("gate"), Secret());
        Assert.True(zones.Replace("gate", [.. zones.List("gate"), Zone("p1", "Window", ZoneKind.PrivacyMask)]));
        Zone mask = zones.List("gate")[^1];
        Assert.Equal(("p1", ZoneKind.PrivacyMask), (mask.Id, mask.Kind));
        Assert.Empty(mask.Labels);

        // The rebuild made the limits anew.
        using SqliteConnection after = database.Connect();
        Assert.Throws<SqliteException>(() => Execute(after, $"INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('p2', 'gate', 'Big', 'privacy_mask', '{PointsText(25)}', 'series-2', 0);"));
        for (int i = 4; i <= 16; i++)
        {
            Execute(after, $"INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('p{i}', 'gate', 'P{i}', 'privacy_mask', '{PointsText(3)}', 'series-2', 0);");
        }

        Assert.Throws<SqliteException>(() => Execute(after, $"INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('p17', 'gate', 'P17', 'privacy_mask', '{PointsText(3)}', 'series-2', 0);"));
    }

    [Fact]
    public void The_database_refuses_a_zone_of_more_than_twenty_four_points_and_a_seventeenth_zone()
    {
        using SqliteConnection connection = _database.Connect();
        string Insert(string id, string camera, int corners) =>
            $"INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('{id}', '{camera}', '{id}', 'zone', '{PointsText(corners)}', 'series-1', 0);";

        Execute(connection, Insert("most", "gate", 24));
        Assert.Throws<SqliteException>(() => Execute(connection, Insert("many", "gate", 25)));
        Assert.Throws<SqliteException>(() => Execute(connection, Insert("line", "gate", 2)));
        Assert.Throws<SqliteException>(() => Execute(connection, $"UPDATE zones SET points = '{PointsText(25)}' WHERE id = 'most';"));

        for (int i = 1; i < 16; i++)
        {
            Execute(connection, Insert($"z{i}", "gate", 3));
        }

        Assert.Equal(16, Count("gate"));
        Assert.Throws<SqliteException>(() => Execute(connection, Insert("z17", "gate", 3)));
        Execute(connection, Insert("y1", "yard", 3));
    }

    [Fact]
    public void A_zone_of_more_than_twenty_four_points_from_before_is_simplified_to_twenty_four_at_start_and_audited()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        using (ControlDatabase old = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(29)]))
        using (SqliteConnection connection = old.Connect())
        {
            Execute(connection, $"""
                INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES
                    ('a1', 'gate', 'Hedge', 'alert', '{PointsText(30)}', 'series-1', 1),
                    ('a2', 'gate', 'Gate', 'alert', '{PointsText(12)}', 'series-2', 2);
                """);
        }

        using ControlDatabase database = ControlDatabase.Open(path);
        var cameras = new CameraStore(database, new SecretBox(Key, SecretPurposes.CameraCredential), _time);
        cameras.Add(Camera("gate"), Secret());
        var zones = new ZoneStore(database, _time, _logs.CreateLogger("test"));
        var announced = new List<string>();
        zones.Changed += announced.Add;
        var audit = new RecordingAudit();
        var migration = new ZonePointsMigration(database, zones, cameras, _time, _logs.CreateLogger("test"), audit);

        Assert.True(migration.StartAsync(CancellationToken.None).IsCompletedSuccessfully);

        IReadOnlyList<Zone> kept = zones.List("gate");
        Assert.Equal([24, 12], kept.Select(zone => zone.Points.Count));
        Assert.Equal(["gate"], announced);
        Bullseye.Control.Host.Audit.AuditEntry entry = Assert.Single(audit.Entries);
        Assert.Equal(("gate", "Hedge"), (entry.CameraId, entry.Target));
        Assert.Contains("had 30 corners", entry.Description, StringComparison.Ordinal);

        // Within the limit now: a later start finds nothing to do.
        Assert.Empty(migration.Run());
    }

    private sealed class RecordingAudit : Bullseye.Control.Host.Audit.IAuditLog
    {
        public List<Bullseye.Control.Host.Audit.AuditEntry> Entries { get; } = [];

        public void Write(Bullseye.Control.Host.Audit.AuditEntry entry) => Entries.Add(entry);
    }

    [Fact]
    public void Removing_a_camera_removes_its_zones()
    {
        Assert.True(_zones.Replace("gate", [Zone("z1", "Drive"), Zone("z2", "Tree", ZoneKind.ObjectMask)]));
        Assert.True(_zones.Replace("yard", [Zone("y1", "Drive")]));

        Assert.NotNull(_cameras.Delete("gate"));

        Assert.Equal(0, Count("gate"));
        Assert.Empty(_zones.List("gate"));
        Assert.Single(_zones.List("yard"));

        // And no list can be saved for it any more.
        Assert.False(_zones.Replace("gate", [Zone("z3", "Drive")]));
        Assert.Equal(0, Count("gate"));
    }
}
