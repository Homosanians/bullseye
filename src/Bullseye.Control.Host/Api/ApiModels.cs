using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

// The shapes of api/v1, as web/src/api/types.ts has them. Property names are camelCase on the wire.

/// <summary>
/// <paramref name="State"/> is <c>setup</c>, <c>signedOut</c> or <c>signedIn</c>; <paramref name="UserName"/> and <paramref name="Me"/> are null unless signed in.
/// <see cref="Version"/> is the running version, <c>X.Y.Z[-pre][+commit]</c>, for a signed-in user only: the answer anyone can read names
/// no build, which would tell an attacker which known bugs fit it. Signed in, the app links to the source of that commit (AGPL section 13).
/// </summary>
public sealed record SessionModel(string State, string? UserName, MeModel? Me = null)
{
    public string? Version { get; init; }

    public static SessionModel Setup { get; } = new("setup", null);

    public static SessionModel SignedOut { get; } = new("signedOut", null);

    /// <summary>
    /// The session of <paramref name="user"/>, with the box's playback values every user follows (<paramref name="eventLeadIn"/>) and their
    /// level of each of <paramref name="features"/> (the core's when null).
    /// </summary>
    public static SessionModel SignedIn(UserRecord user, TimeSpan eventLeadIn, IReadOnlyList<UserFeature>? features = null, string? theme = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new("signedIn", user.Name, MeModel.Of(user, eventLeadIn, features) with { Theme = theme }) { Version = Hosting.ProductVersion.Current.ToString() };
    }
}

/// <summary>
/// The signed-in user as the web app needs them. <c>Permissions</c> lists every permission held, all of them for an admin.
/// <paramref name="Playback"/> (add-only) carries the global playback values every user follows, since only admins may read the settings.
/// <paramref name="Features"/> (add-only, permissions layer 1): the user's level of every feature the box declares, by feature id
/// (<c>none</c>, <c>view</c>, <c>manage</c>), so the app shows what the box will allow.
/// <paramref name="Theme"/> (add-only): the user's own theme (<c>system</c>, <c>light</c>, <c>dark</c>; null: never saved), so the app's first
/// paint after sign-in has it without waiting for <c>me/preferences</c>.
/// </summary>
public sealed record MeModel(string Id, string Name, string? Email, string Level, IReadOnlyList<string> Permissions, bool IsAdmin, bool MustChangePassword, MePlaybackModel? Playback = null, IReadOnlyDictionary<string, string>? Features = null, string? Theme = null)
{
    public static MeModel Of(UserRecord user, TimeSpan eventLeadIn, IReadOnlyList<UserFeature>? features = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new(
            user.Id,
            user.Name,
            user.Email,
            UserWire.LevelText(user.Level),
            PermissionRules.WireNames(user.Role == Role.Admin ? Domain.Access.Permissions.All : user.Permissions),
            user.Role == Role.Admin,
            user.MustChangePassword,
            new MePlaybackModel((int)Math.Round(eventLeadIn.TotalSeconds, MidpointRounding.AwayFromZero)),
            UserWire.FeaturesOf(user, features));
    }
}

/// <summary>
/// The playback values of the box that every user follows: <paramref name="EventLeadInSeconds"/> is <c>playback.event_lead_in</c>, how many seconds
/// before its start opening an event plays from.
/// </summary>
public sealed record MePlaybackModel(int EventLeadInSeconds);

/// <summary>A camera scope on the wire: <c>kind</c> is <c>allExcept</c> or <c>noneExcept</c>.</summary>
public sealed record CameraScopeModel(string? Kind, IReadOnlyList<string>? Cameras);

