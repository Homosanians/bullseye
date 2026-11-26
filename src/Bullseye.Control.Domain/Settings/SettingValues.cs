using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Settings;

/// <summary>What a camera records.</summary>
public enum RecordingMode
{
    Always,
    EventsOnly,
    Never,
}

/// <summary>Which of a camera's streams are recorded. Tiered retention needs both.</summary>
public enum RecordedStreams
{
    Main,
    Sub,
    Both,
}

public static class RecordedStreamsExtensions
{
    public static bool Includes(this RecordedStreams streams, StreamRole role) => streams switch
    {
        RecordedStreams.Both => role is StreamRole.Main or StreamRole.Sub,
        RecordedStreams.Main => role == StreamRole.Main,
        RecordedStreams.Sub => role == StreamRole.Sub,
        _ => false,
    };
}

/// <summary>
/// Where an event comes from. Source and kind stay separate facts on every event, and
/// events from different sources are never merged.
/// </summary>
public enum EventSource
{
    /// <summary><c>onvif_profile_t</c>: the camera's basic motion and tamper events.</summary>
    OnvifProfileT,

    /// <summary><c>onvif_profile_m</c>: the camera's analytics, with metadata.</summary>
    OnvifProfileM,

    /// <summary><c>server_motion</c>: motion detected on the server.</summary>
    ServerMotion,

    /// <summary><c>server_analytics</c>: every server-side analysis kind.</summary>
    ServerAnalytics,
}

/// <summary>The names events carry for each <see cref="EventSource"/>, as the settings write them.</summary>
public static class EventSourceNames
{
    /// <summary>The source of a name events carry; false for one the counted list cannot name (<c>system</c>).</summary>
    public static bool TryParse(string? name, out EventSource source)
    {
        (bool known, source) = name switch
        {
            "onvif_profile_t" => (true, EventSource.OnvifProfileT),
            "onvif_profile_m" => (true, EventSource.OnvifProfileM),
            "server_motion" => (true, EventSource.ServerMotion),
            "server_analytics" => (true, EventSource.ServerAnalytics),
            _ => (false, default),
        };
        return known;
    }

    /// <summary>The name events carry for a source: the inverse of <see cref="TryParse"/>.</summary>
    public static string Name(EventSource source) => source switch
    {
        EventSource.OnvifProfileT => "onvif_profile_t",
        EventSource.OnvifProfileM => "onvif_profile_m",
        EventSource.ServerMotion => "server_motion",
        EventSource.ServerAnalytics => "server_analytics",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not an event source."),
    };
}

/// <summary>
/// One entry of the counted-events list: a source, and one kind from it or all of them.
/// The list is a union: an event counts when any entry matches it, so an "any kind"
/// entry next to a specific kind of the same source still counts every kind.
/// </summary>
/// <param name="Source">Where the event comes from.</param>
/// <param name="Kind">
/// A kind as the source names it (<c>person</c>, <c>vehicle</c>, <c>face</c>, <c>plate</c>, …),
/// in lower case and compared by ordinal, or null for every kind of the source.
/// </param>
public sealed record CountedEvent(EventSource Source, string? Kind = null)
{
    public bool Matches(EventSource source, string? kind) =>
        Source == source && (Kind is null || string.Equals(Kind, kind, StringComparison.Ordinal));
}

/// <summary>
/// What a layer says about a setting that may have no value at all: either a value, or
/// "no value here" (<see cref="OptionalValue.Unset{T}"/>, which is also the default of
/// this type). Leaving the setting out of the layer is the third state and means
/// inherit. So a camera can return to "unset" a setting that the global layer gives a number.
/// </summary>
public readonly record struct OptionalValue<T>
    where T : struct
{
    private readonly T _value;

    public OptionalValue(T value)
    {
        _value = value;
        HasValue = true;
    }

    public bool HasValue { get; }

    /// <summary>The value, or null when unset.</summary>
    public T? Value => HasValue ? _value : null;

    public static implicit operator OptionalValue<T>(T value) => new(value);

    public override string ToString() => HasValue ? $"{_value}" : "unset";
}

public static class OptionalValue
{
    /// <summary>No value: the setting is explicitly unset at this layer.</summary>
    public static OptionalValue<T> Unset<T>()
        where T : struct => default;

