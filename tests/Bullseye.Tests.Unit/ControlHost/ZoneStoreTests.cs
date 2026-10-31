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

    private static Zone Zone(string id, string name, ZoneKind kind = ZoneKind.Alert, double? minBoxHeight = null, WeekSchedule? schedule = null) =>
        new(id, name, kind, [new ZonePoint(0.1, 0.2), new ZonePoint(0.9, 0.2), new ZonePoint(0.123456789, 0.987654321)], kind == ZoneKind.Alert ? ["person", "animal"] : [], schedule, minBoxHeight, "zone-blue");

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
        Zone[] first = [Zone("z1", "Drive", schedule: schedule), Zone("z2", "Tree", ZoneKind.Exclude, minBoxHeight: 4.5), Zone("z3", "Road", ZoneKind.MotionMask)];

        Assert.True(_zones.Replace("gate", first));
        IReadOnlyList<Zone> kept = _zones.List("gate");

        // What was saved reads back the same, in the order it was saved.
        Assert.Equal(["z1", "z2", "z3"], kept.Select(zone => zone.Id));
        Assert.Equal(first[0].Points, kept[0].Points);
        Assert.Equal(["person", "animal"], kept[0].Labels);
        Assert.Equal(days, kept[0].Schedule!.Days);
        Assert.Equal((4.5, ZoneKind.Exclude), (kept[1].MinBoxHeight!.Value, kept[1].Kind));
        Assert.Null(kept[2].Schedule);
        Assert.Equal(["z1", "z2", "z3"], _zones.Ids("gate").Order(StringComparer.Ordinal));

        // A new list replaces the old one whole: what is not in it is gone.
        Assert.True(_zones.Replace("gate", [Zone("z2", "Hedge", ZoneKind.Exclude)]));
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
            command.CommandText = "INSERT INTO zones (id, camera_id, name, kind, points, color, updated_ms) VALUES ('z2', 'gate', 'Broken', 'alert', '{}', 'zone-blue', 0);";
            command.ExecuteNonQuery();
        }

        Assert.Equal(["z1"], _zones.List("gate").Select(zone => zone.Id));

        CapturedLogs.Line warning = Assert.Single(_logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        Assert.Contains("Camera=gate", warning.Values);
        Assert.Contains("ZoneId=z2", warning.Values);
    }

    [Fact]
    public void Removing_a_camera_removes_its_zones()
    {
        Assert.True(_zones.Replace("gate", [Zone("z1", "Drive"), Zone("z2", "Tree", ZoneKind.Exclude)]));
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
