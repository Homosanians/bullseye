using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Media.Host;

/// <summary>One stream of a camera. <paramref name="Recorded"/> false: received for live view, not written.</summary>
#pragma warning disable CA1711 // It is a camera's stream, not a System.IO.Stream, and later tasks of the plan call it by this name.
public sealed record CoreStream(StreamRole Role, Uri Address, TimeSpan SilenceTimeout, bool Recorded);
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

    public override string ToString() => $"CoreCamera {{ Id = {Id}, Streams = {Streams.Count} }}";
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
    /// <summary>The built-in retention: 30 days for everything, the high/low quality feature off.</summary>
    public static CameraRetention DefaultRetention { get; } = new() { TotalDays = 30, Tiered = false, HighQualityDays = null, EventDays = null };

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

    public bool Equals(ApplyResult other) =>
        Started == other.Started
        && Stopped == other.Stopped
        && Restarted == other.Restarted
        && Adjusted == other.Adjusted
        && Refused.SequenceEqual(other.Refused);

    public override int GetHashCode() => HashCode.Combine(Started, Stopped, Restarted, Adjusted, Refused.Count);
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

        if (configuration.Cameras is null || configuration.Cameras.Contains(null!))
        {
            return "The list of cameras is missing or holds an empty entry.";
        }

        return configuration.GlobalRetention is null ? "The global retention is missing." : null;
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

            if (!string.IsNullOrEmpty(address.UserInfo) || SecretRedactor.HoldsPasswordParameter(address.OriginalString))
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
