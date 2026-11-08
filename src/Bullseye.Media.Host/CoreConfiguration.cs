using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Media.Host;

/// <summary>One stream of a camera. <paramref name="Recorded"/> false: received for live view, not written.</summary>
#pragma warning disable CA1711 // It is a camera's stream, not a System.IO.Stream, and later tasks of the plan call it by this name.
public sealed record CoreStream(StreamRole Role, Uri Address, TimeSpan SilenceTimeout, bool Recorded)
{
    /// <summary>
    /// Raised by the control plane to have a running stream connected to again with nothing else changed (the camera's encoder
    /// was set): a stream whose number differs from the one it runs is restarted, its segment completed.
    /// </summary>
    public ulong RestartGeneration { get; init; }

    /// <summary>Whose timestamps the stream's frames get (<c>cameras.timestamps</c>). Changes without a new session.</summary>
    public TimestampPolicy Timestamps { get; init; } = TimestampPolicy.Auto;

    /// <summary>Whether a recorded stream writes the camera's audio into its segments (<c>recording.audio</c>). Changes from the next segment, without a new session.</summary>
    public bool RecordAudio { get; init; }

    /// <summary>With the address as a log may show it: without a user name or password, wherever in it they are.</summary>
    public override string ToString() =>
        $"CoreStream {{ Role = {Role}, Address = {SecretRedactor.RedactAddress(Address)}, SilenceTimeout = {SilenceTimeout}, Recorded = {Recorded}, RestartGeneration = {RestartGeneration}, Timestamps = {Timestamps}, RecordAudio = {RecordAudio} }}";
}
#pragma warning restore CA1711

/// <summary>
/// One camera with its login and its retention, every setting layer already applied. Not a
/// record: a record prints every member, and this holds a password.
/// </summary>
public sealed class CoreCamera(string id, string? userName, string? password, IReadOnlyList<CoreStream> streams, CameraRetention retention)
{
    public string Id { get; } = id ?? throw new ArgumentNullException(nameof(id));

    /// <summary>Null for a camera that asks for no login.</summary>
    public string? UserName { get; } = userName;

    public string? Password { get; } = password;

    public IReadOnlyList<CoreStream> Streams { get; } = streams ?? throw new ArgumentNullException(nameof(streams));

    public CameraRetention Retention { get; } = retention ?? throw new ArgumentNullException(nameof(retention));

    /// <summary>How the voice of a talk reaches the camera (Phase 1e, talk); null when it takes none. A change of it alone restarts no stream.</summary>
    public CoreTalk? Talk { get; init; }

    public override string ToString() => $"CoreCamera {{ Id = {Id}, Streams = {Streams.Count}, Talk = {Talk?.Method.ToString() ?? "none"} }}";
}

/// <summary>How a camera takes the voice of a talk.</summary>
public enum CoreTalkMethod
{
    /// <summary>Its ONVIF backchannel, on an RTSP session of its own (D14).</summary>
    Backchannel,

    /// <summary>Its maker's HTTP audio API: one POST whose body is the voice (D16).</summary>
    HttpPost,
}

/// <summary>
/// How the voice of a talk reaches one camera (Phase 1e, talk): the way, the address (an rtsp:// stream address, or the http:// address
/// posted to; never with a login), what the camera takes (<see cref="Codec"/>: PCMA, PCMU or L16, at <see cref="SampleRate"/> Hz), and
/// the login it signs in with. Not a record: a record prints every member, and this holds a password.
/// </summary>
public sealed class CoreTalk(CoreTalkMethod method, Uri address, string codec, int sampleRate, string? contentType, string? userName, string? password)
{
    /// <summary>The codecs a talk is encoded in: G.711 A-law and µ-law, and 16-bit linear PCM.</summary>
    public static IReadOnlyList<string> Codecs { get; } = ["PCMA", "PCMU", "L16"];

    public CoreTalkMethod Method { get; } = method;

    public Uri Address { get; } = address ?? throw new ArgumentNullException(nameof(address));

    public string Codec { get; } = codec ?? throw new ArgumentNullException(nameof(codec));

    public int SampleRate { get; } = sampleRate;

