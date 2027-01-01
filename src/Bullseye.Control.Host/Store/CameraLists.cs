using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// The lists of cameras a program may reach, in the column <c>cameras</c> of its table: a JSON array of ids, or null for every camera, later
/// ones too. An empty array is no camera.
/// </summary>
internal static class CameraLists
{
    /// <summary>
    /// The ids of a stored list; false for anything but an array of canonical ids. The JSON text <c>null</c> is such a thing: only a column
    /// that is null means all cameras.
    /// </summary>
    public static bool TryRead(string text, out string[] cameras)
    {
        cameras = [];
        try
        {
            if (JsonSerializer.Deserialize<string?[]>(text) is not { } ids || !ids.All(CameraIds.IsCanonical))
            {
                return false;
            }

            cameras = [.. ids.OfType<string>()];
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Whether the two reach the same cameras, in whatever order they name them.</summary>
    public static bool AreSame(IReadOnlyList<string>? one, IReadOnlyList<string>? other) =>
        one is null || other is null ? one is null && other is null : one.ToHashSet(StringComparer.Ordinal).SetEquals(other);

    public static string Write(IEnumerable<string> cameras) => JsonSerializer.Serialize(cameras);

    /// <summary>
    /// Takes a camera's id out of every list of <paramref name="table"/>, whose rows <paramref name="key"/> tells apart, in the caller's
    /// transaction, so that a later camera with the id is not reached. A list left empty is no camera. One that cannot be read is left alone:
    /// it reaches no camera as it is.
    /// </summary>
    public static void Forget(SqliteConnection connection, SqliteTransaction transaction, string table, string key, string cameraId)
    {
        var lists = new List<(object Key, string[] Cameras)>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = $"SELECT {key}, cameras FROM {table} WHERE cameras IS NOT NULL;";
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                if (TryRead(reader.GetString(1), out string[] cameras) && cameras.Contains(cameraId, StringComparer.Ordinal))
                {
                    lists.Add((reader.GetValue(0), cameras));
                }
            }
        }

        foreach ((object id, string[] cameras) in lists)
        {
            using SqliteCommand write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = $"UPDATE {table} SET cameras = $cameras WHERE {key} = $key;";
            write.Parameters.AddWithValue("$cameras", Write(cameras.Where(camera => !string.Equals(camera, cameraId, StringComparison.Ordinal))));
            write.Parameters.AddWithValue("$key", id);
            write.ExecuteNonQuery();
        }
    }
}
