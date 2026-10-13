using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A camera as the control plane knows it, without anything secret; every member is stored in
/// clear and may be shown. <paramref name="Id"/> is fixed for life and is a directory name on the
/// recordings volume: renaming a camera changes <paramref name="Name"/> only.
/// <paramref name="Host"/> is the address the camera is reached on, shown in the Devices table.
/// A camera added by its stream addresses has no device service and no profiles.
/// </summary>
public sealed record CameraRecord(
    string Id,
    string Name,
    string Manufacturer,
    string Model,
    string Host,
    Uri? DeviceService,
    string? MainProfile,
    string? SubProfile,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Everything about a camera that is kept sealed: its login and its stream addresses. The
/// addresses are in here because some cameras put parameters that work like a password into
/// them. A login itself is never part of an address: it is the user name and the password.
/// Not a record on purpose: a record prints every member.
/// </summary>
/// <exception cref="ArgumentException">
/// An address is not an rtsp or rtsps address with a host, or holds a login. The message never quotes the address.
/// </exception>
public sealed class CameraSecret(string userName, string password, Uri mainAddress, Uri? subAddress)
{
    /// <summary>Empty for a camera that asks for no login.</summary>
    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public Uri MainAddress { get; } = StreamAddress(mainAddress ?? throw new ArgumentNullException(nameof(mainAddress)), nameof(mainAddress));

    /// <summary>Null for a camera with one stream.</summary>
    public Uri? SubAddress { get; } = subAddress is null ? null : StreamAddress(subAddress, nameof(subAddress));

    public override string ToString() => nameof(CameraSecret);

    private static Uri StreamAddress(Uri address, string parameter)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("rtsp" or "rtsps") || string.IsNullOrEmpty(address.Host))
        {
            throw new ArgumentException("A stream address must be an rtsp or rtsps address with a host.", parameter);
        }

        if (address.UserInfo.Length > 0)
        {
            throw new ArgumentException("A stream address must not hold a login; the login is the user name and the password.", parameter);
        }

        return address;
    }
}

/// <summary>
/// A camera with its secret, or without it when the sealed value did not open: the key file is
/// not the one it was sealed with, or the row was changed. Such a camera is still a camera; it
/// has to be given its login again (<see cref="CameraStore.ReplaceSecret"/>).
/// </summary>
public sealed class StoredCamera(CameraRecord camera, CameraSecret? secret)
{
    public CameraRecord Camera { get; } = camera ?? throw new ArgumentNullException(nameof(camera));

    /// <summary>Null when <see cref="NeedsLogin"/>.</summary>
    public CameraSecret? Secret { get; } = secret;

    public bool NeedsLogin => Secret is null;

    public override string ToString() => NeedsLogin ? $"{Camera.Id} (needs its login again)" : Camera.Id;
}

public sealed class CameraExistsException(string id) : Exception($"A camera with the id '{id}' exists already.")
{
    public string Id { get; } = id;
}

/// <summary>
/// The cameras table. The secret column holds <see cref="CameraSecret"/> as JSON, sealed with the
/// camera's id as associated data, so a row's secret opens for that row only; every seal has a
/// nonce of its own. Nothing of a secret is in any other column, in a statement's text or in an
/// exception this class throws. Every value reaches SQLite as a parameter.
/// <para>
/// Adding, deleting and replacing a secret take the next configuration version in the same
/// transaction as the change. Renaming does not: the media core does not know a camera's name.
/// </para>
/// <para>
/// May be used from several threads at once; see <see cref="ControlDatabase"/> for how.
/// </para>
/// </summary>
public sealed class CameraStore(ControlDatabase database, SecretBox box)
{
    private const string Columns = "id, name, manufacturer, model, host, device_service, main_profile, sub_profile, created_ms";

    /// <summary>SQLITE_CONSTRAINT_PRIMARYKEY: the one broken rule that means "this id is taken".</summary>
    private const int PrimaryKeyViolation = 1555;

    /// <summary>The scope a camera's settings layer is stored under; it goes when the camera goes.</summary>
    private const string SettingsScopePrefix = "camera:";

    /// <summary>Every camera, by id, without its secret. A secret that does not open is no obstacle.</summary>
    public IReadOnlyList<CameraRecord> List()
    {
        var cameras = new List<CameraRecord>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM cameras ORDER BY id;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            cameras.Add(Read(reader));
        }

