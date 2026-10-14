namespace Bullseye.Control.Host.Api;

// The shapes of api/v1, as web/src/api/types.ts has them. Property names are camelCase on the wire.

/// <summary><paramref name="State"/> is <c>setup</c>, <c>signedOut</c> or <c>signedIn</c>; <paramref name="UserName"/> is null unless signed in.</summary>
public sealed record SessionModel(string State, string? UserName)
{
    public static SessionModel Setup { get; } = new("setup", null);

    public static SessionModel SignedOut { get; } = new("signedOut", null);

    public static SessionModel SignedIn(string userName) => new("signedIn", userName);
}

/// <summary>The body of <c>POST session</c> and <c>POST setup</c>. Either member may be missing from the JSON, which reads as null.</summary>
public sealed record CredentialsModel(string? Username, string? Password)
{
    /// <summary>Without the password, nor the name: a record prints every member, and people type passwords into the name field.</summary>
    public override string ToString() => nameof(CredentialsModel);
}

/// <summary>One refused field of a 422 <c>validation</c> problem. <paramref name="Message"/> is plain text and never repeats the value.</summary>
public sealed record FieldError(string Path, string Message);

public sealed record ListModel<T>(IReadOnlyList<T> Items);

/// <summary>
/// One stream of a device as the media core measures it; a fact is null until it was measured.
/// <paramref name="Role"/> is <c>main</c> or <c>sub</c>; <paramref name="State"/> is <c>connecting</c>,
/// <c>receiving</c>, <c>reconnecting</c> or <c>stopped</c>.
/// </summary>
public sealed record DeviceStreamModel(string Role, string State, string? Codec, int? Width, int? Height, double? FrameRate, double? GopSeconds, double? BitrateKbps);

/// <summary>
/// One row of the Devices table: what is stored about a camera, joined with what the media core
/// measures. <paramref name="Status"/> is <c>online</c>, <c>offline</c> or <c>connecting</c>; why a
/// camera is offline (its login, a refusal, the media core away) is said by an alert of
/// <c>GET health</c> with its <c>cameraId</c>. <paramref name="Kind"/> is <c>camera</c>.
/// <paramref name="LinkQuality"/> and <paramref name="LastEventAt"/> are always null in Phase 1; they
/// are in the contract so the table's columns exist (decision D23).
/// </summary>
public sealed record DeviceModel(string Id, string Kind, string Name, string Status, string Model, string Address, string? LinkQuality, DateTimeOffset? LastEventAt, string RecordingMode, IReadOnlyList<DeviceStreamModel> Streams);

/// <summary>One thing that is wrong. <paramref name="Kind"/> is one of <see cref="AlertKinds"/>, or a newer one; <paramref name="Severity"/> is <c>warning</c> or <c>error</c>.</summary>
public sealed record HealthAlertModel(string Kind, string Severity, string Message, string? CameraId, DateTimeOffset Since);

public sealed record StorageHealthModel(long LimitBytes, long UsedBytes, long? FilesystemBytes, double? ReachDays, int TotalDays);

/// <summary><paramref name="Status"/> is <c>ok</c>, <c>warning</c> or <c>error</c>: the worst of the alerts. <paramref name="Storage"/> is null while the media core cannot be asked.</summary>
public sealed record HealthModel(string Status, IReadOnlyList<HealthAlertModel> Alerts, StorageHealthModel? Storage);

/// <summary>The body of <c>PATCH devices/{id}</c>: the name the camera is shown under. Its id stays.</summary>
public sealed record RenameDeviceModel(string? Name);

/// <summary>
/// The body of <c>PUT devices/{id}/login</c>: a camera's login and stream addresses, given again, as
/// a camera whose login cannot be opened any more needs. <paramref name="SubAddress"/> is null for a
/// camera with one stream.
/// </summary>
public sealed record DeviceLoginModel(string? Username, string? Password, string? MainAddress, string? SubAddress)
{
    /// <summary>Prints none of its members: they are a login and addresses that may hold one.</summary>
    public override string ToString() => nameof(DeviceLoginModel);
}
