using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// Where the control plane listens, and what it believes about who is asking (decision D16).
/// <list type="bullet">
/// <item>Direct (the default): HTTPS on <see cref="ControlOptions.HttpsPort"/> with the
/// <see cref="ServingCertificate"/>, and on <see cref="ControlOptions.HttpPort"/> plain HTTP that
/// only redirects to HTTPS on <see cref="ControlOptions.PublicHttpsPort"/>. No session, cookie or
/// body is ever handled over plain HTTP. No HSTS: a self-signed certificate under HSTS can no
/// longer be clicked through, so a renewed or changed certificate would lock the owner out.</item>
/// <item>Behind a reverse proxy (<see cref="ControlOptions.ProxyMode"/>): plain HTTP on
/// <see cref="ControlOptions.HttpPort"/> only; the proxy ends TLS. Its <c>X-Forwarded-For</c>,
/// <c>-Proto</c> and <c>-Host</c> are believed when the connection comes from one of
/// <see cref="ControlOptions.TrustedProxies"/> and from nobody else, and for one hop only (the
/// entry the listed proxy added). With them the session cookie's <c>Secure</c>, the cross-site
/// check and <see cref="ClientAddress"/> all see the browser's scheme, host and address.
/// Under a <see cref="ControlOptions.BasePath"/> only paths below it are served.</item>
/// </list>
/// Then, in both modes and on every request, the Host allow-list (<see cref="HostNames.IsAllowed"/>),
/// before the redirect (so a redirect never names a host that was not vetted) and before any
/// session, body or file work.
/// </summary>
public static class ListenSetup
{
    /// <summary>Registers the forwarded-header rules, the certificate and the listeners. Called before the tests' changes.</summary>
    /// <exception cref="ControlStartException">A trusted proxy entry cannot be read.</exception>
    public static void Configure(WebApplicationBuilder builder, ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ProxyMode)
        {
            var networks = new List<System.Net.IPNetwork>();
            foreach (string proxy in options.TrustedProxies)
            {
                if (!TryParseProxy(proxy, out System.Net.IPNetwork network))
                {
                    throw new ControlStartException("BULLSEYE_TRUSTED_PROXIES must be IP addresses or CIDR networks separated by commas.");
                }

                networks.Add(network);
            }

            builder.Services.Configure<ForwardedHeadersOptions>(forwarded =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;

                // One hop: the entry the listed proxy wrote. An entry further left was written by
                // whoever connected to the proxy, and is believed by nobody here.
                forwarded.ForwardLimit = 1;
                forwarded.KnownProxies.Clear();
                forwarded.KnownIPNetworks.Clear();
                foreach (System.Net.IPNetwork network in networks)
                {
                    forwarded.KnownIPNetworks.Add(network);
                }
            });
        }

        if (!options.Listen)
        {
            return;
        }

        if (!options.ProxyMode)
        {
            builder.Services.AddSingleton(services => ServingCertificate.Load(options, services.GetRequiredService<TimeProvider>()));
        }

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            Bind(kestrel, options, options.HttpPort, _ => { });
            if (!options.ProxyMode)
            {
                ServingCertificate serving = kestrel.ApplicationServices.GetRequiredService<ServingCertificate>();
                Bind(kestrel, options, options.HttpsPort, listen => listen.UseHttps(https =>
                {
                    https.ServerCertificate = serving.Certificate;
                    https.ServerCertificateChain = serving.Chain;
                }));
            }
        });
    }

    /// <summary>The first middleware after the exception handler: forwarded headers, the Host allow-list, the base path, the redirect.</summary>
    public static void Use(WebApplication app, ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(options);
        if (options.ProxyMode)
        {
            // The middleware believes a connection without an address (it counts it as a server
            // with no native address); no listed proxy can be such a connection, so its headers go.
            app.Use((context, next) =>
            {
                if (context.Connection.RemoteIpAddress is null)
                {
                    IHeaderDictionary headers = context.Request.Headers;
                    headers.Remove("X-Forwarded-For");
                    headers.Remove("X-Forwarded-Proto");
                    headers.Remove("X-Forwarded-Host");
                }

                return next(context);
            });
            app.UseForwardedHeaders();
        }

        ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.ApiCategory);
        ApiMeasurements measurements = app.Services.GetRequiredService<ApiMeasurements>();
        app.Use(async (context, next) =>
        {
            if (HostNames.IsAllowed(context.Request.Host, options.Hostnames))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            // The name is not repeated, in the answer or the log: it is the client's to choose.
            IPAddress? source = ClientAddress.Of(context);
            ControlLog.UnknownHost(logger, context.Request.Method, source);
            measurements.Refused("unknown_host");
            await Problems.Of(
                StatusCodes.Status400BadRequest,
                Problems.UnknownHost,
                "This box is not reached by that name",
                $"Open it by its IP address, localhost or a .local name, or list the name you use in {HostNames.Variable}.")
                .ExecuteAsync(context)
                .ConfigureAwait(false);
        });

        if (options.BasePath.Length > 0)
        {
            // Only requests under the base path are this application's; the proxy passes it through unstripped.
            app.Use((context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments(options.BasePath, out PathString rest))
                {
                    return Problems.Missing("The page").ExecuteAsync(context);
                }

                // The base path itself, without its slash: the web app's relative asset paths would
                // resolve outside it, so the browser is sent to the slash first (relative: the host is vetted).
                if (!rest.HasValue && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
                {
                    context.Response.StatusCode = StatusCodes.Status302Found;
                    context.Response.Headers.Location = context.Request.PathBase.Add(options.BasePath).Value + "/" + context.Request.QueryString.Value;
                    return Task.CompletedTask;
                }

                context.Request.PathBase = context.Request.PathBase.Add(options.BasePath);
                context.Request.Path = rest.HasValue ? rest : "/";
                return next(context);
            });
        }

        if (!options.ProxyMode && options.Listen)
        {
            // Plain HTTP only says where HTTPS is. The public port is named, which behind Docker's
            // port mapping is not the port listened on. 302 and 307, never permanent: ports change.
            app.Use((context, next) =>
            {
                HttpRequest request = context.Request;
                if (request.IsHttps)
                {
                    return next(context);
                }

                HostString target = options.PublicHttpsPort == 443 ? new HostString(request.Host.Host) : new HostString(request.Host.Host, options.PublicHttpsPort);
                context.Response.StatusCode = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)
                    ? StatusCodes.Status302Found
                    : StatusCodes.Status307TemporaryRedirect;
                context.Response.Headers.Location = UriHelper.BuildAbsolute("https", target, request.PathBase, request.Path, request.QueryString);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>
    /// Starts the host. A listener that cannot bind (the port is taken, or below 1024 for a user
    /// that may not) is logged and thrown as <see cref="ControlStartException"/>, which the process
    /// turns into exit code 2.
    /// </summary>
    public static async Task StartAsync(WebApplication app, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        try
        {
            await app.StartAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or SocketException or UnauthorizedAccessException)
        {
            string problem = $"The control plane cannot listen: {error.Message} Free the port, or choose others with BULLSEYE_HTTPS_PORT and BULLSEYE_HTTP_PORT.";
            ILogger logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory);
            ControlLog.CannotStart(logger, problem);
            throw new ControlStartException(problem, error);
        }
    }

    /// <summary>
    /// One entry of <c>BULLSEYE_TRUSTED_PROXIES</c>: an address (four decimal numbers, or IPv6 with
    /// no zone) or a CIDR network whose host bits are zero. An IPv4 address written as IPv6
    /// (<c>::ffff:a.b.c.d</c>) is taken as the IPv4 address.
    /// </summary>
    internal static bool TryParseProxy(string text, out System.Net.IPNetwork network)
    {
        ArgumentNullException.ThrowIfNull(text);
        network = default;
        if (text.Contains('%', StringComparison.Ordinal))
        {
            return false;
        }

        string address = text;
        int? bits = null;
        if (text.IndexOf('/', StringComparison.Ordinal) is var slash and >= 0)
        {
            address = text[..slash];
            string length = text[(slash + 1)..];
            if (length.Length is 0 or > 3 || !length.All(char.IsAsciiDigit))
            {
                return false;
            }

            bits = int.Parse(length, System.Globalization.CultureInfo.InvariantCulture);
        }

        bool v6 = address.Contains(':', StringComparison.Ordinal);
        if (!(v6 || HostNames.IsDottedQuad(address)) || !IPAddress.TryParse(address, out IPAddress? parsed))
        {
            return false;
        }

        if (parsed.IsIPv4MappedToIPv6 && bits is null)
        {
            parsed = parsed.MapToIPv4();
        }

        int full = parsed.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (bits is > 128 || bits > full)
        {
            return false;
        }

        // Host bits that are not zero: 198.51.100.5/24 is refused, not read as some network.
        network = new System.Net.IPNetwork(parsed, bits ?? full);
        return IsBaseOf(parsed, bits ?? full);
    }

    /// <summary>
    /// <c>BULLSEYE_BASE_PATH</c>, with or without its slashes: <c>bullseye/</c> gives <c>/bullseye</c>,
    /// and <c>/</c> gives none. Segments of unreserved URL characters only, none of them <c>.</c> or <c>..</c>.
    /// </summary>
    internal static bool TryParseBasePath(string text, out string path)
    {
        ArgumentNullException.ThrowIfNull(text);
        path = string.Empty;
        string trimmed = text.Trim('/');
        if (trimmed.Length == 0)
        {
            return true;
        }

        string[] segments = trimmed.Split('/');
        if (segments.Any(segment => segment.Length == 0 || segment is "." or ".." || !segment.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~')))
        {
            return false;
        }

        path = "/" + trimmed;
        return true;
    }

    /// <summary>True when every bit of <paramref name="address"/> after the first <paramref name="bits"/> is zero.</summary>
    private static bool IsBaseOf(IPAddress address, int bits)
    {
        byte[] bytes = address.GetAddressBytes();
        for (int bit = bits; bit < bytes.Length * 8; bit++)
        {
            if ((bytes[bit / 8] & (0x80 >> (bit % 8))) != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static void Bind(KestrelServerOptions kestrel, ControlOptions options, int port, Action<ListenOptions> configure)
    {
        if (options.BindAddress is { } address)
        {
            kestrel.Listen(address, port, configure);
        }
        else
        {
            kestrel.ListenAnyIP(port, configure);
        }
    }
}