    /// <summary>A value when there is one, otherwise unset.</summary>
    public static OptionalValue<T> From<T>(T? value)
        where T : struct => value is T given ? new OptionalValue<T>(given) : default;
}

/// <summary>
/// How the box trusts the certificate of a camera reached over HTTPS. There is
/// no "accept any certificate": it would hand the camera's login to anyone on the network.
/// </summary>
public enum CameraTlsTrust
{
    /// <summary>
    /// A certificate the box does not trust is shown with its fingerprint; once the user confirms
    /// it, it is pinned and only that certificate is accepted from then on.
    /// </summary>
    TrustOnFirstUse,

    /// <summary>Only a certificate the box trusts already (a chain to a trusted root, for the camera's name) is accepted; a pinned one must match as well.</summary>
    RequireTrusted,
}

/// <summary>
/// How the space limit is divided between cameras under the space strategy (<c>retention.camera_sharing</c>).
/// One disk, so it is a global setting.
/// </summary>
public enum RetentionCameraSharing
{
    /// <summary>Every camera keeps the same number of days; busy cameras get more of the disk.</summary>
    EqualTime,

    /// <summary>Every camera gets the same share of the disk; busy cameras keep fewer days.</summary>
    EqualSpace,
}

/// <summary>
/// What <c>retention.high_quality_share</c> divides within a camera (<c>retention.quality_split</c>).
/// </summary>
public enum RetentionQualitySplit
{
    /// <summary>The share is the part of the history in which the main stream is kept.</summary>
    Time,

    /// <summary>The share is the part of the camera's space that holds the main stream.</summary>
    Space,
}

/// <summary>
/// How footage ages out (<c>retention.strategy</c>). One disk has one strategy, so it is a global setting.
/// </summary>
public enum RetentionStrategy
{
    /// <summary>
    /// The box shares the space limit between the cameras by their measured bitrate, and within a camera by
    /// <c>retention.high_quality_share</c>. The days settings are kept and not applied.
    /// </summary>
    Space,

    /// <summary>Footage is kept for <c>retention.total_days</c>, with the high/low quality feature.</summary>
    Days,
}

/// <summary>How event footage is kept (<c>retention.event_mode</c>), under either strategy.</summary>
public enum RetentionEventMode
{
    /// <summary>Event footage ages like any other footage. The starting value.</summary>
    Off,

    /// <summary>Each stream's event footage is kept for its own days, and within them goes for space after the regular footage.</summary>
    Days,

    /// <summary>Event footage may take at most a share of the space for recordings; within it, it goes for space after regular footage.</summary>
    Share,
}

/// <summary>Which streams' event footage the mode keeps (<c>retention.event_quality</c>).</summary>
public enum RetentionEventQuality
{
    /// <summary>Both streams, split as the camera's footage is, or by <c>retention.event_hq_share</c>. The starting value.</summary>
    Split,

    /// <summary>The main stream's only.</summary>
    High,

    /// <summary>The sub stream's only.</summary>
    Low,
}

/// <summary>Which stream of a camera the live view plays (Task 52). It never changes what is recorded.</summary>
public enum LiveQuality
{
    /// <summary>The sub stream in the grid and the main stream in the large view, and a tile hovered or pressed opens main out of sight.</summary>
    Auto,

    /// <summary>The main stream everywhere, the grid included. Thumbnails beside the large view stay on sub.</summary>
    High,

    /// <summary>The sub stream everywhere, the large view included; the viewer can still switch for the current showing.</summary>
    Low,
}

/// <summary>
/// Whose timestamps a camera's footage gets (<c>cameras.timestamps</c>, Task 69). Cheap firmware often runs its media clock at the
/// wrong rate, which would store a minute of video as half a minute.
/// </summary>
public enum CameraTimestamps
{
    /// <summary>The camera's own, and when its clock is found to run steadily more than 2 % off, scaled by the measured rate; the time the frames arrive when the rate keeps changing.</summary>
    Auto,

    /// <summary>Always the camera's own timestamps, however its clock runs.</summary>
    Camera,

    /// <summary>Always the time the frames arrive, smoothed. For a camera whose timestamps are of no use.</summary>
    Arrival,
}

