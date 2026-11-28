using System.Security.Cryptography;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The static places of the modules that declare <c>tier2.staticPlaces</c> (plates precision, stage 1), per module and camera, in
/// <c>control.sqlite</c> (<c>tier2_static_places</c>, with one sighting per track in <c>tier2_static_sightings</c>), by the rules of
/// <see cref="StaticPlaces"/>. Every change is scoped to its module and camera, or to one place's id. Nothing here touches a read, a crop
/// or an event. May be used from several threads at once.
/// </summary>
public sealed class StaticPlaceStore(ControlDatabase database, TimeProvider time)
{
    private const string Columns = "id, module, camera_id, x, y, width, height, first_ms, last_ms, learned_ms, blocked_ms, "
        + "(SELECT COUNT(*) FROM tier2_static_sightings WHERE tier2_static_sightings.place_id = tier2_static_places.id)";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>
    /// One track's read that fitted no format at <paramref name="box"/> on the camera's main picture: the place it is on (made when none
    /// is) gets the track's sighting, once per track, and its first and last moments widen to <paramref name="at"/>. It is learned when
    /// <see cref="StaticPlaces.Learns"/> first holds and the sightings' vehicles stood in varied positions (<see cref="StaticPlaces.Varied"/>).
    /// </summary>
    /// <param name="vehicle">The vehicle's box at the read's moment (x1, y1, x2, y2), from its path; null when not known, which never counts as a position.</param>
    public void Sighted(string module, string camera, (double X, double Y, double W, double H) box, string objectId, DateTimeOffset at,
        (double X1, double Y1, double X2, double Y2)? vehicle = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(camera);
        ArgumentException.ThrowIfNullOrEmpty(objectId);
        long ms = at.ToUnixTimeMilliseconds();
        database.Write((connection, transaction) =>
        {
            StaticPlace place = MatchOrAdd(connection, transaction, module, camera, box, ms, blocked: false);
            using (SqliteCommand insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO tier2_static_sightings (place_id, module, object_id, at_ms, vx1, vy1, vx2, vy2)
                    VALUES ($place, $module, $object, $at, $vx1, $vy1, $vx2, $vy2)
                    ON CONFLICT (place_id, object_id) DO NOTHING;
                    UPDATE tier2_static_places SET first_ms = MIN(first_ms, $at), last_ms = MAX(last_ms, $at) WHERE id = $place;
                    """;
                insert.Parameters.AddWithValue("$place", place.Id);
                insert.Parameters.AddWithValue("$module", module);
                insert.Parameters.AddWithValue("$object", objectId);
                insert.Parameters.AddWithValue("$at", ms);
                insert.Parameters.AddWithValue("$vx1", vehicle is { } v1 ? v1.X1 : DBNull.Value);
                insert.Parameters.AddWithValue("$vy1", vehicle is { } v2 ? v2.Y1 : DBNull.Value);
                insert.Parameters.AddWithValue("$vx2", vehicle is { } v3 ? v3.X2 : DBNull.Value);
                insert.Parameters.AddWithValue("$vy2", vehicle is { } v4 ? v4.Y2 : DBNull.Value);
                insert.ExecuteNonQuery();
            }

            if (place.Learned is not null || place.Blocked is not null)
            {
                return 0;
            }

            (long tracks, long first, long last) = Sightings(connection, transaction, place.Id);
            if (StaticPlaces.Learns((int)tracks, DateTimeOffset.FromUnixTimeMilliseconds(first), DateTimeOffset.FromUnixTimeMilliseconds(last), blocked: false)
                && StaticPlaces.Varied(Vehicles(connection, transaction, place.Id)))
            {
                using SqliteCommand learn = connection.CreateCommand();
                learn.Transaction = transaction;
                learn.CommandText = "UPDATE tier2_static_places SET learned_ms = $at WHERE id = $place AND learned_ms IS NULL AND blocked_ms IS NULL;";
                learn.Parameters.AddWithValue("$place", place.Id);
                learn.Parameters.AddWithValue("$at", last);
                learn.ExecuteNonQuery();
            }

            return 0;
        });
    }

    /// <summary>
    /// A read that fitted a format at <paramref name="box"/> on the camera's main picture: every place of the module on the camera it overlaps
    /// at <see cref="StaticPlaces.BlockIoU"/> or more is blocked for good (un-learned when it was learned), and the box itself is kept as a
    /// blocked place when no place is on it, so a real plate seen there in many tracks never becomes a place. The overlap is looser than
    /// <see cref="StaticPlaces.SameIoU"/>: once a place is learned, the AI host sets aside every box on it, so a fitted read near it only
    /// comes back when it overlaps less.
    /// </summary>
    public void Blocked(string module, string camera, (double X, double Y, double W, double H) box, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(camera);
        long ms = at.ToUnixTimeMilliseconds();
        database.Write((connection, transaction) =>
        {
            StaticPlace place = MatchOrAdd(connection, transaction, module, camera, box, ms, blocked: true);
            IEnumerable<string> near = PlacesOf(connection, transaction, module, camera, box)
                .Where(other => StaticPlaces.IoU((other.X, other.Y, other.Width, other.Height), box) >= StaticPlaces.BlockIoU)
                .Select(other => other.Id)
                .Append(place.Id)
                .Distinct(StringComparer.Ordinal);
            int blocked = 0;
            foreach (string id in near)
            {
                using SqliteCommand block = connection.CreateCommand();
                block.Transaction = transaction;
                block.CommandText = """
                    UPDATE tier2_static_places SET learned_ms = NULL, blocked_ms = MAX(COALESCE(blocked_ms, $at), $at),
                        first_ms = MIN(first_ms, $at), last_ms = MAX(last_ms, $at)
                    WHERE id = $place;
                    """;
                block.Parameters.AddWithValue("$place", id);
                block.Parameters.AddWithValue("$at", ms);
                blocked += block.ExecuteNonQuery();
            }

            return blocked;
        });
    }

    /// <summary>Every place of the module on the camera: candidates, learned and blocked.</summary>
    public IReadOnlyList<StaticPlace> Places(string module, string camera)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(camera);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null, $"SELECT {Columns} FROM tier2_static_places WHERE module = $module AND camera_id = $camera ORDER BY first_ms, id;",
            ("$module", module), ("$camera", camera));
    }

    /// <summary>Every place of the module on every camera: candidates, learned and blocked, by camera.</summary>
    public IReadOnlyList<StaticPlace> All(string module)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null, $"SELECT {Columns} FROM tier2_static_places WHERE module = $module ORDER BY camera_id, first_ms, id;", ("$module", module));
    }

    /// <summary>One place of the module by its id; null when the module has none by that id.</summary>
    public StaticPlace? Get(string module, string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(id);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null, $"SELECT {Columns} FROM tier2_static_places WHERE id = $id AND module = $module;", ("$id", id), ("$module", module))
            .SingleOrDefault();
    }

    /// <summary>The learned places of the module on the camera: what its jobs carry as ignored regions.</summary>
    public IReadOnlyList<StaticPlace> Learned(string module, string camera)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(camera);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null,
            $"SELECT {Columns} FROM tier2_static_places WHERE module = $module AND camera_id = $camera AND learned_ms IS NOT NULL AND blocked_ms IS NULL ORDER BY first_ms, id;",
            ("$module", module), ("$camera", camera));
    }

    /// <summary>The learned places of the module on every camera.</summary>
    public IReadOnlyList<StaticPlace> AllLearned(string module)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        using SqliteConnection connection = database.Connect();
        return Read(connection, null,
            $"SELECT {Columns} FROM tier2_static_places WHERE module = $module AND learned_ms IS NOT NULL AND blocked_ms IS NULL ORDER BY camera_id, first_ms, id;",
            ("$module", module));
    }

    /// <summary>
    /// The AI host's hits (<c>Tier2Reply.ignored_hits</c>) of a job of the module on the camera: those places dropped a finding, so they are
    /// still in use and their last moment moves to <paramref name="at"/>. An id of another module or camera, or none known, changes nothing.
    /// </summary>
    public void Seen(string module, string camera, IEnumerable<string> ids, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(camera);
        ArgumentNullException.ThrowIfNull(ids);
        string[] distinct = [.. ids.Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal)];
        if (distinct.Length == 0)
        {
            return;
        }

        database.Write((connection, transaction) =>
        {
            int changed = 0;
            foreach (string id in distinct)
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE tier2_static_places SET last_ms = MAX(last_ms, $at) WHERE id = $id AND module = $module AND camera_id = $camera;";
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$module", module);
                command.Parameters.AddWithValue("$camera", camera);
                command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
                changed += command.ExecuteNonQuery();
            }

            return changed;
        });
    }

    /// <summary>Deletes one place of the module and its sightings. True when a row went; false, not an error, when none was there.</summary>
    public bool Forget(string module, string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentException.ThrowIfNullOrEmpty(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM tier2_static_places WHERE id = $id AND module = $module;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$module", module);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>
    /// Deletes the places stale at <paramref name="now"/> (<see cref="StaticPlaces.IsStale"/>), each by its id, with their sightings; how
    /// many went. Nothing else is touched, and a second run deletes nothing.
    /// </summary>
    public int AgeOut(DateTimeOffset now) => database.Write((connection, transaction) =>
    {
        string[] stale = [.. Read(connection, transaction, $"SELECT {Columns} FROM tier2_static_places;").Where(place => StaticPlaces.IsStale(place, now)).Select(place => place.Id)];
        int deleted = 0;
        foreach (string id in stale)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM tier2_static_places WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            deleted += command.ExecuteNonQuery();
        }

        return deleted;
    });

    /// <summary>The place of the module on the camera that <paramref name="box"/> is on, or a new one there.</summary>
    private StaticPlace MatchOrAdd(SqliteConnection connection, SqliteTransaction transaction, string module, string camera,
        (double X, double Y, double W, double H) box, long at, bool blocked)
    {
        IReadOnlyList<StaticPlace> places = PlacesOf(connection, transaction, module, camera, box);
        if (StaticPlaces.Match(places, box) is { } found)
        {
            return found;
        }

        // A new spot near one a fitted read was seen on is blocked from the start: the same plate, a little apart.
        blocked |= places.Any(other => other.Blocked is not null && StaticPlaces.IoU((other.X, other.Y, other.Width, other.Height), box) >= StaticPlaces.BlockIoU);
        DateTimeOffset moment = DateTimeOffset.FromUnixTimeMilliseconds(at);
        var place = new StaticPlace(GlobalIds.New(time.GetUtcNow(), Random), module, camera, box.X, box.Y, box.W, box.H, moment, moment, null)
        {
            Blocked = blocked ? moment : null,
        };
        using SqliteCommand insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO tier2_static_places (id, module, camera_id, x, y, width, height, first_ms, last_ms, learned_ms, blocked_ms)
            VALUES ($id, $module, $camera, $x, $y, $width, $height, $at, $at, NULL, $blocked);
            """;
        insert.Parameters.AddWithValue("$id", place.Id);
        insert.Parameters.AddWithValue("$module", module);
        insert.Parameters.AddWithValue("$camera", camera);
        insert.Parameters.AddWithValue("$x", box.X);
        insert.Parameters.AddWithValue("$y", box.Y);
        insert.Parameters.AddWithValue("$width", box.W);
        insert.Parameters.AddWithValue("$height", box.H);
        insert.Parameters.AddWithValue("$at", at);
        insert.Parameters.AddWithValue("$blocked", blocked ? at : DBNull.Value);
        insert.ExecuteNonQuery();
        return place;
    }

    /// <summary>The places of the module on the camera that overlap <paramref name="box"/> at all: the database narrows them before any IoU is worked out.</summary>
    private static List<StaticPlace> PlacesOf(SqliteConnection connection, SqliteTransaction transaction, string module, string camera,
        (double X, double Y, double W, double H) box) =>
        Read(connection, transaction, $"""
            SELECT {Columns} FROM tier2_static_places
            WHERE module = $module AND camera_id = $camera AND x < $right AND x + width > $left AND y < $bottom AND y + height > $top;
            """,
            ("$module", module), ("$camera", camera), ("$left", box.X), ("$right", box.X + box.W), ("$top", box.Y), ("$bottom", box.Y + box.H));

    /// <summary>The vehicles' boxes of a place's sightings that know one, in the order they were sighted.</summary>
    private static List<(double X1, double Y1, double X2, double Y2)> Vehicles(SqliteConnection connection, SqliteTransaction transaction, string placeId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT vx1, vy1, vx2, vy2 FROM tier2_static_sightings WHERE place_id = $place AND vx1 IS NOT NULL ORDER BY at_ms, object_id;";
        command.Parameters.AddWithValue("$place", placeId);
        using SqliteDataReader reader = command.ExecuteReader();
        var vehicles = new List<(double, double, double, double)>();
        while (reader.Read())
        {
            vehicles.Add((reader.GetDouble(0), reader.GetDouble(1), reader.GetDouble(2), reader.GetDouble(3)));
        }

        return vehicles;
    }

    /// <summary>How many tracks were sighted on a place, and its earliest and latest sighting.</summary>
    private static (long Tracks, long First, long Last) Sightings(SqliteConnection connection, SqliteTransaction transaction, string placeId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*), COALESCE(MIN(at_ms), 0), COALESCE(MAX(at_ms), 0) FROM tier2_static_sightings WHERE place_id = $place;";
        command.Parameters.AddWithValue("$place", placeId);
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    private static List<StaticPlace> Read(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // The store's own statements; values are parameters.
        command.CommandText = sql;
#pragma warning restore CA2100
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var places = new List<StaticPlace>();
        while (reader.Read())
        {
            places.Add(new StaticPlace(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetDouble(3), reader.GetDouble(4), reader.GetDouble(5),
                reader.GetDouble(6), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)),
                reader.IsDBNull(9) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(9)))
            {
                Blocked = reader.IsDBNull(10) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(10)),
                Tracks = reader.GetInt32(11),
            });
        }

        return places;
    }
}