    /// <summary>The body's content type of an HTTP post; null for a backchannel.</summary>
    public string? ContentType { get; } = contentType;

    /// <summary>Null for a camera that asks for no login.</summary>
    public string? UserName { get; } = userName;

    public string? Password { get; } = password;

    /// <summary>
    /// How loud the voice is sent, 1 to 100 percent of what the browser captured (<c>audio.talk_volume</c>). Not part of
    /// <see cref="SameAs"/>: it shapes each talk's encoding, not the way to the speaker.
    /// </summary>
    public double VolumePercent { get; init; } = 100;

    /// <summary>True when <paramref name="other"/> says the same in every member: a way to the speaker opened for one serves the other.</summary>
    public bool SameAs(CoreTalk? other) =>
        other is not null
        && Method == other.Method
        && string.Equals(Address.OriginalString, other.Address.OriginalString, StringComparison.Ordinal)
        && string.Equals(Codec, other.Codec, StringComparison.Ordinal)
        && SampleRate == other.SampleRate
        && string.Equals(ContentType, other.ContentType, StringComparison.Ordinal)
        && string.Equals(UserName, other.UserName, StringComparison.Ordinal)
        && string.Equals(Password, other.Password, StringComparison.Ordinal);

    /// <summary>Holds no address and no login.</summary>
    public override string ToString() => $"CoreTalk {{ Method = {Method}, Codec = {Codec}, SampleRate = {SampleRate}, VolumePercent = {VolumePercent} }}";
}

