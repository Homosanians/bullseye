using System.Text;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>How the connection to the mail server is made. There is no plain one: the login never travels in clear.</summary>
public enum MailSecurity
{
    /// <summary>A plain connection that must turn to TLS (STARTTLS, usually port 587) before anything secret is sent.</summary>
    StartTls,

    /// <summary>TLS from the first byte (usually port 465).</summary>
    Tls,
}

/// <summary>
/// The mail server as it is stored. The password is not here: <paramref name="PasswordSet"/> says whether one is stored, and
/// <see cref="MailServerStore.Password"/> opens it for the one place that sends.
/// </summary>
public sealed record MailServerSettings(string Host, int Port, MailSecurity Security, string UserName, string FromAddress, bool PasswordSet)
{
    public override string ToString() => nameof(MailServerSettings);
}

/// <summary>What a save does to the stored password.</summary>
public abstract record PasswordChange
{
    private PasswordChange()
    {
    }

    /// <summary>The stored password stays as it is.</summary>
    public sealed record Keep : PasswordChange;

    /// <summary>The stored password is removed.</summary>
    public sealed record Clear : PasswordChange;

    /// <summary>The password becomes this one.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "The name is the one the task's interface gives: PasswordChange.Keep, Clear and Set.")]
    public sealed record Set(string Value) : PasswordChange
    {
        public override string ToString() => nameof(Set);
    }
}

/// <summary>
/// The box's mail server (<c>mail_server</c>: one row at most). The password is sealed with a <see cref="SecretBox"/> made for
/// <see cref="SecretPurposes.MailCredential"/>, with <c>mail-server</c> as associated data, and is never part of a
/// <see cref="MailServerSettings"/>, a log line or an answer. May be used from several threads at once.
/// </summary>
public sealed class MailServerStore(ControlDatabase database, TimeProvider time, SecretBox box)
{
    private static readonly byte[] Context = Encoding.UTF8.GetBytes("mail-server");

    /// <summary>The settings, or null when no mail server is set.</summary>
    public MailServerSettings? Read()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT host, port, security, user_name, from_address, secret IS NOT NULL FROM mail_server WHERE id = 1;";
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        MailSecurity security = reader.GetString(2) == "tls" ? MailSecurity.Tls : MailSecurity.StartTls;
        return new MailServerSettings(reader.GetString(0), (int)reader.GetInt64(1), security, reader.GetString(3), reader.GetString(4), reader.GetInt64(5) != 0);
    }

    /// <summary>The password, opened from the sealed column; null when none is stored. Never logged.</summary>
    /// <exception cref="SecretBoxException">The stored password does not open with this box's key.</exception>
    public string? Password()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT secret FROM mail_server WHERE id = 1;";
        if (command.ExecuteScalar() is not byte[] sealedPassword)
        {
            return null;
        }

        return Encoding.UTF8.GetString(box.Open(sealedPassword, Context));
    }

    /// <summary>Stores the mail server, replacing what was there.</summary>
    public MailServerSettings Save(string host, int port, MailSecurity security, string userName, string fromAddress, PasswordChange password)
    {
        ArgumentException.ThrowIfNullOrEmpty(host);
        ArgumentNullException.ThrowIfNull(userName);
        ArgumentException.ThrowIfNullOrEmpty(fromAddress);
        ArgumentNullException.ThrowIfNull(password);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        byte[]? sealedPassword = password is PasswordChange.Set { Value.Length: > 0 } set
            ? box.Seal(Encoding.UTF8.GetBytes(set.Value), Context)
            : null;
        database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;

            // Keep leaves the sealed column as it is; Clear and an empty Set null it; a Set replaces it.
            command.CommandText = """
                INSERT INTO mail_server (id, host, port, security, user_name, secret, from_address, updated_ms)
                VALUES (1, $host, $port, $security, $user, $secret, $from, $now)
                ON CONFLICT (id) DO UPDATE SET host = excluded.host, port = excluded.port, security = excluded.security,
                    user_name = excluded.user_name, from_address = excluded.from_address, updated_ms = excluded.updated_ms,
                    secret = CASE $change WHEN 'keep' THEN mail_server.secret ELSE excluded.secret END;
                """;
            command.Parameters.AddWithValue("$host", host);
            command.Parameters.AddWithValue("$port", port);
            command.Parameters.AddWithValue("$security", security == MailSecurity.Tls ? "tls" : "starttls");
            command.Parameters.AddWithValue("$user", userName);
            command.Parameters.AddWithValue("$from", fromAddress);
            command.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$change", password is PasswordChange.Keep ? "keep" : "replace");
            command.Parameters.Add("$secret", SqliteType.Blob).Value = (object?)sealedPassword ?? DBNull.Value;
            command.ExecuteNonQuery();
            return 0;
        });
        return Read()!;
    }

    /// <summary>Removes the mail server and its password. False when none was set.</summary>
    public bool Delete() => database.Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM mail_server WHERE id = 1;";
        return command.ExecuteNonQuery() > 0;
    });
}
