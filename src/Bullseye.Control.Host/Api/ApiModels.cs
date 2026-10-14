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
/// <param name="CameraId">
/// Set when the refusal is about a camera's own settings that the request did not change, such as a
/// global change that leaves a camera's override invalid; null for the layer or fields the request
/// itself is about.
/// </param>
public sealed record FieldError(string Path, string Message, string? CameraId = null);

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

/// <summary>
/// One setting as a layer sees it. <paramref name="Value"/> is the value in effect: a number, a
/// boolean, a string, a list (of strings, or of records such as <c>{ "source": "onvif_profile_m" }</c>),
/// or null for an optional setting with no value. <paramref name="Source"/> is the layer the value
/// comes from: <c>default</c>, <c>global</c> or, on a camera's settings, <c>camera</c>. An optional
/// setting the layer unsets is null with that layer as its source.
/// </summary>
public sealed record SettingValueModel(string Path, object? Value, string Source, string Unit, string Description);

/// <summary>
/// The settings of the global layer or of one camera. <paramref name="Revision"/> is the layer's
/// revision (0 when nothing is stored), which changes only when a save changes the layer.
/// <paramref name="Unreadable"/> is true when the stored layer has parts that cannot be read: the
/// values are then what could be read, defaults where the damage is.
/// </summary>
public sealed record SettingsModel(IReadOnlyList<SettingValueModel> Values, long Revision, bool Unreadable);

/// <summary>
/// The body of <c>PATCH settings</c> and <c>PATCH devices/{id}/settings</c>. A setting in
/// <paramref name="Values"/> is set in the layer (a list replaces the list as a whole); a JSON null
/// there unsets an optional setting in the layer and is refused for any other; a path in
/// <paramref name="Inherit"/> is taken out of the layer, so it is inherited again. A path in both is
/// refused. <paramref name="Revision"/>, when given, must be the layer's revision; leave it out to
/// overwrite. <paramref name="DiscardUnreadable"/> true lets the save drop the parts of the stored
/// layer that cannot be read. All or nothing. A member other than these four is refused, so a
/// body that forgot to put the settings in <c>values</c> is not taken for an empty change.
/// </summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateSettingsModel(Dictionary<string, System.Text.Json.JsonElement>? Values, IReadOnlyList<string>? Inherit, long? Revision, bool? DiscardUnreadable)
{
    /// <summary>Without the values: a free-text setting holds whatever a user pasted.</summary>
    public override string ToString() => nameof(UpdateSettingsModel);
}
