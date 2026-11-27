using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Folds the write-ahead log back into the database file and empties it (<c>wal_checkpoint(TRUNCATE)</c>), so the pages a biometric
/// delete freed (zeroed by <c>secure_delete</c>) no longer keep their old bytes in the log. Run after a person's delete and after the
/// face retention sweeps (1h Task 3). A reader holding the log makes it busy; it is tried again a few times, then left to the next.
/// </summary>
public static class WalCheckpoint
{
    private const int Attempts = 5;

    /// <summary>
    /// One try that never waits (no busy timeout, no sleep), for a request's thread: true when the log was emptied, false when a reader
    /// or a writer kept it busy (the caller tries again later, off the request).
    /// </summary>
    public static bool TryOnce(Func<SqliteConnection> connect)
    {
        ArgumentNullException.ThrowIfNull(connect);
        try
        {
            using SqliteConnection connection = connect();
            using (SqliteCommand patience = connection.CreateCommand())
            {
                patience.CommandText = "PRAGMA busy_timeout = 0;";
                patience.ExecuteNonQuery();
            }

            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            using SqliteDataReader reader = command.ExecuteReader();
            return reader.Read() && reader.GetInt64(0) == 0;
        }
        catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
        {
            return false;
        }
    }

    /// <summary>True when the log was emptied; false when readers kept it busy every time.</summary>
    public static bool Truncate(Func<SqliteConnection> connect)
    {
        ArgumentNullException.ThrowIfNull(connect);
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            try
            {
                using SqliteConnection connection = connect();
                using SqliteCommand command = connection.CreateCommand();
                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                using SqliteDataReader reader = command.ExecuteReader();
                if (reader.Read() && reader.GetInt64(0) == 0)
                {
                    return true;
                }
            }
            catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6)
            {
                // SQLITE_BUSY or SQLITE_LOCKED: try again below.
            }

            Thread.Sleep(TimeSpan.FromMilliseconds(50 * (attempt + 1)));
        }

        return false;
    }
}