/// <summary>
/// Everything the media core runs on, whoever supplied it: the JSON file of a test or a
/// recorder-only install (<see cref="HostConfiguration.ToCore"/>), or the control plane.
/// <paramref name="Version"/> is the control plane's; a file is version 1.
/// </summary>
public sealed record CoreConfiguration(
    long Version,
    TimeSpan SegmentLength,
    long GopCacheBytes,
    long? WriteQueueBudgetBytes,
    WriteQueuePriority SlowDiskPriority,
    double SpaceLimitPercent,
    long? SpaceLimitBytes,
    CameraRetention GlobalRetention,
    IReadOnlyList<CoreCamera> Cameras)
{
    /// <summary>
    /// How footage ages out (<c>retention.strategy</c>). Days unless the control plane says otherwise: a sender, or a
    /// saved file, that predates the strategy means the one that deletes by days.
    /// </summary>
    public RetentionStrategy RetentionStrategy { get; init; } = RetentionStrategy.Days;

    /// <summary>How the space limit is divided between cameras under the space strategy (<c>retention.camera_sharing</c>). Equal time unless said.</summary>
    public CameraSharing CameraSharing { get; init; } = CameraSharing.EqualTime;

    /// <summary>
    /// Footage retention keeps whatever the limits say (<c>locked_ranges</c>: a clip in a case). Read at each retention
    /// pass. Closed ranges, as the planner has them: a wire range ends before its exclusive end (the last millisecond
    /// locked). Not a stream setting: a change of these alone restarts nothing.
    /// </summary>
    public IReadOnlyList<LockedRange> Locked { get; init; } = [];

    /// <summary>
    /// The cameras whose recordings a tier-2 module may read (<c>CameraSettings.tier2_reads</c>, Phase 1f): the interim scope of
    /// recorded reads until signed grants. Not a stream setting: a change of these alone restarts nothing.
    /// </summary>
    public IReadOnlySet<string> Tier2Cameras { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The built-in retention: 30 days for everything, the high/low quality feature off.</summary>
    public static CameraRetention DefaultRetention { get; } = new() { TotalDays = 30, Tiered = false, HighQualityDays = null };

    /// <summary>A core that records nothing yet: what the control plane's first push replaces.</summary>
    public static CoreConfiguration Empty { get; } = new(
        0,
        TimeSpan.FromSeconds(HostConfiguration.DefaultSegmentSeconds),
        HostConfiguration.DefaultGopCacheBytes,
        null,
        WriteQueuePriority.ProtectLowQuality,
        90,
        null,
        DefaultRetention,
        []);
}

/// <summary>
/// A camera of a configuration that the media core would not take, and why. <paramref name="Reason"/>
/// is a sentence for whoever supplied the configuration: it names the stream and the rule, and
/// never an address, a user name or a password.
/// </summary>
public sealed record CameraRefusal(string CameraId, string Reason);

/// <summary>
/// A camera an apply is not to change (<see cref="MediaCore.ApplyAsync(CoreConfiguration, IReadOnlyList{CameraHold})"/>):
/// what runs for it stays as it runs. <paramref name="Refused"/> false: the sender asked to keep it so (it cannot describe it
/// now); true: the sender described it and the description could not be read, which refuses it. <paramref name="Reason"/>
/// is a sentence that names no address and no login.
/// </summary>
public sealed record CameraHold(string CameraId, string Reason, bool Refused);

/// <summary>
/// One camera of the configuration last applied, as the media core has it. <paramref name="RunsVersion"/>
/// is the version of the configuration its running settings were taken from, or null when nothing
/// runs for it. <paramref name="RefusedReason"/> is null for a camera that runs what was asked; otherwise
/// the camera was refused for that reason, and runs an earlier configuration or nothing.
/// </summary>
public sealed record AppliedCamera(string CameraId, long? RunsVersion, string? RefusedReason)
{
    /// <summary>True when the camera runs what the configuration last applied asked for.</summary>
    public bool AsAsked => RefusedReason is null;
}

/// <summary>What became of a configuration handed to <see cref="MediaCore.ApplyAsync"/>.</summary>
public enum ApplyOutcome
{
    /// <summary>It was applied, and runs.</summary>
    Applied,

    /// <summary>
    /// It was not applied: a newer one was asked for before its turn came, and that one was applied
    /// instead. The rest of the result is that apply's.
    /// </summary>
    Superseded,

    /// <summary>It was not applied: its version is lower than the one that runs, is being applied or waits. Nothing was changed.</summary>
    OlderVersion,
}

/// <summary>
/// What applying a configuration did to the stream sessions. <paramref name="Started"/>,
/// <paramref name="Stopped"/> and <paramref name="Restarted"/> count sessions that were begun,
/// ended, or ended and begun again; every other stream kept its session.
/// </summary>
public readonly record struct ApplyResult(int Started, int Stopped, int Restarted)
{
    private readonly IReadOnlyList<CameraRefusal>? _refused;

    /// <summary>
    /// Streams that kept their session and had something changed on it: the silence timeout, or
    /// whether the stream is recorded.
    /// </summary>
    public int Adjusted { get; init; }

    /// <summary>
    /// The cameras of the configuration that were not taken, each with its reason. Whatever ran
    /// for such a camera before runs on unchanged; every other camera was applied.
    /// </summary>
    public IReadOnlyList<CameraRefusal> Refused
    {
        get => _refused ?? [];
        init => _refused = value;
    }

    /// <summary>What became of the configuration; the counts are those of the apply that ran, if one did.</summary>
    public ApplyOutcome Outcome { get; init; }

    /// <summary>The version of the configuration that is in effect when the call returns.</summary>
    public long Version { get; init; }

    public bool Equals(ApplyResult other) =>
        Started == other.Started
        && Stopped == other.Stopped
        && Restarted == other.Restarted
        && Adjusted == other.Adjusted
        && Outcome == other.Outcome
        && Version == other.Version
        && Refused.SequenceEqual(other.Refused);

    public override int GetHashCode() => HashCode.Combine(Started, Stopped, Restarted, Adjusted, Refused.Count, Outcome, Version);
}

/// <summary>
/// What the media core demands of a configuration before it runs any of it. The rules for a
/// camera are those of the JSON file (<see cref="HostConfiguration"/>), so a camera is judged the
/// same whoever supplied it. No message repeats an address or a login.
/// </summary>
internal static class CoreRules
{
    public static readonly TimeSpan MaxSilenceTimeout = TimeSpan.FromHours(1);

    /// <summary>What is wrong with the part every camera shares, or null. Such a configuration is refused whole.</summary>
    public static string? ProblemOf(CoreConfiguration configuration)
    {
        if (configuration.SegmentLength <= TimeSpan.Zero)
        {
            return "The segment length must be above zero.";
        }

        if (configuration.GopCacheBytes < 1)
        {
            return "The GOP cache must hold at least one byte.";
        }

        if (configuration.WriteQueueBudgetBytes is <= 0)
        {
            return "The write-queue budget, when it is set, must be above zero.";
        }

        if (configuration.SlowDiskPriority is not (WriteQueuePriority.ProtectLowQuality or WriteQueuePriority.ProtectHighQuality or WriteQueuePriority.Equal))
        {
            return "The slow-disk priority is not one there is.";
        }

        if (configuration.Cameras is null || configuration.Cameras.Contains(null!))
        {
            return "The list of cameras is missing or holds an empty entry.";
        }

        if (configuration.GlobalRetention is null)
        {
            return "The global retention is missing.";
        }

        return ProblemOfLocks(configuration.Locked);
    }

    /// <summary>The most locked ranges a configuration may carry.</summary>
    public const int MaxLockedRanges = 10_000;

    /// <summary>
    /// The most ranges one event footage set may carry (<see cref="EventFootageSet"/>): packed on the wire, about 1.2 MB,
    /// under gRPC's 4 MB. Over it the control plane merges the smallest gaps until the set fits.
    /// </summary>
    public const int MaxEventFootageRanges = 100_000;

    /// <summary>What is wrong with the locked ranges, or null. Such a configuration is refused whole.</summary>
    public static string? ProblemOfLocks(IReadOnlyList<LockedRange>? locked)
    {
        if (locked is null)
        {
            return "The list of locked ranges is missing.";
        }

        if (locked.Count > MaxLockedRanges)
        {
            return $"At most {MaxLockedRanges} locked ranges may be sent.";
        }

        foreach (LockedRange range in locked)
        {
            if (!SegmentPath.IsValidCameraId(range.CameraId))
            {
                return "A locked range names a camera id that is not usable as a directory name (lowercase letters, digits, '-' and '_', at most 64).";
            }

            if (range.EndUtc < range.StartUtc)
            {
                return "A locked range must not end before it starts.";
            }
        }

        return null;
    }

    /// <summary>What is wrong with one camera, or null. Such a camera is refused alone.</summary>
    public static string? ProblemOf(CoreCamera camera)
    {
        if (!SegmentPath.IsValidCameraId(camera.Id))
        {
            return "The camera id is not usable as a directory name (lowercase letters, digits, '-' and '_', at most 64).";
        }

        if (camera.UserName is null && camera.Password is not null)
        {
            return "The login has a password and no user name.";
        }

        if (camera.UserName is { Length: 0 })
        {
            return "The login has an empty user name; a camera that asks for no login has none at all.";
        }

        if (camera.UserName is not null && camera.Password is null)
        {
            return "The login has a user name and no password; an empty password is given as empty text.";
        }

        if (camera.Streams.Count is < 1 or > 2 || camera.Streams.Contains(null!))
        {
            return "A camera has one or two streams, main and sub.";
        }

        var roles = new HashSet<StreamRole>();
        foreach (CoreStream stream in camera.Streams)
        {
            if (stream.Role is not (StreamRole.Main or StreamRole.Sub))
            {
                return "The role of a stream must be main or sub.";
            }

            string role = stream.Role == StreamRole.Main ? "main" : "sub";
            if (!roles.Add(stream.Role))
            {
                return $"The {role} stream is given more than once.";
            }

            // The address is never repeated in a reason: when it is wrong it may well hold a password.
            Uri? address = stream.Address;
            if (address is null || !address.IsAbsoluteUri || address.Scheme is not ("rtsp" or "rtsps") || string.IsNullOrEmpty(address.Host))
            {
                return $"The address of the {role} stream must be an rtsp:// or rtsps:// address.";
            }

            if (SecretRedactor.HoldsLogin(address))
            {
                return $"The address of the {role} stream holds a user name or password. The login is given apart from the address.";
            }

            if (stream.SilenceTimeout <= TimeSpan.Zero || stream.SilenceTimeout > MaxSilenceTimeout)
            {
                return $"The silence timeout of the {role} stream must be above zero and at most one hour.";
            }
        }

        return null;
    }
}
