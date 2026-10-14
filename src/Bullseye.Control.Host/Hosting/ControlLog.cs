using System.Net;
using Bullseye.Control.Domain.Access;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// Every log line of the control host's own code. No method takes a password, a session or
/// known-browser token, a camera login, a request body, or the name typed at a sign-in that
/// failed (people type passwords into that field). The client's address may be logged.
/// </summary>
internal static partial class ControlLog
{
    /// <summary>The category of the API's lines.</summary>
    public const string ApiCategory = "Bullseye.Control.Api";

    /// <summary>The category of the start-up lines.</summary>
    public const string HostCategory = "Bullseye.Control.Host";

    [LoggerMessage(Level = LogLevel.Information, Message = "Control plane starting: data in {DataDirectory}, keys in {KeyDirectory}, media core at {MediaCore}")]
    public static partial void Starting(ILogger logger, string dataDirectory, string keyDirectory, string mediaCore);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The control plane cannot start: {Problem}")]
    public static partial void CannotStart(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} may be read by other users of this machine; make it readable by the control plane's user only")]
    public static partial void OpenToOthers(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "The first admin account {User} was made {How}")]
    public static partial void FirstAdmin(ILogger logger, string user, string how);

    [LoggerMessage(Level = LogLevel.Error, Message = "The first admin account was not made: {Problem}")]
    public static partial void FirstAdminRefused(ILogger logger, string problem);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Variable} is still set, but an account exists, so it changes nothing. Remove it from the environment: it is a password kept in clear beside the installation")]
    public static partial void AdminPasswordStillSet(ILogger logger, string variable);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} signed in from {Source}")]
    public static partial void SignedIn(ILogger logger, string user, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in from {Source} was refused: wrong user name or password")]
    public static partial void SignInRefused(ILogger logger, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A sign-in from {Source} was turned away for {RetryAfterSeconds} s: too many wrong passwords, or every password check was busy")]
    public static partial void SignInTurnedAway(ILogger logger, IPAddress? source, int retryAfterSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} signed out")]
    public static partial void SignedOut(ILogger logger, string user);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{UserId} was denied {Action} on camera {Camera}: {Reason}")]
    public static partial void AccessDenied(ILogger logger, string userId, AccessAction action, string camera, AccessReason reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A {Method} request to {Path} from {Source} was refused: it did not come from this site (origin {Origin}, fetch site {FetchSite})")]
    public static partial void CrossOrigin(ILogger logger, string method, PathString path, IPAddress? source, string origin, string fetchSite);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A {Method} request from {Source} was refused: it came by a name that is not the box's address, localhost, a local name or one listed in BULLSEYE_HOSTNAMES")]
    public static partial void UnknownHost(ILogger logger, string method, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A {Method} request from {Source} was refused: behind a reverse proxy, only the listed proxies and the box itself are served")]
    public static partial void NotThroughProxy(ILogger logger, string method, IPAddress? source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A listed proxy sends X-Forwarded-Proto or X-Forwarded-Host but no X-Forwarded-For: every browser behind it counts as the proxy's address to the sign-in throttle. Have the proxy set X-Forwarded-For. Said once")]
    public static partial void ProxySendsNoForwardedFor(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "BULLSEYE_TRUSTED_PROXIES lists the wide network {Network}: everyone in it may claim any client address. List the proxy's own address or a small network")]
    public static partial void WideTrustedNetwork(ILogger logger, string network);

    [LoggerMessage(Level = LogLevel.Information, Message = "Serving HTTPS on port {HttpsPort}, and on port {HttpPort} a redirect to HTTPS on port {PublicHttpsPort}")]
    public static partial void ListeningDirect(ILogger logger, int httpsPort, int httpPort, int publicHttpsPort);

    [LoggerMessage(Level = LogLevel.Information, Message = "Serving plain HTTP on port {HttpPort} behind a reverse proxy; forwarded headers are believed from {TrustedProxies} only; base path {BasePath}")]
    public static partial void ListeningBehindProxy(ILogger logger, int httpPort, string trustedProxies, string basePath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Behind a reverse proxy with no name in BULLSEYE_HOSTNAMES: only requests by an IP address, localhost or a local name are taken. List the public name the proxy serves the box by")]
    public static partial void ProxyWithoutHostnames(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "HTTPS certificate {Thumbprint} ({Source}), valid until {NotAfter:O}")]
    public static partial void Certificate(ILogger logger, string thumbprint, string source, DateTime notAfter);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The HTTPS certificate {Thumbprint} from BULLSEYE_TLS_CERT ends {NotAfter:O}: browsers refuse it after that. Replace the files and restart")]
    public static partial void CertificateEndsSoon(ILogger logger, string thumbprint, DateTime notAfter);

    [LoggerMessage(Level = LogLevel.Information, Message = "A request to {Route} from {Source} could not be read and was refused with {Status} ({Reason})")]
    public static partial void BadRequest(ILogger logger, string route, IPAddress? source, int status, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "A request to {Route} failed with {ExceptionTypes} (trace {TraceId}); the messages are left out, they may quote what was sent. Stack: {Stack}")]
    public static partial void RequestFailed(ILogger logger, string route, string exceptionTypes, string traceId, string stack);

    [LoggerMessage(Level = LogLevel.Information, Message = "A request body to {Path} from {Source} was refused: {Reason}")]
    public static partial void BodyRefused(ILogger logger, PathString path, IPAddress? source, string reason);
}