/// <summary>
/// One user as an admin sees them. Never holds a password, a hash or a token. <paramref name="Features"/> (add-only, permissions layer 1):
/// their level of every feature the box declares, by feature id, as it is in effect (chosen, else the preset's default; manage for an admin).
/// </summary>
public sealed record UserSummaryModel(
    string Id,
    string Name,
    string? Email,
    string Level,
    IReadOnlyList<string> Permissions,
    CameraScopeModel ViewScope,
    CameraScopeModel EditScope,
    string Status,
    DateTimeOffset? LastActiveAt,
    bool IsYou,
    IReadOnlyDictionary<string, string>? Features = null)
{
    public static UserSummaryModel Of(UserRecord user, string signedInUserId, IReadOnlyList<UserFeature>? features = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        return new(
            user.Id,
            user.Name,
            user.Email,
            UserWire.LevelText(user.Level),
            PermissionRules.WireNames(user.Role == Role.Admin ? Domain.Access.Permissions.All : user.Permissions),
            UserWire.ScopeOf(user.ViewScope),
            UserWire.ScopeOf(user.EditScope),
            user.Status switch
            {
                UserStatus.Active => "active",
                UserStatus.Invited => "invited",
                _ => "disabled",
            },
            user.LastActiveUtc,
            string.Equals(user.Id, signedInUserId, StringComparison.Ordinal),
            UserWire.FeaturesOf(user, features));
    }
}

/// <summary>
/// A feature users are given a level of (permissions layer 1), as the Users panel draws it: its id, its name, what view and manage let a
/// user do, its default by preset, and the module that declares it (null for the core's). The words are the manifest's (or the core's) in
/// English; the app shows its own catalog's where it has them.
/// </summary>
public sealed record UserFeatureModel(string Id, string Name, string View, string Manage, UserFeatureDefaultsModel Defaults, string? Module)
{
    public static UserFeatureModel Of(UserFeature feature, ModuleRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(feature);
        ArgumentNullException.ThrowIfNull(registry);
        UserFeatureDefaultsModel defaults = new(FeatureRules.WireName(feature.Defaults.ViewOnly), FeatureRules.WireName(feature.Defaults.LiveOnly));
        if (registry.All.FirstOrDefault(module => module.UserAccess?.Feature == feature.Id) is { UserAccess: { } access } module)
        {
            return new(feature.Id, access.Name, access.View, access.Manage, defaults, module.Id);
        }

        return feature.Id == FeatureRules.Cases.Id
            ? new(feature.Id, "Cases", "Their own cases: make them, change them, add clips and notes, share them and delete them.", "Every case: see, change and delete anyone's.", defaults, null)
            : new(feature.Id, feature.Id, "View", "Manage", defaults, null);
    }
}

/// <summary>A feature's level by preset when nobody chose one: <c>none</c>, <c>view</c> or <c>manage</c>. Full is an admin, who manages.</summary>
public sealed record UserFeatureDefaultsModel(string ViewOnly, string LiveOnly);

/// <summary>An invite as it is shown once: the link holds the token in its fragment, so no server or proxy ever logs it.</summary>
public sealed record InviteModel(string Link, DateTimeOffset ExpiresAt, bool Emailed, string? EmailNotice = null);

public sealed record UserCreatedModel(UserSummaryModel User, InviteModel? Invite);

/// <summary>
/// The body of <c>POST users</c>. Without <c>Password</c> the user is invited. <c>Features</c> (add-only): levels by feature id; a feature
/// left out follows the preset.
/// </summary>
public sealed record NewUserRequest(string? Name, string? Email, string? Level, IReadOnlyList<string>? Permissions, CameraScopeModel? ViewScope, CameraScopeModel? EditScope, string? Password, IReadOnlyDictionary<string, string?>? Features = null)
{
    /// <summary>Without the password: a record prints every member.</summary>
    public override string ToString() => nameof(NewUserRequest);
}

/// <summary>
/// The body of <c>PATCH users/{userId}</c>. A member that is missing is left as it is. <c>Email</c> is a
/// <see cref="System.Text.Json.JsonElement"/> so that a missing member (leave it) and <c>null</c> (remove it) differ. <c>Features</c>
/// (add-only): levels by feature id; a feature left out keeps its level, and null clears it back to the preset's default.
/// </summary>
public sealed record UpdateUserRequest(string? Name, System.Text.Json.JsonElement Email, string? Level, IReadOnlyList<string>? Permissions, CameraScopeModel? ViewScope, CameraScopeModel? EditScope, bool? Disabled, IReadOnlyDictionary<string, string?>? Features = null);

