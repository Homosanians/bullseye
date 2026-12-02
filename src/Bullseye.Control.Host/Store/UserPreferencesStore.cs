using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// One person's preferences: the theme (<c>system</c>, <c>light</c> or <c>dark</c>) and the language. Null is "never saved": the theme
/// is then the browser's own until the app moves it here once, and the language the browser's.
/// </summary>
public sealed record UserPreferences(string? Theme, string? Language)
{
    public static readonly UserPreferences None = new(null, null);
}

/// <summary>
/// Each user's preferences, one row per user in <c>user_preferences</c>; a user with no row has <see cref="UserPreferences.None"/>.
/// Every read and write names the user it is for; the API passes only the signed-in user's id.
/// </summary>
public sealed class UserPreferencesStore(ControlDatabase database, TimeProvider time)
{
    /// <summary>The user's preferences; none when they have saved none.</summary>
    public UserPreferences Of(string userId)
    {
        ArgumentNullException.ThrowIfNull(userId);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT theme, language FROM user_preferences WHERE user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read()
            ? new UserPreferences(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1))
            : UserPreferences.None;
    }

    /// <summary>
    /// Changes the fields given and keeps the rest (a null is "left out"), in one statement, so two saves of different fields at once
    /// keep both. Returns the preferences as stored after it.
    /// </summary>
    /// <exception cref="SqliteException">There is no such user.</exception>
    public UserPreferences Change(string userId, string? theme, string? language)
    {
        ArgumentNullException.ThrowIfNull(userId);
        long now = time.GetUtcNow().ToUnixTimeMilliseconds();
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO user_preferences (user_id, theme, language, updated_ms) VALUES ($user, $theme, $language, $now)
                ON CONFLICT (user_id) DO UPDATE SET theme = COALESCE(excluded.theme, user_preferences.theme),
                    language = COALESCE(excluded.language, user_preferences.language), updated_ms = excluded.updated_ms
                RETURNING theme, language;
                """;
            command.Parameters.AddWithValue("$user", userId);
            command.Parameters.AddWithValue("$theme", (object?)theme ?? DBNull.Value);
            command.Parameters.AddWithValue("$language", (object?)language ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now);
            using SqliteDataReader reader = command.ExecuteReader();
            reader.Read();
            return new UserPreferences(reader.IsDBNull(0) ? null : reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
        });
    }
}
