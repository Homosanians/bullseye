using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Plates precision, Task 4: the static places of a module per camera in the control database: sighted once per track, learned after the
/// thresholds, blocked for good by a fitted read, refreshed by the AI host's hits and aged out by scope, on a temporary database.
/// </summary>
public sealed class StaticPlaceStoreTests : IDisposable
{
    private static readonly DateTimeOffset T = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly (double X, double Y, double W, double H) Clock = (0.75, 0.0, 0.2, 0.05);
    private static readonly (double X, double Y, double W, double H) Sign = (0.1, 0.8, 0.1, 0.05);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(T);
    private readonly ControlDatabase _control;
    private readonly StaticPlaceStore _places;

    public StaticPlaceStoreTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _places = new StaticPlaceStore(_control, _time);
    }

    public void Dispose()
    {
        _control.Dispose();
        _directory.Dispose();
    }

    /// <summary>Five tracks over 2 h 5 min at <paramref name="box"/>: a learned place.</summary>
    private void Learn((double X, double Y, double W, double H) box, string camera = "gate", string module = "plates", string prefix = "o")
    {
        for (int track = 0; track < StaticPlaces.MinTracks; track++)
        {
            _places.Sighted(module, camera, box, $"{prefix}{track}", T + TimeSpan.FromMinutes(track * 31.25), Vehicle(track));
        }
    }

    /// <summary>A vehicle's box at the read moment, each track at its own place along the road, none half on another.</summary>
    private static (double X1, double Y1, double X2, double Y2) Vehicle(int track) => (0.02 + (track * 0.19), 0.5, 0.17 + (track * 0.19), 0.75);

    [Fact]
    public void The_migration_adds_the_two_tables_to_an_existing_database()
    {
        string path = Path.Combine(_directory.Path, "older.sqlite");
        ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(ControlDatabase.Migrations.Count - 1)]).Dispose();

        using ControlDatabase upgraded = ControlDatabase.Open(path);
        var store = new StaticPlaceStore(upgraded, _time);
        store.Sighted("plates", "gate", Clock, "o1", T);

        Assert.Single(store.Places("plates", "gate"));
    }

    [Fact]
    public void Sighted_counts_one_per_track()
    {
        for (int i = 0; i < 6; i++)
        {
            _places.Sighted("plates", "gate", Clock, "same", T + TimeSpan.FromHours(i));
        }

        StaticPlace place = Assert.Single(_places.Places("plates", "gate"));
        Assert.Null(place.Learned);
        Assert.Empty(_places.Learned("plates", "gate"));
    }

    [Fact]
    public void A_place_is_learned_once_its_fifth_track_two_hours_on_is_sighted()
    {
        for (int track = 0; track < 4; track++)
        {
            _places.Sighted("plates", "gate", Clock, $"o{track}", T + TimeSpan.FromMinutes(track * 40), Vehicle(track));
        }

        Assert.Empty(_places.Learned("plates", "gate"));

        // Nearly the same box, the fifth track, 2 h 5 min after the first.
        _places.Sighted("plates", "gate", (0.751, 0.001, 0.2, 0.05), "o4", T + TimeSpan.FromMinutes(125), Vehicle(4));

        StaticPlace place = Assert.Single(_places.Learned("plates", "gate"));
        Assert.Equal(T + TimeSpan.FromMinutes(125), place.Learned);
        Assert.Equal(T, place.FirstSeen);
        Assert.Equal((0.75, 0.0, 0.2, 0.05), (place.X, place.Y, place.Width, place.Height));
    }

    [Fact]
    public void A_car_parked_in_one_spot_for_five_tracks_learns_nothing()
    {
        // A trailer whose format is not enabled, parked for hours: its long stay split into tracks, its plate unfitted at one box.
        (double X1, double Y1, double X2, double Y2) parked = (0.40, 0.50, 0.60, 0.80);
        for (int track = 0; track < 6; track++)
        {
            _places.Sighted("plates", "gate", Clock, $"stay{track}", T + TimeSpan.FromMinutes(track * 40), parked);
        }

        Assert.Empty(_places.Learned("plates", "gate"));
        Assert.Equal(6, Assert.Single(_places.Places("plates", "gate")).Tracks);
    }

    [Fact]
    public void A_sighting_without_a_vehicle_box_never_counts_as_a_position()
    {
        for (int track = 0; track < 6; track++)
        {
            _places.Sighted("plates", "gate", Clock, $"o{track}", T + TimeSpan.FromMinutes(track * 40));
        }

        Assert.Empty(_places.Learned("plates", "gate"));
    }

    [Fact]
    public void A_passing_car_s_fitted_read_that_blocks_nothing_is_kept_two_days_only()
    {
        Learn(Clock);
        _places.Blocked("plates", "gate", Sign, T);

        StaticPlace passing = _places.Places("plates", "gate").Single(place => place.X == Sign.X);
        Assert.Equal(0, passing.Tracks);
        Assert.Equal(1, _places.AgeOut(T + TimeSpan.FromDays(3)));
        Assert.DoesNotContain(_places.Places("plates", "gate"), place => place.Id == passing.Id);
    }

    [Fact]
    public void The_migration_indexes_learned_places_apart()
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _control.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = 'tier2_static_places_learned';";
        Assert.Contains("WHERE", command.ExecuteScalar() as string ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Sightings_out_of_order_never_move_first_or_last_back()
    {
        Learn(Clock);
        _places.Sighted("plates", "gate", Clock, "late", T - TimeSpan.FromDays(1));

        StaticPlace place = Assert.Single(_places.Places("plates", "gate"));
        Assert.Equal(T - TimeSpan.FromDays(1), place.FirstSeen);
        Assert.Equal(T + TimeSpan.FromMinutes(125), place.LastSeen);
    }

    [Fact]
    public void A_fitted_read_first_blocks_the_place_so_unfitted_tracks_never_learn_it()
    {
        _places.Blocked("plates", "gate", Clock, T - TimeSpan.FromMinutes(1));
        Learn(Clock);
        _places.Sighted("plates", "gate", Clock, "o9", T + TimeSpan.FromHours(3));

        Assert.Empty(_places.Learned("plates", "gate"));
        StaticPlace place = Assert.Single(_places.Places("plates", "gate"));
        Assert.NotNull(place.Blocked);
        Assert.Null(place.Learned);
    }

    [Fact]
    public void A_fitted_read_un_learns_a_learned_place_and_keeps_it_blocked()
    {
        Learn(Clock);
        Assert.Single(_places.Learned("plates", "gate"));

        _places.Blocked("plates", "gate", (0.752, 0.0, 0.2, 0.05), T + TimeSpan.FromHours(4));

        Assert.Empty(_places.Learned("plates", "gate"));
        Assert.Empty(_places.AllLearned("plates"));
        StaticPlace place = Assert.Single(_places.Places("plates", "gate"));
        Assert.Equal(T + TimeSpan.FromHours(4), place.Blocked);

        // More unfitted tracks do not learn it again.
        Learn(Clock, prefix: "again");
        Assert.Empty(_places.Learned("plates", "gate"));
    }

    [Fact]
    public void A_fitted_read_beside_a_learned_place_un_learns_it()
    {
        // Once learned, the AI host sets aside every box at IoU 0.8 or more with it, so the parked car's fitted reads that still come back
        // overlap it less: here about 0.74.
        Learn(Clock);
        Assert.True(StaticPlaces.IoU(Clock, (0.78, 0.0, 0.2, 0.05)) is < StaticPlaces.SameIoU and >= StaticPlaces.BlockIoU);

        _places.Blocked("plates", "gate", (0.78, 0.0, 0.2, 0.05), T + TimeSpan.FromHours(4));

        Assert.Empty(_places.Learned("plates", "gate"));
        Assert.All(_places.Places("plates", "gate"), place => Assert.NotNull(place.Blocked));
    }

    [Fact]
    public void A_fitted_read_beside_a_spot_first_keeps_it_from_ever_being_learned()
    {
        _places.Blocked("plates", "gate", (0.78, 0.0, 0.2, 0.05), T - TimeSpan.FromMinutes(1));

        Learn(Clock);
        _places.Sighted("plates", "gate", Clock, "o9", T + TimeSpan.FromHours(3));

        Assert.Empty(_places.Learned("plates", "gate"));
    }

    [Fact]
    public void A_fitted_read_well_apart_leaves_a_learned_place_learned()
    {
        Learn(Clock);
        Assert.True(StaticPlaces.IoU(Clock, (0.85, 0.0, 0.2, 0.05)) < StaticPlaces.BlockIoU);

        _places.Blocked("plates", "gate", (0.85, 0.0, 0.2, 0.05), T + TimeSpan.FromHours(4));

        Assert.Single(_places.Learned("plates", "gate"));
    }

    [Fact]
    public void A_fitted_read_elsewhere_leaves_a_learned_place_alone()
    {
        Learn(Clock);
        _places.Blocked("plates", "gate", Sign, T + TimeSpan.FromHours(4));
        _places.Blocked("plates", "drive", Clock, T + TimeSpan.FromHours(4));
        _places.Blocked("faces", "gate", Clock, T + TimeSpan.FromHours(4));

        Assert.Single(_places.Learned("plates", "gate"));
    }

    [Fact]
    public void Learned_lists_only_learned_places_of_the_camera_and_module()
    {
        Learn(Clock);
        Learn(Clock, camera: "drive");
        Learn(Sign, module: "faces");
        _places.Sighted("plates", "gate", Sign, "one", T);

        StaticPlace gate = Assert.Single(_places.Learned("plates", "gate"));
        Assert.Equal(("plates", "gate"), (gate.Module, gate.CameraId));
        Assert.Equal(2, _places.AllLearned("plates").Count);
        Assert.Single(_places.AllLearned("faces"));
        Assert.DoesNotContain(_places.Learned("faces", "gate"), place => place.X == Clock.X);
    }

    [Fact]
    public void Seen_refreshes_last_seen_of_the_named_places_only()
    {
        Learn(Clock);
        Learn(Sign);
        Learn(Clock, camera: "drive");
        StaticPlace clock = _places.Learned("plates", "gate").Single(place => place.X == Clock.X);
        StaticPlace sign = _places.Learned("plates", "gate").Single(place => place.X == Sign.X);
        StaticPlace other = Assert.Single(_places.Learned("plates", "drive"));
        DateTimeOffset at = T + TimeSpan.FromDays(5);

        _places.Seen("plates", "gate", [clock.Id, other.Id, "unknown"], at);

        Assert.Equal(at, _places.Learned("plates", "gate").Single(place => place.Id == clock.Id).LastSeen);
        Assert.Equal(sign.LastSeen, _places.Learned("plates", "gate").Single(place => place.Id == sign.Id).LastSeen);

        // Another camera's place is not refreshed by this camera's hits.
        Assert.Equal(other.LastSeen, Assert.Single(_places.Learned("plates", "drive")).LastSeen);
    }

    [Fact]
    public void Age_out_deletes_only_stale_places_of_its_scope()
    {
        DateTimeOffset now = T + TimeSpan.FromDays(31) + TimeSpan.FromHours(3);

        // A stale candidate (3 days) and a fresh one.
        _places.Sighted("plates", "gate", (0.1, 0.1, 0.1, 0.05), "stale", now - TimeSpan.FromDays(3));
        _places.Sighted("plates", "gate", (0.3, 0.1, 0.1, 0.05), "fresh", now - TimeSpan.FromHours(1));

        // A learned place refreshed 10 days ago, and one last hit 31 days ago.
        Learn(Clock, prefix: "kept");
        Learn(Sign, prefix: "gone");
        StaticPlace kept = _places.Learned("plates", "gate").Single(place => place.X == Clock.X);
        StaticPlace gone = _places.Learned("plates", "gate").Single(place => place.X == Sign.X);
        _places.Seen("plates", "gate", [kept.Id], now - TimeSpan.FromDays(10));

        // A blocked place seen 10 days ago stays: a parked car's spot is not forgotten while it comes back.
        _places.Sighted("plates", "gate", (0.5, 0.5, 0.1, 0.05), "parked", now - TimeSpan.FromDays(10));
        _places.Blocked("plates", "gate", (0.5, 0.5, 0.1, 0.05), now - TimeSpan.FromDays(10));

        // Another camera's and another module's learned places, refreshed, stay.
        Learn(Sign, camera: "drive", prefix: "d");
        Learn(Sign, module: "faces", prefix: "f");
        _places.Seen("plates", "drive", [Assert.Single(_places.Learned("plates", "drive")).Id], now - TimeSpan.FromDays(1));
        _places.Seen("faces", "gate", [Assert.Single(_places.Learned("faces", "gate")).Id], now - TimeSpan.FromDays(1));
        _time.Advance(now - T);

        int deleted = _places.AgeOut(now);

        Assert.Equal(2, deleted);
        IReadOnlyList<StaticPlace> left = _places.Places("plates", "gate");
        Assert.DoesNotContain(left, place => place.Id == gone.Id);
        Assert.DoesNotContain(left, place => place.X == 0.1 && place.Y == 0.1);
        Assert.Contains(left, place => place.Id == kept.Id);
        Assert.Contains(left, place => place.X == 0.3);
        Assert.Contains(left, place => place.Blocked is not null);
        Assert.Single(_places.Learned("plates", "drive"));
        Assert.Single(_places.Learned("faces", "gate"));

        // Its sightings went with it.
        Assert.Equal(0, Sightings(gone.Id));
        Assert.Equal(StaticPlaces.MinTracks, Sightings(kept.Id));

        // A second age-out deletes nothing.
        Assert.Equal(0, _places.AgeOut(now));
    }

    [Fact]
    public void Forget_is_scoped_to_the_module_and_idempotent()
    {
        Learn(Clock);
        StaticPlace place = Assert.Single(_places.Learned("plates", "gate"));

        Assert.False(_places.Forget("faces", place.Id));
        Assert.Single(_places.Learned("plates", "gate"));
        Assert.True(_places.Forget("plates", place.Id));
        Assert.Empty(_places.Places("plates", "gate"));
        Assert.Equal(0, Sightings(place.Id));
        Assert.False(_places.Forget("plates", place.Id));
    }

    private long Sightings(string placeId)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = _control.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM tier2_static_sightings WHERE place_id = $id;";
        command.Parameters.AddWithValue("$id", placeId);
        return (long)command.ExecuteScalar()!;
    }
}