/// <summary>The body of <c>PUT users/{userId}/password</c>.</summary>
public sealed record SetPasswordRequest(string? NewPassword)
{
    public override string ToString() => nameof(SetPasswordRequest);
}

/// <summary>The body of <c>PUT session/password</c>.</summary>
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword)
{
    public override string ToString() => nameof(ChangePasswordRequest);
}

/// <summary>The body of <c>POST invites/inspect</c>. The token never leaves a body or a header.</summary>
public sealed record InviteInspectRequest(string? Token)
{
    public override string ToString() => nameof(InviteInspectRequest);
}

/// <summary>The body of <c>POST invites/accept</c>.</summary>
public sealed record InviteAcceptRequest(string? Token, string? Password)
{
    public override string ToString() => nameof(InviteAcceptRequest);
}

/// <summary>What <c>POST invites/inspect</c> answers for a live invite.</summary>
public sealed record InviteInspectModel(string UserName, DateTimeOffset ExpiresAt);

/// <summary>Names on the wire for the users API.</summary>
internal static class UserWire
{
    public static string LevelText(AccessLevel level) => level switch
    {
        AccessLevel.Full => "full",
        AccessLevel.ViewOnly => "viewOnly",
        AccessLevel.LiveOnly => "liveOnly",
        _ => "custom",
    };

    public static bool TryLevel(string? text, out AccessLevel level)
    {
        level = text switch
        {
            "full" => AccessLevel.Full,
            "viewOnly" => AccessLevel.ViewOnly,
            "liveOnly" => AccessLevel.LiveOnly,
            "custom" => AccessLevel.Custom,
            _ => (AccessLevel)(-1),
        };
        return Enum.IsDefined(level);
    }

    /// <summary>The user's level of each feature in effect, by id: the core's features when <paramref name="features"/> is null.</summary>
    public static IReadOnlyDictionary<string, string> FeaturesOf(UserRecord user, IReadOnlyList<UserFeature>? features) =>
        (features ?? FeatureRules.Core).ToDictionary(feature => feature.Id, feature => FeatureRules.WireName(user.LevelOf(feature)), StringComparer.Ordinal);

    public static CameraScopeModel ScopeOf(CameraScope scope) => new(
        scope.Kind == ScopeKind.AllExcept ? "allExcept" : "noneExcept",
        [.. scope.Cameras.Order(StringComparer.Ordinal)]);
}

/// <summary>The body of <c>POST session</c>. Either member may be missing from the JSON, which reads as null.</summary>
public sealed record CredentialsModel(string? Username, string? Password)
{
    /// <summary>Without the password, nor the name: a record prints every member, and people type passwords into the name field.</summary>
    public override string ToString() => nameof(CredentialsModel);
}

