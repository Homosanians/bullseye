using System.Globalization;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// What the control plane is started with. Everything comes from environment variables, because
/// that is what a container is configured with; nothing is read from appsettings files. A variable
/// that is set to the empty string counts as unset.
/// </summary>
public sealed record ControlOptions
{
    /// <summary><c>BULLSEYE_DATA</c>: where the database lives. Default <c>/data</c>.</summary>
    public string DataDirectory { get; init; } = "/data";

    /// <summary><c>BULLSEYE_KEY_DIR</c>: where the key files live. Default: <c>keys</c> under the data directory. Point it at another volume to keep keys and database apart.</summary>
    public string? KeyDirectory { get; init; }

    /// <summary><c>BULLSEYE_WEB_ROOT</c>: the built web app. Default <c>/app/web</c>. When the directory is missing only the API is served.</summary>
    public string WebRoot { get; init; } = "/app/web";

    /// <summary>
    /// <c>BULLSEYE_MEDIA_URL</c>: where the media core listens. Default <c>https://127.0.0.1:7443</c>.
    /// Always https, on a loopback address or <c>localhost</c>, without a path: the two processes
    /// share a machine and speak mutual TLS with one shared identity (decision D2). The pinned identity is
    /// what protects the link; loopback only is defence in depth for Phase 1, which is one container. A
    /// later phase that moves the media core to another machine (or to a Unix socket, a <c>unix:</c> scheme
    /// over <c>SocketsHttpHandler.ConnectCallback</c> with mutual TLS kept) relaxes this rule.
    /// </summary>
    public Uri MediaCoreAddress { get; init; } = new("https://127.0.0.1:7443");

    /// <summary><c>BULLSEYE_ADMIN_USER</c> and <c>BULLSEYE_ADMIN_PASSWORD</c>: the first account, made at start when there is none. Without the password the web app asks.</summary>
    public string? AdminUser { get; init; }

    /// <summary>Never printed: <see cref="ToString"/> leaves it out.</summary>
    public string? AdminPassword { get; init; }

    /// <summary><c>BULLSEYE_LOG_LEVEL</c>: the default log level, a name of <see cref="Microsoft.Extensions.Logging.LogLevel"/>. Default Information.</summary>
    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    /// <summary><c>BULLSEYE_OPENAPI=1</c>: serve the OpenAPI document at <c>/openapi/v1.json</c>. Off by default; <c>0</c> is off too.</summary>
    public bool ExposeOpenApi { get; init; }

    /// <summary>
    /// <c>BULLSEYE_HOSTNAMES</c>: the DNS names the box is reached by, comma-separated, beside its
    /// IP addresses and the local names <see cref="HostNames"/> always accepts. Stored lower case.
    /// The first account can be made on the first-run screen only through one of these
    /// (<see cref="HostNames.MaySetUp"/>); Task 29 uses the same list for every request.
    /// </summary>
    public IReadOnlyList<string> Hostnames { get; init; } = [];

    /// <summary>The key directory in use.</summary>
    public string Keys => KeyDirectory ?? Path.Combine(DataDirectory, "keys");

    /// <exception cref="ControlStartException">A variable is set to a value that cannot be used; the message names it, never a password.</exception>
    public static ControlOptions FromEnvironment(Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        string? Value(string name) => environment(name) is { Length: > 0 } value ? value : null;
        var defaults = new ControlOptions();
        var problems = new List<string>();

        Uri media = defaults.MediaCoreAddress;
        if (Value("BULLSEYE_MEDIA_URL") is { } address)
        {
            if (Uri.TryCreate(address, UriKind.Absolute, out Uri? parsed) && IsMediaCoreAddress(parsed))
            {
                media = parsed;
            }
            else
            {
                problems.Add("BULLSEYE_MEDIA_URL must be an https address on this machine without a path, such as https://127.0.0.1:7443: the media core is spoken to over mutual TLS on the loopback only.");
            }
        }

        LogLevel level = defaults.LogLevel;
        if (Value("BULLSEYE_LOG_LEVEL") is { } levelText)
        {
            // Names only: Enum.TryParse would also take any number, defined or not.
            if (Enum.GetNames<LogLevel>().FirstOrDefault(name => string.Equals(name, levelText, StringComparison.OrdinalIgnoreCase)) is { } name)
            {
                level = Enum.Parse<LogLevel>(name);
            }
            else
            {
                problems.Add($"BULLSEYE_LOG_LEVEL must be one of {string.Join(", ", Enum.GetNames<LogLevel>())}.");
            }
        }

        bool openApi = false;
        switch (Value("BULLSEYE_OPENAPI"))
        {
            case null or "0":
                break;
            case "1":
                openApi = true;
                break;
            default:
                problems.Add("BULLSEYE_OPENAPI must be 1 or 0.");
                break;
        }

        IReadOnlyList<string> hostnames = [];
        if (Value(HostNames.Variable) is { } names)
        {
            if (HostNames.TryParseList(names, out IReadOnlyList<string> parsed))
            {
                hostnames = parsed;
            }
            else
            {
                problems.Add($"{HostNames.Variable} must be DNS names separated by commas, such as nvr.example.com,nvr.lan: no addresses, ports, schemes or empty entries.");
            }
        }

        if (problems.Count > 0)
        {
            throw new ControlStartException(problems);
        }

        return defaults with
        {
            DataDirectory = Value("BULLSEYE_DATA") ?? defaults.DataDirectory,
            KeyDirectory = Value("BULLSEYE_KEY_DIR"),
            WebRoot = Value("BULLSEYE_WEB_ROOT") ?? defaults.WebRoot,
            MediaCoreAddress = media,
            AdminUser = Value(FirstAdminFromEnvironment.UserVariable),
            AdminPassword = Value(FirstAdminFromEnvironment.PasswordVariable),
            LogLevel = level,
            ExposeOpenApi = openApi,
            Hostnames = hostnames,
        };
    }

    /// <summary>
    /// True for an https address on a loopback address or <c>localhost</c>, with no login, path,
    /// query or fragment: where the media core may be.
    /// </summary>
    public static bool IsMediaCoreAddress(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsAbsoluteUri
            && address.Scheme == Uri.UriSchemeHttps
            && address.UserInfo.Length == 0
            && address.AbsolutePath == "/"
            && address.Query.Length == 0
            && address.Fragment.Length == 0
            && (address.IsLoopback && (address.HostNameType != UriHostNameType.Dns || string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Without the password, so options that end up in a log show nothing worth having.</summary>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"ControlOptions {{ DataDirectory = {DataDirectory}, Keys = {Keys}, WebRoot = {WebRoot}, MediaCoreAddress = {MediaCoreAddress}, AdminUser = {AdminUser}, LogLevel = {LogLevel}, ExposeOpenApi = {ExposeOpenApi}, Hostnames = [{string.Join(", ", Hostnames)}] }}");
}

/// <summary>
/// The control host cannot start: its configuration, its database or its keys are not usable.
/// The message says what to change and holds no password; the host logs it and exits.
/// </summary>
public sealed class ControlStartException : Exception
{
    public ControlStartException()
        : this(["The control host could not start."])
    {
    }

    public ControlStartException(string message)
        : this([message])
    {
    }

    public ControlStartException(string message, Exception innerException)
        : base(message, innerException)
    {
        Problems = [message];
    }

    public ControlStartException(IReadOnlyList<string> problems)
        : base(string.Join(" ", problems ?? throw new ArgumentNullException(nameof(problems))))
    {
        Problems = problems;
    }

    /// <summary>Each thing that is wrong, one sentence each.</summary>
    public IReadOnlyList<string> Problems { get; }
}