/// <summary>Which stream keeps its write queue when a slow disk exhausts the shared budget.</summary>
public enum SlowDiskPriority
{
    ProtectLowQuality,
    ProtectHighQuality,
    Equal,
}

/// <summary>
/// How long the faces of unknown people are kept: a number of days, where 0 discards
/// them at once, or indefinitely.
/// </summary>
public readonly record struct UnknownFaceRetention
{
    private UnknownFaceRetention(int days, bool isIndefinite)
    {
        Days = days;
        IsIndefinite = isIndefinite;
    }

    public static UnknownFaceRetention Indefinite { get; } = new(0, true);

    /// <summary>The number of days. Meaningless when <see cref="IsIndefinite"/>.</summary>
    public int Days { get; }

    public bool IsIndefinite { get; }

    /// <summary>Any number is accepted here; the validator reports a negative one.</summary>
    public static UnknownFaceRetention OfDays(int days) => new(days, false);
}

/// <summary>
/// Log severities in rising order, with the same names and order as
/// Microsoft.Extensions.Logging.LogLevel. Kept separate so this project needs no logging package.
/// </summary>
public enum LogSeverity
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Critical,
    None,
}

/// <summary>
/// One severity rule as a setting. The host maps it one to one onto
/// Bullseye.Diagnostics.LogRule: a category prefix makes a scope rule, an attribute
/// name and value make an attribute rule.
/// </summary>
public sealed record LogRuleSetting(
    LogSeverity MinimumLevel,
    string? CategoryPrefix = null,
    string? AttributeName = null,
    string? AttributeValue = null);

/// <summary>
/// What automatic updates do (<c>updates.auto</c>): <see cref="Off"/>, nothing (no notice in the shell either);
/// <see cref="Notify"/>, the default, the version check and the notice; <see cref="Install"/>, those and the nightly install. An earlier
/// on/off value is read as <see cref="Install"/> (true) or <see cref="Off"/> (false).
/// </summary>
public enum UpdateAuto
{
    Off,
    Notify,
    Install,
}

/// <summary>Which releases the version check offers (<c>updates.channel</c>).</summary>
public enum UpdateChannel
{
    /// <summary>Releases only, <c>vX.Y.Z</c>.</summary>
    Stable,

    /// <summary>Releases and prereleases, <c>vX.Y.Z-rc.N</c> or <c>-beta.N</c>.</summary>
    Beta,
}

/// <summary>When a live tile shows the camera name and its status (Task 63).</summary>
public enum LiveLabels
{
    /// <summary>The label shows all the time.</summary>
    Always,

    /// <summary>The name and "Live" show on hover or focus; any other status always shows.</summary>
    Hover,

    /// <summary>No name and no "Live"; any other status shows as a compact badge.</summary>
    Off,
}

/// <summary>The control the PTZ panel shows (Task 89).</summary>
public enum PtzPad
{
    /// <summary>Drag a stick to move the camera.</summary>
    Joystick,

    /// <summary>Up, down, left, right, zoom and home buttons.</summary>
    Buttons,
}

/// <summary>Whether face recognition's middle tier runs on a camera (<see cref="SettingPaths.FaceMiddleTier"/>, 1h D5).</summary>
public enum MiddleTierMode
{
    /// <summary>On for cameras whose main stream is 4 MP or less.</summary>
    Auto,

    /// <summary>On whatever the camera's resolution.</summary>
    On,

    /// <summary>Off: single faces only.</summary>
    Off,
}

/// <summary>How the AI host decodes video (<c>analysis.hw_decode</c>, 1d D4).</summary>
public enum HardwareDecodeMode
{
    /// <summary>VA-API when it works on the box, else software.</summary>
    Auto,

    /// <summary>Software, one thread per camera.</summary>
    Software,

    /// <summary>VA-API only.</summary>
    Vaapi,
}

/// <summary>
/// How a click on the picture (click to move) and a tap of a pad button move a PTZ camera (PTZ round 2, as another recorder has them). The joystick and a held
/// button are always a continuous move in the generic velocity space; these are for moves by an amount, which autotracking will use too. The generic mode
/// (a short velocity move) was removed by the owner on 2026-10-29; a stored <c>generic</c> is read as no value, so the camera is on auto.
/// </summary>
public enum PtzMoveMode
{
    /// <summary>
    /// The best the camera has: an absolute move on a calibrated camera, else a move by a share of the view where it has the field-of-view space, else a
    /// relative move, else an absolute move.
    /// </summary>
    Auto,