/// <summary>
/// The body of <c>POST setup</c>: the first admin's name and password, and the one-time code the box printed to its log at start
/// (<paramref name="SetupCode"/>). Any member may be missing from the JSON, which reads as null.
/// </summary>
public sealed record SetupModel(string? Username, string? Password, string? SetupCode)
{
    /// <summary>Without the password, the code, nor the name: a record prints every member.</summary>
    public override string ToString() => nameof(SetupModel);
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
/// measures. <paramref name="Status"/> is <c>online</c> (a stream receives), <c>connecting</c> (none yet,
/// for less than the offline delay), <c>unreachable</c> (none for the delay or longer),
/// <c>needs-attention</c> (a refused login or a changed certificate; <paramref name="StatusReason"/> says
/// which, in the alerts' words), <c>disabled</c> (recording mode Never) or <c>unknown</c> (the media core
/// does not answer). A reader that meets another value shows it grey. <paramref name="Kind"/> is <c>camera</c>.
/// <paramref name="LinkQuality"/> and <paramref name="LastEventAt"/> are always null today; they
/// are in the contract so the table's columns exist.
/// <paramref name="Certificate"/> is the HTTPS certificate trusted for the camera's ONVIF service,
/// null when there is none; <paramref name="OfferedCertificate"/> is one the camera presented instead,
/// which is not used until a user trusts it (<c>POST devices/{id}/certificate</c>).
/// <paramref name="Dropped"/> is true for a camera that received since the host started and now is <c>connecting</c> or <c>unreachable</c>: a problem, where a camera that never connected is only starting up until the offline delay passes.
/// <paramref name="PrivacyMasks"/> are the camera's privacy masks, each a polygon of fractions of the picture, which the browser lays over its live and recorded video in opaque black; null when it has none.
/// <paramref name="RecordedStreams"/> is which streams the camera records (<c>recording.streams</c>): <c>main</c>, <c>sub</c> or <c>both</c>.
/// For a camera the caller may not edit, <paramref name="Address"/> is empty and both certificates are null: they may see it, not where it is.
/// </summary>
public sealed record DeviceModel(string Id, string Kind, string Name, string Status, string Model, string Address, string? LinkQuality, DateTimeOffset? LastEventAt, string RecordingMode, IReadOnlyList<DeviceStreamModel> Streams, CertificateModel? Certificate = null, CertificateModel? OfferedCertificate = null, string? StatusReason = null, bool Dropped = false, IReadOnlyList<IReadOnlyList<ZonePointModel>>? PrivacyMasks = null, string? RecordedStreams = null);

/// <summary>
/// A camera's HTTPS certificate as the box saw it: its SHA-256 fingerprint in 64
/// upper-case hexadecimal digits, its subject, and the dates it is valid between. Not a secret.
/// </summary>
public sealed record CertificateModel(string Sha256, string Subject, DateTimeOffset NotBefore, DateTimeOffset NotAfter)
{
    public static CertificateModel? Of(CameraCertificate? certificate) =>
        certificate is null ? null : new CertificateModel(certificate.Sha256, certificate.Subject, certificate.NotBefore, certificate.NotAfter);
}

/// <summary>
/// The body of a request to trust a certificate the box saw: <paramref name="Sha256"/> is the
/// fingerprint the user was shown. It only says which certificate is meant: what is trusted is
/// what the box saw, and nothing is trusted when that is another one.
/// </summary>
public sealed record TrustCertificateRequest(string? Sha256);

/// <summary>
/// One thing that is wrong. <paramref name="Kind"/> is one of <see cref="AlertKinds"/>, or a newer one; <paramref name="Severity"/> is <c>warning</c> or <c>error</c>.
/// What it is of, when it is of one thing: <paramref name="CameraId"/> a camera, <paramref name="ModuleId"/> an AI module (its stuck and
/// over-usual problems); two of a kind are told apart by them, and the app titles each with the name.
/// </summary>
public sealed record HealthAlertModel(string Kind, string Severity, string Message, string? CameraId, DateTimeOffset Since, string? ModuleId = null);

/// <summary>
/// <paramref name="LimitBytes"/> is the effective limit. <paramref name="LimitedByFreeSpace"/> is true when that is what the
/// recordings location can hold, less than the configured limit (set as a size or as the share of the volume).
/// </summary>
public sealed record StorageHealthModel(long LimitBytes, long UsedBytes, long? FilesystemBytes, double? ReachDays, int TotalDays, bool LimitedByFreeSpace)
{
    /// <summary><c>space</c> or <c>days</c>: how the recorder is ageing footage out now.</summary>
    public string Strategy { get; init; } = "days";

    /// <summary>Under <c>space</c>: what each stream is given and how long that holds.</summary>
    public IReadOnlyList<StreamEstimateModel> Streams { get; init; } = [];

