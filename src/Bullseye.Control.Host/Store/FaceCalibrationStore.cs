using Bullseye.Control.Domain.Faces;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The faces module's calibration in <c>control.sqlite</c>, its own tables: the admins' reviews of face matches
/// (<c>faces_verdicts</c>, one per sighting and person, the last one standing; they go with their person) and the thresholds accepted from
/// them (<c>faces_calibrations</c>). The threshold is calibrated once one is accepted. May be used from several threads at once.
/// </summary>
public sealed class FaceCalibrationStore(ControlDatabase database, TimeProvider time)
{
    /// <summary>A review's word for the right person.</summary>
    public const string Right = "right";

    /// <summary>A review's word for the wrong person.</summary>
    public const string Wrong = "wrong";

    /// <summary>
    /// Records an admin's review of the match of <paramref name="sightingId"/> to <paramref name="identityId"/> at <paramref name="score"/>,
    /// replacing an earlier review of the same match.
    /// </summary>
    /// <param name="verdict"><see cref="Right"/> or <see cref="Wrong"/>.</param>
    public void SetVerdict(string sightingId, string identityId, string userId, string verdict, double score)
    {
        ArgumentException.ThrowIfNullOrEmpty(sightingId);
        ArgumentException.ThrowIfNullOrEmpty(identityId);
        ArgumentNullException.ThrowIfNull(userId);
        if (verdict is not (Right or Wrong))
        {
            throw new ArgumentException("A review is right or wrong.", nameof(verdict));
        }

        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO faces_verdicts (sighting_id, identity_id, user_id, verdict, score, at_ms) VALUES ($sighting, $identity, $user, $verdict, $score, $at)
                ON CONFLICT (sighting_id, identity_id) DO UPDATE SET user_id = excluded.user_id, verdict = excluded.verdict, score = excluded.score, at_ms = excluded.at_ms;
                """;
            command.Parameters.AddWithValue("$sighting", sightingId);
            command.Parameters.AddWithValue("$identity", identityId);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$verdict", verdict);
            command.Parameters.AddWithValue("$score", score);
            command.Parameters.AddWithValue("$at", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }

    /// <summary>Every reviewed match, each by its own score.</summary>
    public IReadOnlyList<ReviewedMatch> Reviewed()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT score, verdict FROM faces_verdicts ORDER BY sighting_id, identity_id;";
        using SqliteDataReader reader = command.ExecuteReader();
        var reviewed = new List<ReviewedMatch>();
        while (reader.Read())
        {
            reviewed.Add(new ReviewedMatch(reader.GetDouble(0), reader.GetString(1) == Right));
        }

        return reviewed;
    }

    /// <summary>Every review's word, by its track (a verdict's sighting is the track's object id) and person: true for right.</summary>
    public IReadOnlyDictionary<(string ObjectId, string IdentityId), bool> Verdicts()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT sighting_id, identity_id, verdict FROM faces_verdicts;";
        using SqliteDataReader reader = command.ExecuteReader();
        var verdicts = new Dictionary<(string ObjectId, string IdentityId), bool>();
        while (reader.Read())
        {
            verdicts[(reader.GetString(0), reader.GetString(1))] = reader.GetString(2) == Right;
        }

        return verdicts;
    }

    /// <summary>Whether an admin has accepted a calibrated threshold.</summary>
    public bool IsCalibrated()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM faces_calibrations);";
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>The latest calibrated threshold accepted; null while none was.</summary>
    public double? CalibratedThreshold()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT threshold FROM faces_calibrations ORDER BY at_ms DESC, rowid DESC LIMIT 1;";
        return command.ExecuteScalar() is double threshold ? threshold : null;
    }

    /// <summary>When the latest calibrated threshold was accepted; null while none was.</summary>
    public DateTimeOffset? CalibratedAt()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(at_ms) FROM faces_calibrations;";
        return command.ExecuteScalar() is long at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null;
    }

    /// <summary>Records that <paramref name="userId"/> accepted <paramref name="threshold"/> in place of <paramref name="previous"/>.</summary>
    public void Accept(double threshold, double previous, int reviewed, int wrong, string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO faces_calibrations (threshold, previous, reviewed, wrong, user_id, at_ms) VALUES ($threshold, $previous, $reviewed, $wrong, $user, $at);
                """;
            command.Parameters.AddWithValue("$threshold", threshold);
            command.Parameters.AddWithValue("$previous", previous);
            command.Parameters.AddWithValue("$reviewed", reviewed);
            command.Parameters.AddWithValue("$wrong", wrong);
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$at", time.GetUtcNow().ToUnixTimeMilliseconds());
            return command.ExecuteNonQuery();
        });
    }
}
