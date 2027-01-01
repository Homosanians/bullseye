using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audio;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// A camera as the control plane knows it, without anything secret; every member is stored in
/// clear and may be shown. <paramref name="Id"/> is fixed for life and is a directory name on the
/// recordings volume: renaming a camera changes <paramref name="Name"/> only.
/// <paramref name="Host"/> is the address the camera is reached on, shown in the Devices table.
/// A camera added by its stream addresses has no device service and no profiles.
/// <para>
/// <paramref name="Host"/> is a host name or an address and nothing more: no port, no login, no
/// path. A port belongs to the device service address and to the stream addresses.
/// <paramref name="DeviceService"/> is an http or https address with a host and without a login,
/// a query or a fragment, so that nothing secret can ride in on a column that is shown.
/// </para>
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
    DateTimeOffset CreatedUtc)
{
    /// <summary>
    /// Null for a camera read whole. Otherwise what in its stored row could not be read, without
    /// the content: such a camera is still listed, with the device service left out or the creation
    /// time at the start of 1970, so that one damaged row does not take the list with it.
    /// </summary>
    public string? Problem { get; init; }

    /// <summary>
    /// The HTTPS certificate a user trusted for this camera's ONVIF service: every
    /// ONVIF connection to the camera accepts exactly this one. Null for a camera reached over plain
    /// HTTP, or whose certificate the box trusts without a pin.
    /// </summary>
    public CameraCertificate? Certificate { get; init; }

    /// <summary>
    /// A certificate the camera presented that is not the trusted one, as the box saw it: the camera
    /// is not connected to with it until a user trusts it (<c>camera-certificate-changed</c>). Null
    /// when nothing else was presented.
    /// </summary>
    public CameraCertificate? OfferedCertificate { get; init; }
}

/// <summary>A login for a camera's streams alone. Not a record on purpose: a record prints every member.</summary>
public sealed class StreamCredential(string userName, string password)
{
    public string UserName { get; } = userName ?? throw new ArgumentNullException(nameof(userName));

    public string Password { get; } = password ?? throw new ArgumentNullException(nameof(password));

    public override string ToString() => nameof(StreamCredential);
}

/// <summary>
/// The id of a deleted camera whose footage may still be on disk, when the camera was deleted, and the name it had then.
/// <paramref name="Name"/> is null for an id retired before names were kept.
/// </summary>
public sealed record RetiredCameraId(string Id, DateTimeOffset RetiredUtc, string? Name);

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

    /// <summary>
    /// A second login, for the streams only: the one a camera's ONVIF stream address carried when
    /// it differs from the ONVIF login. Null when the streams take the ONVIF login.
    /// Sealed with the rest; a secret sealed before it existed opens with none.
    /// </summary>
    public StreamCredential? StreamLogin { get; init; }

    /// <summary>The user name the streams are dialled with: the stream login's, or the login's.</summary>
    public string StreamUserName => StreamLogin?.UserName ?? UserName;

    /// <summary>The password the streams are dialled with: the stream login's, or the login's.</summary>
    public string StreamPassword => StreamLogin?.Password ?? Password;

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
/// The id was a camera's that has been deleted. Its footage is kept under that id until retention
/// removes it, so a new camera must not take the id and with it the footage.
/// </summary>
public sealed class CameraIdRetiredException(string id)
    : Exception($"The id '{id}' was the id of a camera that was deleted and whose footage may still be kept. It is free again when that footage is gone.")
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
/// An id is used once. Deleting a camera keeps its footage (it ages out under retention), filed
/// under the id, so the id is retired in the same transaction and stays refused for new cameras
/// until <see cref="ReleaseRetiredId"/> lets it go, which is for whoever learns that the last
/// footage of that camera is gone.
/// </para>
/// <para>
/// May be used from several threads at once; see <see cref="ControlDatabase"/> for how.
/// <paramref name="time"/> gives the time an id is retired at; the system clock when left out.
/// </para>
/// </summary>
public sealed class CameraStore(ControlDatabase database, SecretBox box, TimeProvider? time = null)
{
    /// <summary>The longest name a camera can have, in characters.</summary>
    public const int MaxNameLength = 200;