    /// <summary>The deleted cameras whose footage is in <see cref="Streams"/> until it ages out or is deleted, by id; under either strategy.</summary>
    public IReadOnlyList<DeletedCameraModel> DeletedCameras { get; init; } = [];

    /// <summary>
    /// Whether expiring audio frees disk space here: false when the filesystem refuses hole punching, so expired audio
    /// keeps its space until its footage goes. Null while no audio has been expired since the media core started.
    /// </summary>
    public bool? AudioSpaceFreed { get; init; }

    /// <summary>The bytes of the footage cases lock. Null from a recorder older than the figure.</summary>
    public long? LockedBytes { get; init; }

    /// <summary>
    /// Of <see cref="LockedBytes"/>, what only the cases keep: footage regular and event retention would already have deleted, the
    /// real cost of the cases. Null while it is not known (the recorder's index is still filling) or from an older recorder.
    /// </summary>
    public long? CasesOnlyBytes { get; init; }
}

/// <summary>
/// A deleted camera whose footage is still on the volume. <paramref name="Name"/> is the name it had when it was deleted,
/// null for a camera deleted before names were kept.
/// </summary>
public sealed record DeletedCameraModel(string CameraId, string? Name, DateTimeOffset DeletedAt);

/// <summary>
/// The space strategy's figures for one stream. <paramref name="EstimatedDays"/> and
/// <paramref name="BytesPerDay"/> are an early estimate from the stream's live bitrate while the camera has less than an hour of data
/// (<see cref="Provisional"/>), null when it has no live bitrate either ("estimating"), and null for a settled
/// stream, which takes no part in the sharing (its camera is switched off, or wrote nothing in a day). <paramref name="BytesPerDay"/> is
/// otherwise measured over the last week.
/// <paramref name="Oldest"/> is the start of the oldest footage of the stream on the volume.
/// </summary>
public sealed record StreamEstimateModel(string CameraId, string Stream, long BudgetBytes, long UsedBytes, double? BytesPerDay, double? EstimatedDays, DateTimeOffset? Oldest, bool Settled)
{
    /// <summary>The part of <see cref="BytesPerDay"/> that is event footage, whatever the event mode; null when not measured.</summary>
    public double? EventBytesPerDay { get; init; }

    /// <summary>
    /// The event footage the stream keeps now as its event mode counts it; null when the mode keeps none of this stream's
    /// (off, a quality without it, a deleted camera), zero when it would but there is none.
    /// </summary>
    public long? EventUsedBytes { get; init; }

    /// <summary>The start of the oldest of that event footage; null when there is none.</summary>
    public DateTimeOffset? EventOldest { get; init; }

    /// <summary>The start of the stream's oldest continuous footage, which older event footage can outlive; null when there is none.</summary>
    public DateTimeOffset? ContinuousOldest { get; init; }