        return cameras;
    }

    /// <summary>
    /// Every camera, by id, each with its secret. A camera whose secret does not open is in the
    /// list all the same, marked <see cref="StoredCamera.NeedsLogin"/>; this never throws for it.
    /// </summary>
    public IReadOnlyList<StoredCamera> ListWithSecrets()
    {
        var cameras = new List<StoredCamera>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns}, secret FROM cameras ORDER BY id;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            CameraRecord camera = Read(reader);
            cameras.Add(new StoredCamera(camera, TryOpen(camera.Id, reader.GetValue(9) as byte[])));
        }

        return cameras;
    }

    public CameraRecord? Find(string id)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM cameras WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>True when a camera reached on this host is already stored. Host names compare without regard to case.</summary>
    public bool HasHost(string host)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM cameras WHERE host = $host;";
        command.Parameters.AddWithValue("$host", host);
        return command.ExecuteScalar() is not null;
    }

    /// <returns>The new configuration version.</returns>
    /// <exception cref="CameraExistsException">The id is taken.</exception>
    /// <exception cref="ArgumentException">
    /// The id cannot be a directory name (<see cref="CameraIds.IsCanonical"/>), or the device service
    /// address holds a login.
    /// </exception>
    public long Add(CameraRecord camera, CameraSecret secret)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(secret);
        if (!CameraIds.IsCanonical(camera.Id))
        {
            throw new ArgumentException($"'{camera.Id}' cannot be a camera id.", nameof(camera));
        }

        if (camera.Name is null || camera.Manufacturer is null || camera.Model is null || string.IsNullOrEmpty(camera.Host))
        {
            throw new ArgumentException("A camera has a name, a manufacturer, a model and a host; only the host must not be empty.", nameof(camera));
        }

        // This column is stored in clear and shown, so a login must not ride in on it.
        if (camera.DeviceService is { } service && (!service.IsAbsoluteUri || service.UserInfo.Length > 0))
        {
            throw new ArgumentException("The device service address must be a whole address without a login in it.", nameof(camera));
        }

        byte[] sealedSecret = Seal(camera.Id, secret);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO cameras ({Columns}, secret)
                VALUES ($id, $name, $manufacturer, $model, $host, $device, $main, $sub, $created, $secret);
                """;
            command.Parameters.AddWithValue("$id", camera.Id);
            command.Parameters.AddWithValue("$name", camera.Name);
            command.Parameters.AddWithValue("$manufacturer", camera.Manufacturer);
            command.Parameters.AddWithValue("$model", camera.Model);
            command.Parameters.AddWithValue("$host", camera.Host);
            command.Parameters.AddWithValue("$device", (object?)camera.DeviceService?.OriginalString ?? DBNull.Value);
            command.Parameters.AddWithValue("$main", (object?)camera.MainProfile ?? DBNull.Value);
            command.Parameters.AddWithValue("$sub", (object?)camera.SubProfile ?? DBNull.Value);
            command.Parameters.AddWithValue("$created", camera.CreatedUtc.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$secret", sealedSecret);
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException error) when (error.SqliteExtendedErrorCode == PrimaryKeyViolation)
            {
                throw new CameraExistsException(camera.Id);
            }

            return database.NextConfigVersion(connection, transaction);
        });
    }

    /// <exception cref="KeyNotFoundException">There is no such camera.</exception>
    /// <exception cref="SecretBoxException">
    /// The secret does not open: the camera needs its login again. Where one camera's trouble must
    /// not stop the others, use <see cref="ListWithSecrets"/>.
    /// </exception>
    public CameraSecret Secret(string id)
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT secret FROM cameras WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        object stored = command.ExecuteScalar() ?? throw new KeyNotFoundException($"There is no camera '{id}'.");
        return TryOpen(id, stored as byte[]) ?? throw new SecretBoxException();
    }

    /// <summary>Gives a camera a new login and new stream addresses: what a camera that needs its login again is given.</summary>
    /// <returns>The new configuration version, or null when there is no such camera.</returns>
    public long? ReplaceSecret(string id, CameraSecret secret)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(secret);
        byte[] sealedSecret = Seal(id, secret);
        return database.Write<long?>((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE cameras SET secret = $secret WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$secret", sealedSecret);
            return command.ExecuteNonQuery() == 0 ? null : database.NextConfigVersion(connection, transaction);
        });
    }

    /// <summary>
    /// Changes the name a camera is shown under. Its id stays, and with it the directory its footage
    /// is in and the secret sealed to it.
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    public bool Rename(string id, string name)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(name);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE cameras SET name = $name WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$name", name);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>
    /// Forgets the camera, its secret and its settings layer, so that a later camera with the same
    /// id starts without overrides. Its footage is not this store's and stays where it is.
    /// </summary>
    /// <returns>The new configuration version, or null when there was no such camera.</returns>
    public long? Delete(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write<long?>((connection, transaction) =>
        {
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM cameras WHERE id = $id;";
                command.Parameters.AddWithValue("$id", id);
                if (command.ExecuteNonQuery() == 0)
                {
                    return null;
                }
            }

            using (SqliteCommand settings = connection.CreateCommand())
            {
                settings.Transaction = transaction;
                settings.CommandText = "DELETE FROM settings WHERE scope = $scope;";
                settings.Parameters.AddWithValue("$scope", SettingsScopePrefix + id);
                settings.ExecuteNonQuery();
            }

            return database.NextConfigVersion(connection, transaction);
        });
    }

    private static CameraRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : new Uri(reader.GetString(5)),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)));

    private byte[] Seal(string id, CameraSecret secret)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new SecretModel
        {
            User = secret.UserName,
            Password = secret.Password,
            Main = secret.MainAddress.OriginalString,
            Sub = secret.SubAddress?.OriginalString,
        });
        try
        {
            return box.Seal(plain, Encoding.UTF8.GetBytes(id));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>
    /// Null when the sealed value does not open for this id, or opens and is not a secret. Why is
    /// dropped on purpose: no cause is passed on, so nothing of the content can travel in one.
    /// </summary>
    private CameraSecret? TryOpen(string id, byte[]? sealedSecret)
    {
        if (sealedSecret is null)
        {
            return null;
        }

        byte[] plain;
        try
        {
            plain = box.Open(sealedSecret, Encoding.UTF8.GetBytes(id));
        }
        catch (SecretBoxException)
        {
            return null;
        }

        try
        {
            SecretModel? model = JsonSerializer.Deserialize<SecretModel>(plain);
            return model is null
                ? null
                : new CameraSecret(model.User!, model.Password!, new Uri(model.Main!), model.Sub is null ? null : new Uri(model.Sub));
        }
        catch (Exception error) when (error is JsonException or UriFormatException or ArgumentException)
        {
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>What is sealed. A class and not a record, so that it has no member-printing <c>ToString</c>.</summary>
    private sealed class SecretModel
    {
        public string? User { get; init; }

        public string? Password { get; init; }

        public string? Main { get; init; }

        public string? Sub { get; init; }
    }
}
