using System.Globalization;
using System.Net;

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

    /// <summary><c>BULLSEYE_RECORDINGS</c>: where the media core keeps the recordings (the same variable and default as the media host; both run in one container). Default <c>/recordings</c>. Read only to find the disk the system page measures.</summary>
    public string RecordingsDirectory { get; init; } = "/recordings";

    /// <summary>
    /// <c>BULLSEYE_MEDIA_URL</c>: where the media core listens. Default <c>https://127.0.0.1:7443</c>.
    /// Always https, on a loopback address or <c>localhost</c>, without a path: the two processes
    /// share a machine and speak mutual TLS with one shared identity. The pinned identity is
    /// what protects the link; loopback only is defence in depth for one container. A
    /// later phase that moves the media core to another machine (or to a Unix socket, a <c>unix:</c> scheme
    /// over <c>SocketsHttpHandler.ConnectCallback</c> with mutual TLS kept) relaxes this rule.
    /// </summary>
    public Uri MediaCoreAddress { get; init; } = new("https://127.0.0.1:7443");

    /// <summary><c>BULLSEYE_ADMIN_USER</c> and <c>BULLSEYE_ADMIN_PASSWORD</c>: the first account, made at start when there is none. Without the password the web app asks.</summary>
    public string? AdminUser { get; init; }

    /// <summary>Never printed: <see cref="ToString"/> leaves it out.</summary>
    public string? AdminPassword { get; init; }

    /// <summary>
    /// <c>BULLSEYE_SETUP_CODE</c>: the first-run setup code, instead of a random one printed to the log, for automation that sets up
    /// a fresh box. Never printed: <see cref="ToString"/> leaves it out.
    /// </summary>
    public string? SetupCode { get; init; }

    /// <summary><c>BULLSEYE_LOG_LEVEL</c>: the default log level, a name of <see cref="Microsoft.Extensions.Logging.LogLevel"/>. Default Information.</summary>
    public LogLevel LogLevel { get; init; } = LogLevel.Information;

    /// <summary>
    /// <c>BULLSEYE_OPENAPI=1</c>: serve the OpenAPI document at <c>/openapi/v1.json</c>, to a signed-in admin only (it maps every
    /// route). Off by default; <c>0</c> is off too.
    /// </summary>
    public bool ExposeOpenApi { get; init; }

    /// <summary>
    /// <c>BULLSEYE_CSP</c>: <c>report</c> (the default) sends the Content-Security-Policy as
    /// <c>Content-Security-Policy-Report-Only</c>, so a browser only says in its console what it would block; <c>enforce</c> sends it
    /// as <c>Content-Security-Policy</c> (<see cref="SecurityHeaders"/>).
    /// </summary>
    public bool EnforceContentSecurityPolicy { get; init; }

    /// <summary>
    /// <c>BULLSEYE_HOSTNAMES</c>: the DNS names the box is reached by, comma-separated, beside its
    /// IP addresses and the local names <see cref="HostNames"/> always accepts. Stored lower case.
    /// Every request, the first-run setup included, is taken only through one of these or one of
    /// those (<see cref="HostNames.IsAllowed"/>); behind a proxy, the name is the forwarded one.
    /// </summary>
    public IReadOnlyList<string> Hostnames { get; init; } = [];

    /// <summary><c>BULLSEYE_HTTPS_PORT</c>: where HTTPS is served when the box is reached directly. Default 8443.</summary>
    public int HttpsPort { get; init; } = 8443;

    /// <summary><c>BULLSEYE_HTTP_PORT</c>: plain HTTP. Directly reached it only redirects to HTTPS, unless <see cref="PlainHttp"/>; behind a proxy it is the one port served. Default 8080.</summary>
    public int HttpPort { get; init; } = 8080;

    /// <summary>
    /// <c>BULLSEYE_PLAIN_HTTP=1</c>: the app is served over plain HTTP too, on <see cref="HttpPort"/> and beside HTTPS, to the local network
    /// alone (<see cref="ListenSetup.IsLocalNetwork"/>); anyone else is still sent to HTTPS. Off by default, and refused in proxy mode.
    /// </summary>
    public bool PlainHttp { get; init; }

    /// <summary><c>BULLSEYE_PUBLIC_HTTPS_PORT</c>: the HTTPS port the redirect names, which behind Docker's port mapping is not the one listened on. Default 443.</summary>
    public int PublicHttpsPort { get; init; } = 443;

    /// <summary><c>BULLSEYE_TLS_CERT</c>: a PEM certificate of the user's own (with its chain after it, if any). Without it one is made in the key directory, issued by the server's local CA (<see cref="LocalAuthority"/>).</summary>
    public string? TlsCertificateFile { get; init; }

    /// <summary><c>BULLSEYE_TLS_KEY</c>: the PEM private key of <see cref="TlsCertificateFile"/>. Unset: the key is read from the certificate file.</summary>
    public string? TlsKeyFile { get; init; }

    /// <summary>
    /// <c>BULLSEYE_CERT_ADDRESSES</c>: IP addresses, comma-separated, put in the self-made
    /// certificate beside the machine's own: in a container, the host's LAN address, which the
    /// container cannot see. A certificate made without one of these (or without a name in
    /// <see cref="Hostnames"/>) is made again at the next start.
    /// </summary>
    public IReadOnlyList<IPAddress> CertificateAddresses { get; init; } = [];

    /// <summary><c>BULLSEYE_PROXY=1</c>: behind a reverse proxy that ends TLS. Plain HTTP on <see cref="HttpPort"/> only, and forwarded headers believed from <see cref="TrustedProxies"/>. Off by default; <c>0</c> is off too.</summary>
    public bool ProxyMode { get; init; }

    /// <summary><c>BULLSEYE_TRUSTED_PROXIES</c>: the proxies' addresses or CIDR networks, comma-separated. Required in proxy mode, refused without it.</summary>
    public IReadOnlyList<string> TrustedProxies { get; init; } = [];

    /// <summary><c>BULLSEYE_BASE_PATH</c>: the path the proxy serves the box under (<c>/bullseye</c>), passed through unstripped; empty for none. Proxy mode only.</summary>
    public string BasePath { get; init; } = string.Empty;

    /// <summary>Whether Kestrel listens on the ports above. Not a variable: false in tests, where nothing is bound.</summary>
    public bool Listen { get; init; } = true;

    /// <summary>The address the listeners bind; null (production) binds every address. A test binds loopback only.</summary>
    internal IPAddress? BindAddress { get; init; }

    /// <summary>The key directory in use.</summary>
    public string Keys => KeyDirectory ?? Path.Combine(DataDirectory, "keys");

    /// <summary><c>BULLSEYE_AI_SOCKET</c>: the AI host's Unix socket on this box, as the AI host reads the same variable. Default <c>&lt;data&gt;/run/ai.sock</c>.</summary>
    public string? AiSocketPath { get; init; }

    /// <summary>
    /// <c>BULLSEYE_AI_ADDRESS</c>: an AI host on another machine, as <c>https://192.0.2.20:7444</c>, spoken to over mutual
    /// TLS with its own certificate pinned (<c>ai-host.crt</c> in the key directory). Null: the AI host on this box, on <see cref="AiSocket"/>.
    /// </summary>
    public Uri? AiAddress { get; init; }

    /// <summary><c>BULLSEYE_AI_PID_FILE</c>: the supervisor's pid file of the AI host, for the peer check on the socket. Default <c>/tmp/bullseye-ai.pid</c>.</summary>
    public string AiPidFile { get; init; } = "/tmp/bullseye-ai.pid";

    /// <summary><c>BULLSEYE_AI_MARKER</c>: the file whose presence has the supervisor run the AI host, as the supervisor reads the same variable. Default <c>&lt;data&gt;/ai/run</c>.</summary>
    public string? AiMarkerPath { get; init; }

    /// <summary>
    /// <c>BULLSEYE_UPDATES_DIR</c>: the <c>updates</c> volume Bullseye shares with the opt-in updater (its heartbeat and status, and the
    /// request Bullseye writes). Default <c>/updates</c>; with no updater there it reads as absent.
    /// </summary>
    public string UpdatesDirectory { get; init; } = Updates.UpdaterLink.DefaultDirectory;

    /// <summary>
    /// <c>BULLSEYE_COMPOSE_CONTRACT</c>: the compose contract the compose file gives the container, from its
    /// <c>x-bullseye-compose</c>. Null in an older compose file, where every update is by hand.
    /// </summary>
    public int? ComposeContract { get; init; }

    /// <summary>The AI host's socket in use.</summary>
    public string AiSocket => AiSocketPath ?? Path.Combine(DataDirectory, "run", "ai.sock");

    /// <summary>The supervisor's marker in use.</summary>
    public string AiMarker => AiMarkerPath ?? Path.Combine(DataDirectory, "ai", "run");

    /// <summary>True for an https address with a host (and a port, 443 when none is named) and nothing else: no login, path, query or fragment. Where a remote AI host may be.</summary>
    public static bool IsAiHostAddress(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsAbsoluteUri
            && address.Scheme == Uri.UriSchemeHttps
            && address.Host.Length > 0
            && address.UserInfo.Length == 0
            && address.AbsolutePath == "/"
            && address.Query.Length == 0
            && address.Fragment.Length == 0;
    }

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

        bool enforceCsp = false;
        switch (Value("BULLSEYE_CSP"))
        {
            case null or "report":
                break;
            case "enforce":
                enforceCsp = true;
                break;
            default:
                problems.Add("BULLSEYE_CSP must be report or enforce.");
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

        int Port(string name, int fallback)
        {
            if (Value(name) is not { } text)
            {
                return fallback;
            }

            if (text.Length <= 5 && text.All(char.IsAsciiDigit) && int.Parse(text, CultureInfo.InvariantCulture) is > 0 and < 65536 and int port)
            {
                return port;
            }

            problems.Add($"{name} must be a port number from 1 to 65535.");
            return fallback;
        }

        int httpsPort = Port("BULLSEYE_HTTPS_PORT", defaults.HttpsPort);
        int httpPort = Port("BULLSEYE_HTTP_PORT", defaults.HttpPort);
        int publicHttpsPort = Port("BULLSEYE_PUBLIC_HTTPS_PORT", defaults.PublicHttpsPort);

        bool proxy = false;
        switch (Value("BULLSEYE_PROXY"))
        {
            case null or "0":
                break;
            case "1":
                proxy = true;
                break;
            default:
                problems.Add("BULLSEYE_PROXY must be 1 or 0.");
                break;
        }

        bool plainHttp = false;
        switch (Value("BULLSEYE_PLAIN_HTTP"))
        {
            case null or "0":
                break;
            case "1":
                plainHttp = true;
                break;
            default:
                problems.Add("BULLSEYE_PLAIN_HTTP must be 1 or 0.");
                break;
        }

        if (proxy && plainHttp)
        {
            problems.Add("BULLSEYE_PLAIN_HTTP is for a server reached directly: behind a reverse proxy (BULLSEYE_PROXY=1) the proxy decides what it serves. Remove one or the other.");
        }

        string[] proxies = Value("BULLSEYE_TRUSTED_PROXIES") is { } proxyList ? proxyList.Split(',', StringSplitOptions.TrimEntries) : [];
        if (proxies.Any(entry => !ListenSetup.TryParseProxy(entry, out _)))
        {
            problems.Add("BULLSEYE_TRUSTED_PROXIES must be IP addresses or CIDR networks separated by commas, such as 192.0.2.1,198.51.100.0/24, each network written with its host bits zero and a prefix of at least 1.");
        }

        if (proxy && proxies.Length == 0)
        {
            problems.Add("BULLSEYE_PROXY=1 needs BULLSEYE_TRUSTED_PROXIES: the addresses the proxy connects from. Without them no forwarded header is believed and every sign-in through the proxy is refused.");
        }
        else if (!proxy && proxies.Length > 0)
        {
            problems.Add("BULLSEYE_TRUSTED_PROXIES is set but BULLSEYE_PROXY is not 1: set BULLSEYE_PROXY=1 to run behind the proxy, or remove BULLSEYE_TRUSTED_PROXIES.");
        }

        string basePath = string.Empty;
        if (Value("BULLSEYE_BASE_PATH") is { } pathText)
        {
            if (!ListenSetup.TryParseBasePath(pathText, out basePath))
            {
                problems.Add("BULLSEYE_BASE_PATH must be a path such as /bullseye: segments of letters, digits, '-', '_', '.' and '~', none of them '.' or '..'.");
            }
            else if (!proxy && basePath.Length > 0)
            {
                problems.Add("BULLSEYE_BASE_PATH is for running behind a reverse proxy: set BULLSEYE_PROXY=1 too, or remove it.");
            }
        }

        string? certificate = Value("BULLSEYE_TLS_CERT");
        string? key = Value("BULLSEYE_TLS_KEY");
        if (key is not null && certificate is null)
        {
            problems.Add("BULLSEYE_TLS_KEY is set without BULLSEYE_TLS_CERT: set both, or neither for a certificate made by the server.");
        }

        IReadOnlyList<IPAddress> certificateAddresses = [];
        if (Value("BULLSEYE_CERT_ADDRESSES") is { } addressList)
        {
            var parsed = new List<IPAddress>();
            foreach (string entry in addressList.Split(',', StringSplitOptions.TrimEntries))
            {
                if (ListenSetup.TryParseProxy(entry, out System.Net.IPNetwork single) && !entry.Contains('/', StringComparison.Ordinal))
                {
                    parsed.Add(single.BaseAddress);
                }
                else
                {
                    problems.Add("BULLSEYE_CERT_ADDRESSES must be IP addresses separated by commas, such as 192.0.2.5,2001:db8::5: no names, ports, networks or empty entries.");
                    break;
                }
            }

            certificateAddresses = [.. parsed.Distinct()];
            if (proxy || certificate is not null)
            {
                problems.Add("BULLSEYE_CERT_ADDRESSES is for the certificate the server makes itself: it does nothing with BULLSEYE_TLS_CERT or behind a reverse proxy (BULLSEYE_PROXY=1). Remove it.");
            }
        }

        if (proxy && certificate is not null)
        {
            problems.Add("BULLSEYE_TLS_CERT is not used behind a reverse proxy (BULLSEYE_PROXY=1), which ends TLS itself: remove one or the other.");
        }

        if (!proxy && httpPort == httpsPort)
        {
            problems.Add("BULLSEYE_HTTP_PORT and BULLSEYE_HTTPS_PORT must be two different ports.");
        }

        Uri? aiAddress = null;
        if (Value("BULLSEYE_AI_ADDRESS") is { } aiText)
        {
            if (Uri.TryCreate(aiText, UriKind.Absolute, out Uri? parsed) && IsAiHostAddress(parsed))
            {
                aiAddress = parsed;
            }
            else
            {
                problems.Add("BULLSEYE_AI_ADDRESS must be an https address with a host, its port (443 when none is named) and nothing more, such as https://192.0.2.20:7444.");
            }
        }

        if (problems.Count > 0)
        {
            throw new ControlStartException(problems);
        }

        return defaults with
        {
            AiSocketPath = Value("BULLSEYE_AI_SOCKET"),
            AiAddress = aiAddress,
            AiPidFile = Value("BULLSEYE_AI_PID_FILE") ?? defaults.AiPidFile,
            AiMarkerPath = Value("BULLSEYE_AI_MARKER"),
            HttpsPort = httpsPort,
            HttpPort = httpPort,
            PublicHttpsPort = publicHttpsPort,
            PlainHttp = plainHttp,
            TlsCertificateFile = certificate,
            TlsKeyFile = key,
            CertificateAddresses = certificateAddresses,
            ProxyMode = proxy,
            TrustedProxies = proxies,
            BasePath = basePath,
            DataDirectory = Value("BULLSEYE_DATA") ?? defaults.DataDirectory,
            KeyDirectory = Value("BULLSEYE_KEY_DIR"),
            WebRoot = Value("BULLSEYE_WEB_ROOT") ?? defaults.WebRoot,
            RecordingsDirectory = Value("BULLSEYE_RECORDINGS") ?? defaults.RecordingsDirectory,
            MediaCoreAddress = media,
            AdminUser = Value(FirstAdminFromEnvironment.UserVariable),
            AdminPassword = Value(FirstAdminFromEnvironment.PasswordVariable),
            SetupCode = Value(Hosting.SetupCode.Variable),
            LogLevel = level,
            ExposeOpenApi = openApi,
            EnforceContentSecurityPolicy = enforceCsp,
            Hostnames = hostnames,
            UpdatesDirectory = Value("BULLSEYE_UPDATES_DIR") ?? defaults.UpdatesDirectory,
            ComposeContract = int.TryParse(Value(UpdateCheckCommand.ComposeContractVariable), NumberStyles.None, CultureInfo.InvariantCulture, out int contract) ? contract : null,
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
        $"ControlOptions {{ DataDirectory = {DataDirectory}, Keys = {Keys}, WebRoot = {WebRoot}, RecordingsDirectory = {RecordingsDirectory}, MediaCoreAddress = {MediaCoreAddress}, AdminUser = {AdminUser}, LogLevel = {LogLevel}, ExposeOpenApi = {ExposeOpenApi}, EnforceContentSecurityPolicy = {EnforceContentSecurityPolicy}, Hostnames = [{string.Join(", ", Hostnames)}], HttpsPort = {HttpsPort}, HttpPort = {HttpPort}, PublicHttpsPort = {PublicHttpsPort}, TlsCertificateFile = {TlsCertificateFile}, TlsKeyFile = {TlsKeyFile}, CertificateAddresses = [{string.Join(", ", CertificateAddresses)}], ProxyMode = {ProxyMode}, TrustedProxies = [{string.Join(", ", TrustedProxies)}], BasePath = {BasePath}, AiSocket = {AiSocket}, AiAddress = {AiAddress}, AiPidFile = {AiPidFile}, AiMarker = {AiMarker} }}");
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