    /// <summary>
    /// True while <see cref="BytesPerDay"/> and <see cref="EstimatedDays"/> are an early estimate from the live bitrate, before the
    /// camera has an hour of footage to measure; the measured rate replaces it.
    /// </summary>
    public bool Provisional { get; init; }
}

/// <summary>
/// <paramref name="Status"/> is <c>ok</c>, <c>warning</c> or <c>error</c>: the worst of the alerts. <paramref name="Storage"/> is null while the media core cannot be asked.
/// <paramref name="SiteId"/> is the box's id, for an admin; anyone else gets null.
/// </summary>
public sealed record HealthModel(string Status, IReadOnlyList<HealthAlertModel> Alerts, StorageHealthModel? Storage, string? SiteId = null);

/// <summary>
/// The answer of <c>GET health/ready</c>, the container's health check. <paramref name="Ready"/> is true whenever the
/// control plane answers: a media core that is away does not make the box unready, because a runtime that restarts
/// an unready container would stop the recording too. <paramref name="MediaCore"/> is <c>answers</c> when the media
/// core answered the link's last pass and <c>away</c> otherwise (also before the first pass is over).
/// </summary>
public sealed record ReadyModel(bool Ready, string MediaCore);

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

// The adoption wizard. No answer holds a login or a stream address; no request prints its members.

/// <summary>
/// A camera that is not adopted yet. <paramref name="Address"/> is the host it is reached on,
/// without a port; <paramref name="Port"/> is the port of its ONVIF device service, and
/// <paramref name="Secure"/> says it is reached over HTTPS. <paramref name="Tried"/> is set by a
/// probe only: the ports it asked, in order, with what each answered. <paramref name="Certificate"/>
/// is the HTTPS certificate the user trusted for it, null when none was.
/// </summary>
public sealed record DiscoveredCameraModel(string Id, string Name, string Model, string Address, int? Port = null, bool Secure = false, IReadOnlyList<PortTriedModel>? Tried = null, CertificateModel? Certificate = null);

/// <summary>
/// One port a probe or a scan asked. <paramref name="Answer"/> is <c>onvif</c>,
/// <c>onvifLoginRefused</c>, <c>loginWall</c>, <c>nothing</c>, <c>webPage</c>, <c>httpStatus</c>,
/// <c>soapFault</c>, <c>notOnvif</c> or <c>untrustedCertificate</c>; <paramref name="Words"/> says it in a sentence.
/// </summary>
public sealed record PortTriedModel(int Port, bool Secure, string Answer, string Words);

/// <summary>
/// The body of <c>POST discovery/probe</c>: an IP address or a host name, optionally with a
/// port (<c>host:port</c>, or <paramref name="Port"/>). Without one, the known ONVIF ports are tried.
/// </summary>
public sealed record ProbeRequest(string? Address, int? Port = null)
{
    public override string ToString() => nameof(ProbeRequest);
}

/// <summary>
/// The body of <c>POST discovery/scan</c>. <paramref name="Kind"/> is <c>ports</c> (every TCP
/// port of the camera at <paramref name="Address"/>) or <c>network</c> (the cameras of
/// <paramref name="Range"/>, a local IPv4 network such as <c>192.0.2.0/24</c>, at most a /16, or several separated by commas).
/// </summary>
public sealed record ScanRequest(string? Kind, string? Address = null, string? Range = null)
{
    public override string ToString() => nameof(ScanRequest);
}

/// <summary>
/// The scan of this box: one at a time. <paramref name="State"/> is <c>running</c>, <c>done</c>,
/// <c>cancelled</c> or <c>failed</c>; <paramref name="Done"/> of <paramref name="Total"/> steps
/// (ports or addresses) are behind it. <paramref name="Cameras"/> are the cameras it found so far,
/// adoptable by their ids; <paramref name="Message"/> says what it found, in plain words.
/// </summary>
public sealed record ScanModel(string Kind, string State, long Done, long Total, IReadOnlyList<DiscoveredCameraModel> Cameras, string? Message, IReadOnlyList<int>? OpenPorts = null);

/// <summary>
/// What the wizard knows of the networks it can scan. <paramref name="Suggested"/> is the range
/// to offer (the network the box is on, with its real prefix length; the address from <c>BULLSEYE_CERT_ADDRESSES</c> as a /24 only when no LAN interface is visible; the box's own
/// private /24 when that network is wider than a /16), or null; <paramref name="CameraNetworks"/> are the /24s of cameras found or adopted; <paramref name="Networks"/> are the box's own private
/// IPv4 networks as /24s; <paramref name="InContainer"/> is true when the box runs in a container,
/// where it cannot see the host's network.
/// <para>
/// The search strategy of Settings › Finding cameras, which the wizard follows and
/// whose settings its users may not read: <paramref name="Multicast"/> false means opening Add camera
/// sends no WS-Discovery probe; <paramref name="ScanOnOpen"/> true means it starts the network scan
/// of <paramref name="Suggested"/> at once. A range set there is the one suggested.
/// </para>
/// </summary>
public sealed record ScanNetworksModel(string? Suggested, IReadOnlyList<string> Networks, bool InContainer, bool Multicast = true, bool ScanOnOpen = false, bool NetworkScan = false, IReadOnlyList<string>? CameraNetworks = null);

/// <summary>The body of <c>POST adoptions</c>: a camera found by discovery or a probe, and its ONVIF login.</summary>
public sealed record StartAdoptionRequest(string? CameraId, string? Username, string? Password)
{
    /// <summary>Prints none of its members: people type passwords into the name field.</summary>
    public override string ToString() => nameof(StartAdoptionRequest);
}

/// <summary>
/// The body of <c>POST adoptions/manual</c>: a camera without usable ONVIF, by its stream addresses.
/// <paramref name="SubAddress"/> null: one stream, main and sub at once.
/// </summary>
public sealed record ManualAdoptionRequest(string? Name, string? MainAddress, string? SubAddress, string? Username, string? Password)
{
    /// <summary>Prints none of its members: they are a login and addresses that may hold one.</summary>
    public override string ToString() => nameof(ManualAdoptionRequest);
}

/// <summary>One media profile the camera offers. <paramref name="Codec"/> is as the camera names it, for display.</summary>
public sealed record StreamProfileModel(string Token, string Name, string? Codec, int? Width, int? Height, int? FrameRate);

/// <summary>Which profile is recorded as main and which as sub; equal tokens for a camera with one stream.</summary>
public sealed record StreamRolesModel(string MainProfileToken, string SubProfileToken);

/// <summary>The optional body of <c>POST adoptions/{id}/confirm</c>: the name the camera is stored under, instead of the one it gave itself.</summary>
public sealed record ConfirmAdoptionRequest(string? Name);

/// <summary>The body of <c>PUT adoptions/{id}/roles</c>.</summary>
public sealed record AssignRolesModel(string? MainProfileToken, string? SubProfileToken);

/// <summary>An adoption in progress. The credential stays on the server, for at most fifteen minutes.</summary>
public sealed record AdoptionModel(string Id, DiscoveredCameraModel Camera, IReadOnlyList<StreamProfileModel> Profiles, StreamRolesModel Roles);

/// <summary>
/// What one assigned stream showed in the test. <paramref name="Codec"/> is the RFC 6381 string the
/// media core measured (<c>avc1.64001F</c>, <c>hvc1.1.6.L150.90</c>), null when no picture arrived;
/// the other facts are null when not measured. <paramref name="Problem"/> says in words why the
/// stream did not connect, null when it did.
/// </summary>
public sealed record StreamTestResultModel(string Role, bool Connected, string? Codec, int? Width, int? Height, double? FrameRate, double? GopSeconds, double? BitrateKbps, string? Problem);

/// <summary>
/// The test's answer: one entry per assigned stream, main first. <paramref name="StorageBytesPerDay"/>
/// is decimal bytes for a day of every stream at its measured bitrate, null unless every stream was
/// measured. <paramref name="Passed"/>: every assigned stream delivered a picture.
/// </summary>
public sealed record StreamTestModel(IReadOnlyList<StreamTestResultModel> Streams, long? StorageBytesPerDay, bool Passed);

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
/// layer that cannot be read. <paramref name="ConfirmBeyondPreset"/> true saves a value beyond the
/// chosen jurisdiction preset, which is otherwise refused (409 <see cref="Problems.BeyondPreset"/>)
/// and is audited when saved. All or nothing. A member other than these five is refused, so a
/// body that forgot to put the settings in <c>values</c> is not taken for an empty change.
/// </summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateSettingsModel(Dictionary<string, System.Text.Json.JsonElement>? Values, IReadOnlyList<string>? Inherit, long? Revision, bool? DiscardUnreadable, bool? ConfirmBeyondPreset = null)
{
    /// <summary>Without the values: a free-text setting holds whatever a user pasted.</summary>
    public override string ToString() => nameof(UpdateSettingsModel);
}

/// <summary>
/// A mode's own values (<c>GET</c>/<c>PUT settings/modes/{modeId}</c>, 2026-11-23): <paramref name="Values"/> holds only the settings the mode
/// sets, by path; a setting it leaves out is as without a mode. Only <c>autotrack.enabled</c> varies by mode, read by automatic follows alone.
/// </summary>
public sealed record ModeSettingsModel(string Mode, IReadOnlyDictionary<string, object?> Values);

/// <summary>The body of <c>PUT settings/modes/{modeId}</c>: the mode's values, replacing what it had; a path left out is no longer set in the mode.</summary>
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ModeSettingsRequest(Dictionary<string, System.Text.Json.JsonElement>? Values);

// Coverage and the segment list. Times are UTC with milliseconds: 2026-10-13T08:00:00.250Z.

/// <summary>A stretch of time: <paramref name="Start"/> is its first millisecond, <paramref name="End"/> the millisecond after its last.</summary>
public sealed record TimeRangeModel(DateTimeOffset Start, DateTimeOffset End);

/// <summary>Where one stream has footage, oldest first, never overlapping. <paramref name="Role"/> is <c>main</c> or <c>sub</c>.</summary>
public sealed record CoverageStreamModel(string Role, IReadOnlyList<TimeRangeModel> Ranges);

/// <summary>
/// Footage of one stream that reached the recorder and was not stored; it is a hole in that
/// stream's coverage too. <paramref name="Cause"/> is the media core's <c>DropCause</c> in
/// camelCase: <c>storageFailure</c>, <c>writerBehind</c>, <c>groupRefused</c>,
/// <c>groupOversize</c>, <c>loneKeyframe</c>, or a newer one.
/// </summary>
public sealed record DropModel(string Role, DateTimeOffset Start, DateTimeOffset End, string Cause);

/// <summary>Where a camera has footage in the range asked, per stream, and where footage was dropped.</summary>
public sealed record CoverageModel(IReadOnlyList<CoverageStreamModel> Streams, IReadOnlyList<DropModel> Drops);

/// <summary>
/// The footage of one stream from the start of its oldest segment (<paramref name="Start"/>) to the end of its newest
/// (<paramref name="End"/>), the one being written included. <paramref name="Role"/> is <c>main</c> or <c>sub</c>.
/// </summary>
public sealed record StreamExtentModel(string Role, DateTimeOffset Start, DateTimeOffset End);

/// <summary>How far back and how far forward a camera's footage reaches, per stream; a stream without footage is not listed.</summary>
public sealed record FootageExtentModel(IReadOnlyList<StreamExtentModel> Streams);

/// <summary>
/// One segment file. <paramref name="Open"/> is true while it is being written: its
/// <paramref name="DurationMs"/> and <paramref name="SizeBytes"/> are as of its last whole
/// fragment, and grow. The file is <c>devices/{id}/recordings/{stream}/{start in Unix ms}.mp4</c>.
/// </summary>
/// <remarks>
/// <paramref name="Audio"/>: the segment's recorded audio, or null when it has none. A share link's
/// listing says null for every segment: a share serves the video only.
/// </remarks>
public sealed record RecordedSegmentModel(DateTimeOffset Start, long DurationMs, long SizeBytes, bool Open, SegmentAudioModel? Audio);

/// <summary>
/// The segments of one stream that overlap the range asked about, oldest first. <paramref name="IndexIncomplete"/>: the recorder's
/// index is still being rebuilt after a restart, so older segments may be missing; playback uses what is there and asks again.
/// </summary>
public sealed record SegmentListModel(IReadOnlyList<RecordedSegmentModel> Items, bool IndexIncomplete);

/// <summary>
/// The audio a segment recorded: the codec as the camera sent it (<c>PCMA</c>, <c>PCMU</c>, <c>AAC</c>, <c>OPUS</c>,
/// <c>G726-32</c> …), its rate in hertz and channels. <paramref name="Expired"/>: the audio was removed by its own
/// retention and the segment plays without sound.
/// </summary>
public sealed record SegmentAudioModel(string Codec, int SampleRate, int Channels, bool Expired);
