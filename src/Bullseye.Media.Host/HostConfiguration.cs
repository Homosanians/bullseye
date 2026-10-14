using System.Text.Json;
using System.Text.Json.Serialization;
using Bullseye.Diagnostics;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// One stream of a camera: which role it has and where it is pulled from. The address never holds a login.
/// <paramref name="SilenceTimeout"/> is how long the stream may deliver no video before it is connected
/// to again; null leaves it to the ingest driver's default.
/// </summary>
public sealed record StreamConfiguration(StreamRole Role, Uri Address, TimeSpan? SilenceTimeout = null);

/// <summary>
/// One camera. <paramref name="CredentialsEnvironment"/> is the prefix of the two environment
/// variables that hold its login (see <see cref="CameraLogin"/>), or null for a camera that asks for none.
/// </summary>
public sealed record CameraConfiguration(string Id, string? CredentialsEnvironment, IReadOnlyList<StreamConfiguration> Streams);

/// <summary>Thrown for a configuration that cannot be used. Every problem found is listed, none holds a credential.</summary>
public sealed class HostConfigurationException(IReadOnlyList<string> problems) : Exception(string.Join(Environment.NewLine, problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>
/// What the media core is started with: read from a JSON file named on the command line.
/// <code>
/// {
///   "volumeRoot": "recordings",          // where segments go; a relative path counts from the working directory
///   "segmentSeconds": 60,                // optional, 2 to 600
///   "gopCacheBytes": 16777216,           // optional, per stream
///   "logging": {                         // optional
///     "default": "Information",
///     "categories": { "Bullseye.Media.Ingest": "Debug" },   // by category prefix
///     "cameras": { "gate": "Trace" }                        // by camera id; beats a category
///   },
///   "cameras": [
///     {
///       "id": "gate",
///       "credentialsEnv": "BULLSEYE_GATE",                  // optional: BULLSEYE_GATE_USER and BULLSEYE_GATE_PASSWORD
///       "streams": [
///         { "role": "main", "address": "rtsp://192.0.2.10:554/stream1" },
///         { "role": "sub", "address": "rtsp://192.0.2.10:554/stream2", "silenceSeconds": 40 }   // optional, 1 to 3600
///       ]
///     }
///   ]
/// }
/// </code>
/// <c>silenceSeconds</c> is how long a stream may deliver no video before it is taken for dead and
/// connected to again; without it the ingest driver's default of 20 s applies. It must be longer than
/// the stream's keyframe interval, because a connection delivers nothing until its first keyframe:
/// raise it for a stream with a very long GOP or a very low frame rate.
/// Comments and trailing commas are allowed. A setting the host does not know is an error, and so is
/// an address with a user name or password in it: a login belongs in the environment, not in a file.
/// </summary>
public sealed record HostConfiguration(
    string VolumeRoot,
    TimeSpan SegmentLength,
    long GopCacheBytes,
    LogRuleSet LogRules,
    IReadOnlyList<CameraConfiguration> Cameras)
{
    public const int DefaultSegmentSeconds = 60;
    public const long DefaultGopCacheBytes = 16 * 1024 * 1024;
    private const int MinSegmentSeconds = 2;
    private const int MaxSegmentSeconds = 600;
    private const int MaxSilenceSeconds = 3600;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>Reads the file at <paramref name="path"/>.</summary>
    /// <exception cref="HostConfigurationException">The file cannot be read or its content cannot be used.</exception>
    public static HostConfiguration Load(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new HostConfigurationException([$"The configuration file {path} cannot be read: {error.Message}"]);
        }

        return Parse(json);
    }

    /// <exception cref="HostConfigurationException">The text is not a usable configuration.</exception>
    public static HostConfiguration Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        FileModel? file;
        try
        {
            file = JsonSerializer.Deserialize<FileModel>(json, Json);
        }
        catch (JsonException error)
        {
            // The message names the place and the kind of error; it does not quote values from the file.
            throw new HostConfigurationException([$"The configuration is not valid JSON of the expected shape: {error.Message}"]);
        }

        if (file is null)
        {
            throw new HostConfigurationException(["The configuration is empty."]);
        }

        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(file.VolumeRoot))
        {
            problems.Add("volumeRoot is missing: it names the directory the recordings go to.");
        }

        int segmentSeconds = file.SegmentSeconds ?? DefaultSegmentSeconds;
        if (segmentSeconds is < MinSegmentSeconds or > MaxSegmentSeconds)
        {
            problems.Add($"segmentSeconds must be between {MinSegmentSeconds} and {MaxSegmentSeconds}.");
        }

        long gopCacheBytes = file.GopCacheBytes ?? DefaultGopCacheBytes;
        if (gopCacheBytes < 1)
        {
            problems.Add("gopCacheBytes must be at least 1.");
        }

        List<CameraConfiguration> cameras = ReadCameras(file.Cameras, problems);
        LogRuleSet rules = ReadLogRules(file.Logging, cameras, problems);

        return problems.Count > 0
            ? throw new HostConfigurationException(problems)
            : new HostConfiguration(file.VolumeRoot!, TimeSpan.FromSeconds(segmentSeconds), gopCacheBytes, rules, cameras);
    }

    /// <summary>
    /// This file as the configuration the core runs on: version 1, the built-in retention and
    /// space limit, every stream recorded, and each camera's login read from the environment.
    /// A camera whose login cannot be read is tried without one and named in <paramref name="loginProblems"/>.
    /// </summary>
    public CoreConfiguration ToCore(Func<string, string?> environment, out IReadOnlyList<(string CameraId, string Problem)> loginProblems)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var problems = new List<(string, string)>();
        var cameras = new List<CoreCamera>();
        foreach (CameraConfiguration camera in Cameras)
        {
            CameraLogin login = CameraLogin.Read(camera.CredentialsEnvironment, environment);
            if (login.Problem is not null)
            {
                problems.Add((camera.Id, login.Problem));
            }

            cameras.Add(new CoreCamera(
                camera.Id,
                login.UserName,
                login.Password,
                [.. camera.Streams.Select(stream => new CoreStream(stream.Role, stream.Address, stream.SilenceTimeout ?? Ingest.Rtsp.RtspStreamOptions.DefaultSilenceTimeout, Recorded: true))],
                CoreConfiguration.DefaultRetention));
        }

        loginProblems = problems;
        return CoreConfiguration.Empty with { Version = 1, SegmentLength = SegmentLength, GopCacheBytes = GopCacheBytes, Cameras = cameras };
    }

    private static List<CameraConfiguration> ReadCameras(List<CameraModel?>? models, List<string> problems)
    {
        var cameras = new List<CameraConfiguration>();
        if (models is null || models.Count == 0)
        {
            problems.Add("cameras is missing or empty: there is nothing to record.");
            return cameras;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < models.Count; i++)
        {
            CameraModel? model = models[i];
            bool named = SegmentPath.IsValidCameraId(model?.Id);
            string camera = named ? $"camera '{model!.Id}'" : $"cameras[{i}]";
            if (!named)
            {
                problems.Add($"{camera}: the camera id is missing or not usable as a directory name (lowercase letters, digits, '-' and '_', at most 64).");
            }
            else if (!seen.Add(model!.Id!))
            {
                problems.Add($"The camera id '{model.Id}' is used more than once.");
            }

            if (model?.CredentialsEnv is not null && !IsVariablePrefix(model.CredentialsEnv))
            {
                problems.Add($"{camera}: credentialsEnv must be the prefix of two environment variables, made of letters, digits and '_'.");
            }

            List<StreamConfiguration> streams = ReadStreams(camera, model?.Streams, problems);
            if (named)
            {
                cameras.Add(new CameraConfiguration(model!.Id!, model.CredentialsEnv, streams));
            }
        }

        return cameras;
    }

    private static List<StreamConfiguration> ReadStreams(string camera, List<StreamModel?>? models, List<string> problems)
    {
        var streams = new List<StreamConfiguration>();
        if (models is null || models.Count is < 1 or > 2)
        {
            problems.Add($"{camera}: a camera has one or two streams, main and sub.");
            return streams;
        }

        foreach (StreamModel? model in models)
        {
            StreamRole role;
            switch (model?.Role)
            {
                case "main":
                    role = StreamRole.Main;
                    break;
                case "sub":
                    role = StreamRole.Sub;
                    break;
                default:
                    problems.Add($"{camera}: the role of a stream must be \"main\" or \"sub\".");
                    continue;
            }

            string stream = $"{camera}, {model.Role}";
            if (streams.Exists(other => other.Role == role))
            {
                problems.Add($"{stream}: the role is used more than once.");
                continue;
            }

            // The address is never repeated in a message: when it is wrong it may well hold a password.
            if (!Uri.TryCreate(model.Address, UriKind.Absolute, out Uri? address)
                || address.Scheme is not ("rtsp" or "rtsps")
                || string.IsNullOrEmpty(address.Host))
            {
                problems.Add($"{stream}: the address must be an rtsp:// or rtsps:// address.");
            }
            else if (!string.IsNullOrEmpty(address.UserInfo) || SecretRedactor.HoldsPasswordParameter(model.Address))
            {
                // Before the host, or as a parameter of the path, query or fragment (/user=admin&password=x&channel=1.sdp).
                // The address as written is checked, so that nothing the Uri class normalizes can hide a name.
                problems.Add($"{stream}: the address holds a user name or password. Remove it and name the login's environment variables with credentialsEnv.");
            }
            else if (model.SilenceSeconds is < 1 or > MaxSilenceSeconds)
            {
                problems.Add($"{stream}: silenceSeconds must be between 1 and {MaxSilenceSeconds}.");
            }
            else
            {
                streams.Add(new StreamConfiguration(
                    role,
                    address,
                    model.SilenceSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null));
            }
        }

        return streams;
    }

    private static LogRuleSet ReadLogRules(LoggingModel? model, List<CameraConfiguration> cameras, List<string> problems)
    {
        LogLevel defaultLevel = LogLevel.Information;
        if (model?.Default is not null && !TryLevel(model.Default, out defaultLevel))
        {
            problems.Add($"logging.default: '{model.Default}' is not a log level (Trace, Debug, Information, Warning, Error, Critical, None).");
        }

        var rules = new List<LogRule>();
        foreach ((string category, string? level) in model?.Categories ?? [])
        {
            if (TryLevel(level, out LogLevel minimum) && category.Length > 0)
            {
                rules.Add(new LogRule(minimum, CategoryPrefix: category));
            }
            else
            {
                problems.Add($"logging.categories: '{category}' needs a log level (Trace, Debug, Information, Warning, Error, Critical, None).");
            }
        }

        foreach ((string camera, string? level) in model?.Cameras ?? [])
        {
            if (!cameras.Exists(known => known.Id == camera))
            {
                problems.Add($"logging.cameras: there is no camera '{camera}'.");
            }
            else if (TryLevel(level, out LogLevel minimum))
            {
                // The ingest driver and the recorder put the camera id on their lines under this name.
                rules.Add(new LogRule(minimum, AttributeName: "Camera", AttributeValue: camera));
            }
            else
            {
                problems.Add($"logging.cameras: '{camera}' needs a log level (Trace, Debug, Information, Warning, Error, Critical, None).");
            }
        }

        return new LogRuleSet(defaultLevel, rules);
    }

    private static bool TryLevel(string? text, out LogLevel level)
    {
        level = default;
        return text is not null
            && text.Length > 0
            && char.IsLetter(text[0])
            && char.IsLetter(text[^1])
            && Enum.TryParse(text, ignoreCase: true, out level)
            && Enum.IsDefined(level);
    }

    private static bool IsVariablePrefix(string text) =>
        text.Length is > 0 and <= 64
        && (char.IsAsciiLetter(text[0]) || text[0] == '_')
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private sealed class FileModel
    {
        public string? VolumeRoot { get; set; }

        public int? SegmentSeconds { get; set; }

        public long? GopCacheBytes { get; set; }

        public LoggingModel? Logging { get; set; }

        public List<CameraModel?>? Cameras { get; set; }
    }

    private sealed class LoggingModel
    {
        public string? Default { get; set; }

        public Dictionary<string, string?>? Categories { get; set; }

        public Dictionary<string, string?>? Cameras { get; set; }
    }

    private sealed class CameraModel
    {
        public string? Id { get; set; }

        public string? CredentialsEnv { get; set; }

        public List<StreamModel?>? Streams { get; set; }
    }

    private sealed class StreamModel
    {
        public string? Role { get; set; }

        public string? Address { get; set; }

        public int? SilenceSeconds { get; set; }
    }
}

/// <summary>
/// The login of a camera, read from the environment and never from the configuration file:
/// <c>&lt;prefix&gt;_USER</c> and <c>&lt;prefix&gt;_PASSWORD</c>. A camera that names no prefix has no
/// login. A prefix whose user variable is not set is a <paramref name="Problem"/>; the text names
/// the variable and never a value. A user without a password variable logs in with an empty password.
/// </summary>
public sealed record CameraLogin(string? UserName, string? Password, string? Problem)
{
    public static CameraLogin Read(string? prefix, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (prefix is null)
        {
            return new CameraLogin(null, null, null);
        }

        string? user = environment(prefix + "_USER");
        return string.IsNullOrEmpty(user)
            ? new CameraLogin(null, null, $"The environment variable {prefix}_USER is not set, so there is no login to give the camera.")
            : new CameraLogin(user, environment(prefix + "_PASSWORD") ?? string.Empty, null);
    }

    /// <summary>Without the password, so a login that ends up in a log or a debugger shows nothing worth having.</summary>
    public override string ToString() => $"CameraLogin {{ UserName = {UserName ?? "(none)"}, Password = {(Password is null ? "(none)" : "***")} }}";
}