    /// <summary>The first and the last millisecond a <see cref="DateTimeOffset"/> can hold, counted from 1970.</summary>
    private const long EarliestMilliseconds = -62_135_596_800_000;
    private const long LatestMilliseconds = 253_402_300_799_999;

    private const string Columns = "id, name, manufacturer, model, host, device_service, main_profile, sub_profile, created_ms, certificate, offered_certificate";

    /// <summary>SQLITE_CONSTRAINT_PRIMARYKEY: the one broken rule that means "this id is taken".</summary>
    private const int PrimaryKeyViolation = 1555;

    /// <summary>The scope a camera's settings layer is stored under; it goes when the camera goes.</summary>
    private const string SettingsScopePrefix = SettingsStore.CameraScopePrefix;

    private static readonly JsonSerializerOptions AudioJson = new() { PropertyNameCaseInsensitive = true };

    private readonly TimeProvider _time = time ?? TimeProvider.System;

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
            cameras.Add(new StoredCamera(camera, TryOpen(camera.Id, reader.GetValue(11) as byte[])));
        }

        return cameras;
    }

    /// <summary>
    /// True when a new camera can have this id: it can be an id at all, and it is neither a camera's
    /// nor retired. An answer for the moment it is asked; <see cref="Add"/> decides.
    /// </summary>
    public bool IsIdFree(string id)
    {
        if (!CameraIds.IsCanonical(id))
        {
            return false;
        }

        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS (SELECT 1 FROM cameras WHERE id = $id) OR EXISTS (SELECT 1 FROM retired_camera_ids WHERE id = $id);";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() is 0L;
    }

    /// <summary>Every id no new camera can have: the cameras' and the retired ones, read in one look.</summary>
    public IReadOnlyCollection<string> TakenIds()
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM cameras UNION SELECT id FROM retired_camera_ids;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            taken.Add(reader.GetString(0));
        }

        return taken;
    }

    /// <summary>The ids of deleted cameras that have not been released, by id.</summary>
    public IReadOnlyList<RetiredCameraId> RetiredIds()
    {
        var retired = new List<RetiredCameraId>();
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, retired_ms, name FROM retired_camera_ids ORDER BY id;";
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            retired.Add(new RetiredCameraId(reader.GetString(0), Time(reader.GetValue(1)) ?? DateTimeOffset.UnixEpoch, reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return retired;
    }

    /// <summary>
    /// Lets a retired id go, so that a new camera may take it. To be called when no footage is left
    /// under the id; nothing here can check that. Not a change of configuration.
    /// </summary>
    /// <returns>False when the id was not retired.</returns>
    public bool ReleaseRetiredId(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM retired_camera_ids WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            if (command.ExecuteNonQuery() == 0)
            {
                return false;
            }

            // No footage is left under the id: it leaves every list, so a later camera that reuses it starts like any new camera.
            ScopesFollow(connection, transaction, id, user => ScopeRules.CameraDeleted(user, id), scope => scope.Forgetting(id));
            return true;
        });
    }

    /// <summary>
    /// The name of a camera whose recordings may be read by this id: an existing camera's, or a deleted one's whose id is still
    /// retired (its footage is kept; its name as it was, or the id). Null for an id that is neither, matched exactly.
    /// </summary>
    public string? PlayableName(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (Find(id) is { } camera)
        {
            return camera.Name;
        }

        RetiredCameraId? retired = RetiredIds().FirstOrDefault(candidate => string.Equals(candidate.Id, id, StringComparison.Ordinal));
        return retired is null ? null : retired.Name ?? retired.Id;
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
    /// <exception cref="CameraExistsException">The id is a camera's.</exception>
    /// <exception cref="CameraIdRetiredException">The id was a deleted camera's and has not been released.</exception>
    /// <exception cref="ArgumentException">
    /// The id cannot be a directory name (<see cref="CameraIds.IsCanonical"/>); the name is empty or
    /// longer than <see cref="MaxNameLength"/>; the host is not a bare host name or address; or the
    /// device service address is not what <see cref="CameraRecord"/> says it must be. The message
    /// repeats the id at most, never a host or an address.
    /// </exception>
    public long Add(CameraRecord camera, CameraSecret secret, string? addedByUserId = null)
    {
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(secret);
        if (!CameraIds.IsCanonical(camera.Id))
        {
            throw new ArgumentException($"'{camera.Id}' cannot be a camera id.", nameof(camera));
        }

        RequireName(camera.Name, nameof(camera));
        if (camera.Manufacturer is null || camera.Model is null)
        {
            throw new ArgumentException("A camera has a manufacturer and a model; either may be empty.", nameof(camera));
        }

        // These two columns are stored in clear and shown, so nothing but a host and an address may be in them.
        if (camera.Host is null || Uri.CheckHostName(camera.Host) == UriHostNameType.Unknown)
        {
            throw new ArgumentException("The host must be a host name or an address and nothing more: no port, no login, no path.", nameof(camera));
        }

        if (camera.DeviceService is { } service && !IsDeviceService(service))
        {
            throw new ArgumentException("The device service address must be an http or https address with a host, without a login, a query or a fragment.", nameof(camera));
        }

        byte[] sealedSecret = Seal(camera.Id, secret);
        long version = database.Write((connection, transaction) =>
        {
            using (SqliteCommand retired = connection.CreateCommand())
            {
                retired.Transaction = transaction;
                retired.CommandText = "SELECT 1 FROM retired_camera_ids WHERE id = $id;";
                retired.Parameters.AddWithValue("$id", camera.Id);
                if (retired.ExecuteScalar() is not null)
                {
                    throw new CameraIdRetiredException(camera.Id);
                }
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO cameras ({Columns}, secret)
                VALUES ($id, $name, $manufacturer, $model, $host, $device, $main, $sub, $created, $certificate, NULL, $secret);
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
            command.Parameters.AddWithValue("$certificate", (object?)camera.Certificate?.ToJson() ?? DBNull.Value);
            command.Parameters.AddWithValue("$secret", sealedSecret);
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException error) when (error.SqliteExtendedErrorCode == PrimaryKeyViolation)
            {
                throw new CameraExistsException(camera.Id);
            }

            // In the same transaction, so no one ever sees the camera without the scopes having taken it in or left it out.
            ScopesFollow(connection, transaction, camera.Id, user => ScopeRules.CameraAdded(user, camera.Id, addedByUserId), scope => scope.Forgetting(camera.Id));
            return database.NextConfigVersion(connection, transaction);
        });

        // After the commit, outside the writer lock.
        Changed?.Invoke();
        return version;
    }

    /// <summary>
    /// Applies what a camera being added or deleted does to every user's view and edit scope, and to every
    /// notification filter (which takes a new camera exactly as a view scope does). A scope is written back only
    /// when it changed. A notification scope that does not read is left alone: its owner sees it as damaged.
    /// The camera's id leaves the list of every access token and added module, added or deleted: each reaches the cameras it was given, never a later one.
    /// </summary>
    private static void ScopesFollow(
        SqliteConnection connection, SqliteTransaction transaction, string cameraId, Func<User, User> users, Func<CameraScope, CameraScope> notifications)
    {
        Tokens.AccessTokens.ForgetCamera(connection, transaction, cameraId);
        Modules.Added.AddedModuleStore.ForgetCamera(connection, transaction, cameraId);

        var rows = new List<(string Id, Role Role, CameraScope View, CameraScope Edit)>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id, role, view_scope, edit_scope FROM users;";
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                if (Enum.TryParse(reader.GetString(1), out Role role) && Enum.IsDefined(role))
                {
                    rows.Add((reader.GetString(0), role, CameraScopeJson.Read(reader.GetString(2)), CameraScopeJson.Read(reader.GetString(3))));
                }
            }
        }

        foreach ((string id, Role role, CameraScope view, CameraScope edit) in rows)
        {
            User changed = users(new User(id, role, view, edit));
            if (changed.ViewScope.Equals(view) && changed.EditScope.Equals(edit))
            {
                continue;
            }

            string newView = CameraScopeJson.Write(changed.ViewScope);
            string newEdit = CameraScopeJson.Write(changed.EditScope);

            using SqliteCommand write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = "UPDATE users SET view_scope = $view, edit_scope = $edit WHERE id = $id;";
            write.Parameters.AddWithValue("$view", newView);
            write.Parameters.AddWithValue("$edit", newEdit);
            write.Parameters.AddWithValue("$id", id);
            write.ExecuteNonQuery();
        }

        var filters = new List<(string UserId, string Text, CameraScope Scope)>();
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT user_id, cameras FROM notification_scopes;";
            using SqliteDataReader reader = read.ExecuteReader();
            while (reader.Read())
            {
                if (CameraScopeJson.TryRead(reader.GetString(1), out CameraScope scope))
                {
                    filters.Add((reader.GetString(0), reader.GetString(1), scope));
                }
            }
        }

        foreach ((string userId, string text, CameraScope scope) in filters)
        {
            string updated = CameraScopeJson.Write(notifications(scope));
            if (updated == text)
            {
                continue;
            }

            using SqliteCommand write = connection.CreateCommand();
            write.Transaction = transaction;
            write.CommandText = "UPDATE notification_scopes SET cameras = $cameras WHERE user_id = $id;";
            write.Parameters.AddWithValue("$cameras", updated);
            write.Parameters.AddWithValue("$id", userId);
            write.ExecuteNonQuery();
        }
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
    /// Raises the restart counter of one stream of a camera (<c>main</c> or <c>sub</c>): the media core connects to that stream
    /// again when it sees a number it does not run (<c>StreamSettings.restart_generation</c>). Kept with the camera, so a restart
    /// of the control plane does not look like a new request.
    /// </summary>
    /// <returns>The new counter, or null when there is no such camera.</returns>
    public ulong? BumpRestartGeneration(string id, string role)
    {
        ArgumentNullException.ThrowIfNull(id);
        string column = role switch
        {
            "main" => "main_generation",
            "sub" => "sub_generation",
            _ => throw new ArgumentException("A stream is main or sub.", nameof(role)),
        };
        return database.Write<ulong?>((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE cameras SET {column} = {column} + 1 WHERE id = $id RETURNING {column};";
            command.Parameters.AddWithValue("$id", id);
            object? raised = command.ExecuteScalar();
            if (raised is not long value)
            {
                return null;
            }

            database.NextConfigVersion(connection, transaction);
            return (ulong)value;
        });
    }

    /// <summary>
    /// Keeps the video codec a user set by hand on a stream. From then on the wanted codecs of the settings (global or the camera's)
    /// leave that stream alone: the camera's own choice, made for this stream, wins over a list made for every camera.
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    public bool KeepVideoCodecByHand(string id, string role, string codec)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(codec);
        string column = VideoByHandColumn(role);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE cameras SET {column} = $codec WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$codec", codec);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>Lets go of the video codec set by hand on a stream, so the wanted codecs apply to it again.</summary>
    /// <returns>False when there is no such camera.</returns>
    public bool ClearVideoCodecByHand(string id, string role)
    {
        ArgumentNullException.ThrowIfNull(id);
        string column = VideoByHandColumn(role);
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"UPDATE cameras SET {column} = NULL WHERE id = $id;";
            command.Parameters.AddWithValue("$id", id);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>The video codec a user set by hand on the stream, or null when none was (or there is no such camera).</summary>
    public string? VideoCodecByHand(string id, string role)
    {
        ArgumentNullException.ThrowIfNull(id);
        string column = VideoByHandColumn(role);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM cameras WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as string;
    }

    private static string VideoByHandColumn(string role) => role switch
    {
        "main" => "main_video_by_hand",
        "sub" => "sub_video_by_hand",
        _ => throw new ArgumentException("A stream is main or sub.", nameof(role)),
    };

    /// <summary>The restart counters of every camera's main and sub stream; a camera not in the answer has none (zero).</summary>
    public IReadOnlyDictionary<string, (ulong Main, ulong Sub)> RestartGenerations()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, main_generation, sub_generation FROM cameras;";
        using SqliteDataReader reader = command.ExecuteReader();
        var found = new Dictionary<string, (ulong, ulong)>(StringComparer.Ordinal);
        while (reader.Read())
        {
            found[reader.GetString(0)] = ((ulong)Math.Max(0, reader.GetInt64(1)), (ulong)Math.Max(0, reader.GetInt64(2)));
        }

        return found;
    }

    /// <summary>
    /// Changes the name a camera is shown under. Its id stays, and with it the directory its footage
    /// is in and the secret sealed to it.
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    /// <exception cref="ArgumentException">The name is empty, only white space, or longer than <see cref="MaxNameLength"/>.</exception>
    public bool Rename(string id, string name)
    {
        ArgumentNullException.ThrowIfNull(id);
        RequireName(name, nameof(name));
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
    /// Keeps <paramref name="offered"/> as the certificate the camera presented instead of the trusted
    /// one, or forgets it when null (the trusted one came back). Not a change of configuration: the
    /// recorder's streams do not depend on it.
    /// </summary>
    /// <returns>False when there is no such camera, or it held that already.</returns>
    public bool SetOfferedCertificate(string id, CameraCertificate? offered)
    {
        ArgumentNullException.ThrowIfNull(id);
        string? json = offered?.ToJson();
        return database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE cameras SET offered_certificate = $offered WHERE id = $id AND offered_certificate IS NOT $offered;";
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$offered", (object?)json ?? DBNull.Value);
            return command.ExecuteNonQuery() > 0;
        });
    }

    /// <summary>
    /// Makes the certificate the camera presented, as the box saw it, the trusted one, when it is the
    /// one with the fingerprint <paramref name="shown"/>: the one a user was shown and confirmed. The
    /// fingerprint only says which observation is meant; what is trusted is what the box saw.
    /// </summary>
    public CertificateTrustOutcome TrustOfferedCertificate(string id, string shown)
    {
        ArgumentNullException.ThrowIfNull(id);
        return database.Write((connection, transaction) =>
        {
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT offered_certificate FROM cameras WHERE id = $id;";
                read.Parameters.AddWithValue("$id", id);
                object? stored = read.ExecuteScalar();
                if (stored is null)
                {
                    return new CertificateTrustOutcome(CertificateTrustResult.NoSuchCamera, null);
                }

                if (CameraCertificate.FromJson(stored as string) is not { } offered)
                {
                    return new CertificateTrustOutcome(CertificateTrustResult.NothingOffered, null);
                }

                if (!string.Equals(CameraCertificate.NormalFingerprint(shown), offered.Sha256, StringComparison.Ordinal))
                {
                    return new CertificateTrustOutcome(CertificateTrustResult.NotTheOneShown, offered);
                }

                using SqliteCommand write = connection.CreateCommand();
                write.Transaction = transaction;
                write.CommandText = "UPDATE cameras SET certificate = $certificate, offered_certificate = NULL WHERE id = $id;";
                write.Parameters.AddWithValue("$id", id);
                write.Parameters.AddWithValue("$certificate", offered.ToJson());
                write.ExecuteNonQuery();
                return new CertificateTrustOutcome(CertificateTrustResult.Trusted, offered);
            }
        });
    }

    /// <summary>What the camera said of its audio when it was last read; null when it has not been read, or what was stored cannot be read.</summary>
    public CameraAudioFacts? AudioFacts(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT facts_json FROM camera_audio WHERE camera_id = $id;";
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteScalar() is not string text)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CameraAudioFacts>(text, AudioJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Keeps what the camera said of its audio, in place of what was kept. When what it says of talk changed, the configuration version
    /// moves on in the same transaction: the media core's talk target comes from it.
    /// </summary>
    /// <returns>False when there is no such camera.</returns>
    public bool SaveAudioFacts(string id, CameraAudioFacts facts)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(facts);
        return database.Write((connection, transaction) =>
        {
            Talk.TalkFacts? before;
            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT facts_json FROM camera_audio WHERE camera_id = $id;";
                read.Parameters.AddWithValue("$id", id);
                before = read.ExecuteScalar() is string text ? ReadAudioFacts(text)?.Talk : null;
            }

            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO camera_audio (camera_id, facts_json, read_ms)
                SELECT $id, $json, $read WHERE EXISTS (SELECT 1 FROM cameras WHERE id = $id)
                ON CONFLICT (camera_id) DO UPDATE SET facts_json = excluded.facts_json, read_ms = excluded.read_ms;
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(facts, AudioJson));
            command.Parameters.AddWithValue("$read", facts.ReadAt.ToUnixTimeMilliseconds());
            bool saved = command.ExecuteNonQuery() > 0;
            if (saved && !Equals(before, facts.Talk))
            {
                database.NextConfigVersion(connection, transaction);
            }

            return saved;
        });
    }

    /// <summary>What every camera's check found of talk: a camera never checked, or whose facts cannot be read, is not listed.</summary>
    public IReadOnlyDictionary<string, Talk.TalkFacts> AllTalkFacts()
    {
        using SqliteConnection connection = database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT camera_id, facts_json FROM camera_audio;";
        using SqliteDataReader reader = command.ExecuteReader();
        var found = new Dictionary<string, Talk.TalkFacts>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (!reader.IsDBNull(1) && ReadAudioFacts(reader.GetString(1))?.Talk is { } talk)
            {
                found[reader.GetString(0)] = talk;
            }
        }

        return found;
    }

    private static CameraAudioFacts? ReadAudioFacts(string text)
    {
        try
        {
            return JsonSerializer.Deserialize<CameraAudioFacts>(text, AudioJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Forgets the camera, its secret, its settings layer and its zones, and retires its id, all in one
    /// transaction. Its footage is not this store's and stays where it is, under the id.
    /// </summary>
    /// <returns>The new configuration version, or null when there was no such camera.</returns>
    public long? Delete(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        long? version = database.Write<long?>((connection, transaction) =>
        {
            // The name is kept with the retired id, so the footage left behind is still named (the storage report).
            object? name;
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM cameras WHERE id = $id RETURNING name;";
                command.Parameters.AddWithValue("$id", id);
                name = command.ExecuteScalar();
                if (name is null)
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

            // Its zones have no foreign key: they go here, in the same transaction.
            using (SqliteCommand zones = connection.CreateCommand())
            {
                zones.Transaction = transaction;
                zones.CommandText = "DELETE FROM zones WHERE camera_id = $id;";
                zones.Parameters.AddWithValue("$id", id);
                zones.ExecuteNonQuery();
            }

            // Its sub-to-main offset has no foreign key either; a measurement landing later is refused (StreamOffsetStore).
            using (SqliteCommand offsets = connection.CreateCommand())
            {
                offsets.Transaction = transaction;
                offsets.CommandText = "DELETE FROM camera_stream_offsets WHERE camera_id = $id;";
                offsets.Parameters.AddWithValue("$id", id);
                offsets.ExecuteNonQuery();
            }

            using (SqliteCommand retire = connection.CreateCommand())
            {
                retire.Transaction = transaction;
                retire.CommandText = """
                    INSERT INTO retired_camera_ids (id, retired_ms, name) VALUES ($id, $retired, $name)
                    ON CONFLICT (id) DO UPDATE SET retired_ms = excluded.retired_ms, name = excluded.name;
                    """;
                retire.Parameters.AddWithValue("$id", id);
                retire.Parameters.AddWithValue("$name", name);
                retire.Parameters.AddWithValue("$retired", _time.GetUtcNow().ToUnixTimeMilliseconds());
                retire.ExecuteNonQuery();
            }

            // The id stays in the users' scopes while it is retired: its footage is watched by whoever could watch the camera
            //. It leaves them when the id is released (ReleaseRetiredId), and a camera that takes the id later
            // starts like any new camera (ScopeRules.CameraAdded). Notification filters let it go now: a deleted camera has no events.
            // Access tokens do too: a token was made for the camera, not for what is left of it.
            ScopesFollow(connection, transaction, id, static user => user, scope => scope.Forgetting(id));
            return database.NextConfigVersion(connection, transaction);
        });

        // After the commit, outside the writer lock.
        if (version is not null)
        {
            Changed?.Invoke();
        }

        return version;
    }

    /// <summary>
    /// Raised when a camera was added or deleted, after the commit, on the writing thread (wakes on it).
    /// A handler only takes note.
    /// </summary>
    public event Action? Changed;

    /// <summary>
    /// A row as a camera. The two columns that have a form, the device service address and the
    /// creation time, are read without trust: one that does not have its form is left out and named
    /// in <see cref="CameraRecord.Problem"/>, never thrown and never repeated.
    /// </summary>
    private static CameraRecord Read(SqliteDataReader reader)
    {
        var problems = new List<string>();
        Uri? service = null;
        if (!reader.IsDBNull(5))
        {
            if (reader.GetValue(5) is string text && Uri.TryCreate(text, UriKind.Absolute, out Uri? address) && IsDeviceService(address))
            {
                service = address;
            }
            else
            {
                problems.Add("The stored device service address is not an http or https address without a login; it is left out.");
            }
        }

        DateTimeOffset? created = Time(reader.GetValue(8));
        if (created is null)
        {
            problems.Add("The stored creation time is not a time; the start of 1970 stands in for it.");
        }

        CameraCertificate? trusted = StoredCertificate(reader, 9, "trusted", problems);
        CameraCertificate? offered = StoredCertificate(reader, 10, "newly presented", problems);

        return new CameraRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            service,
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            created ?? DateTimeOffset.UnixEpoch)
        {
            Problem = problems.Count == 0 ? null : string.Join(' ', problems),
            Certificate = trusted,
            OfferedCertificate = offered,
        };
    }

    /// <summary>The certificate a column holds; one that cannot be read is left out and named.</summary>
    private static CameraCertificate? StoredCertificate(SqliteDataReader reader, int column, string what, List<string> problems)
    {
        if (reader.IsDBNull(column))
        {
            return null;
        }

        CameraCertificate? certificate = CameraCertificate.FromJson(reader.GetValue(column) as string);
        if (certificate is null)
        {
            problems.Add($"The stored {what} HTTPS certificate cannot be read; it is left out.");
        }

        return certificate;
    }

    /// <summary>Null when the stored value is not a count of milliseconds a time can hold.</summary>
    private static DateTimeOffset? Time(object stored) =>
        stored is long milliseconds and >= EarliestMilliseconds and <= LatestMilliseconds
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
            : null;

    private static bool IsDeviceService(Uri address) =>
        address.IsAbsoluteUri
        && address.Scheme is "http" or "https"
        && address.Host.Length > 0
        && address.UserInfo.Length == 0
        && address.Query.Length == 0
        && address.Fragment.Length == 0;

    private static void RequireName(string? name, string parameter)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
        {
            throw new ArgumentException($"A camera's name is not empty and at most {MaxNameLength} characters long.", parameter);
        }
    }

    private byte[] Seal(string id, CameraSecret secret)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new SecretModel
        {
            User = secret.UserName,
            Password = secret.Password,
            Main = secret.MainAddress.OriginalString,
            Sub = secret.SubAddress?.OriginalString,
            StreamUser = secret.StreamLogin?.UserName,
            StreamPassword = secret.StreamLogin?.Password,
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
                : new CameraSecret(model.User!, model.Password!, new Uri(model.Main!), model.Sub is null ? null : new Uri(model.Sub))
                {
                    StreamLogin = model.StreamUser is null ? null : new StreamCredential(model.StreamUser, model.StreamPassword ?? string.Empty),
                };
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

        public string? StreamUser { get; init; }

        public string? StreamPassword { get; init; }
    }
}