    /// <summary>A relative move in the field-of-view space (a share of the picture). Refused by a camera that has none.</summary>
    Fov,

    /// <summary>An absolute move to the position worked out from where the camera points now. Needs a camera that reports its position and takes absolute moves.</summary>
    Absolute,
}

/// <summary>
/// How autotrack moves a PTZ camera (<c>autotrack.move_mode</c>, 1k D6). Set per camera only. Steps go through the camera's own
/// <c>ptz.move_mode</c>, as click to move does.
/// </summary>
public enum AutotrackMoveMode
{
    /// <summary>Continuous where the camera's response measurement found continuous moves with a table of speeds, else steps.</summary>
    Auto,

    /// <summary>Moves by an amount (a relative or an absolute move), one at a time.</summary>
    Steps,

    /// <summary>Velocity moves. Refused on a camera whose response measurement found no continuous moves.</summary>
    Continuous,
}

/// <summary>
/// Which point of the followed target's box autotrack aims at (<c>autotrack.aim</c>). Global with a per-camera override.
/// </summary>
public enum AutotrackAim
{
    /// <summary>A person's head and body (<see cref="Autotrack.AutotrackFigures.PersonAim"/> of the box down from its top), the middle of anything else. The default.</summary>
    HeadBody,

    /// <summary>The middle of the box, for every label.</summary>
    Centre,

    /// <summary>Framing by the box's edges: the camera moves only when an edge leaves the safe area of the picture, just enough to bring it back.</summary>
    Edges,
}

/// <summary>How a picture fills a tile whose shape differs from the picture's (Task 63).</summary>
public enum PictureFit
{
    /// <summary>The whole picture shows, with bars on two sides.</summary>
    Contain,

    /// <summary>The picture fills the tile and the edges are cropped, centred.</summary>
    Cover,

    /// <summary>The picture fills the tile and is distorted to fit.</summary>
    Stretch,
}

/// <summary>How the box keeps a camera's clock right (<c>clock.sync</c>).</summary>
public enum ClockSyncMode
{
    /// <summary>The box sets the camera's clock from its own.</summary>
    Box,

    /// <summary>The camera is pointed at an NTP server (<c>clock.ntp_server</c>).</summary>
    Ntp,

    /// <summary>The box leaves the camera's clock alone.</summary>
    Off,
}

/// <summary>Whether times show on a 24-hour or a 12-hour clock (<c>time.clock_format</c>).</summary>
public enum ClockFormat
{
    /// <summary>13:05.</summary>
    H24,

    /// <summary>1:05 PM.</summary>
    H12,
}

/// <summary>The order of day, month and year in dates (<c>time.date_format</c>).</summary>
public enum DateFormat
{
    /// <summary>Day, month, year.</summary>
    Dmy,

    /// <summary>Month, day, year.</summary>
    Mdy,

    /// <summary>Year, month, day.</summary>
    Ymd,
}

/// <summary>
/// Time zone names for <c>time.zone</c>: IANA names as the settings carry them, whatever the
/// system calls the zone.
/// </summary>
public static class SettingTimeZones
{
    /// <summary>The zone with this IANA name, or null when the system's time zone database does not know it.</summary>
    public static TimeZoneInfo? Find(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > SettingLimits.MaxTimeZoneLength)
        {
            return null;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(name);
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The IANA name of a zone: its id where that is one already, else the conversion of a Windows id.</summary>
    public static string NameOf(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (zone.Id.Contains('/', StringComparison.Ordinal) || zone.Id == "UTC")
        {
            return zone.Id;
        }

        return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out string? iana) ? iana : zone.Id;
    }

    /// <summary>The zone the container runs in (<paramref name="local"/>, normally <see cref="TimeZoneInfo.Local"/>), or UTC when it has no name the database knows.</summary>
    public static TimeZoneInfo ContainerZoneOrUtc(TimeZoneInfo local)
    {
        ArgumentNullException.ThrowIfNull(local);
        return Find(NameOf(local)) ?? TimeZoneInfo.Utc;
    }
}
