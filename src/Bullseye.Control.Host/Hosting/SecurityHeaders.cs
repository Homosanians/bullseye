using Microsoft.AspNetCore.Http;

namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The headers every answer carries: nosniff, no framing, the referrer rule, the Content-Security-Policy and, where the
/// certificate is one a browser trusts on its own, HSTS. Written first, so that answers written before the routes (an unknown
/// host, the redirect to HTTPS) carry them too; the policy and HSTS are worked out as the answer starts, when the forwarded
/// scheme and host of a listed proxy have been applied and the Host allow-list has run.
/// </summary>
public static class SecurityHeaders
{
    /// <summary>The policy's name when it is enforced.</summary>
    public const string EnforcedHeader = "Content-Security-Policy";

    /// <summary>The policy's name when a browser only reports what it would have blocked.</summary>
    public const string ReportOnlyHeader = "Content-Security-Policy-Report-Only";

    /// <summary>A year. No <c>includeSubDomains</c> and no <c>preload</c>: the box answers for its own name only.</summary>
    public const string Hsts = "max-age=31536000";

    /// <summary>
    /// The policy for the web app as Vite builds it (security audit 2026-11-14, finding 1): its scripts, styles, fonts and workers are
    /// files of this origin, with no inline script or <c>&lt;style&gt;</c> (React's <c>style</c> props write through the CSSOM, which
    /// <c>style-src</c> does not cover). ONNX Runtime compiles Talk's noise removal from WebAssembly (<c>'wasm-unsafe-eval'</c>); Live
    /// and Playback play <c>blob:</c> media sources; stills are <c>blob:</c> images; the CSS has <c>data:</c> pictures and may inline a
    /// small font. The WebSocket source is named as well as <c>'self'</c>, which older Safari does not match to <c>wss:</c>.
    /// </summary>
    /// <param name="socketSource">The page's WebSocket origin (<c>wss://host</c>), or null when the request's host is not one the box answers to.</param>
    public static string Policy(string? socketSource) =>
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; worker-src 'self'; style-src 'self'; img-src 'self' blob: data:; "
        + "media-src 'self' blob:; font-src 'self' data:; "
        + (socketSource is null ? "connect-src 'self'; " : $"connect-src 'self' {socketSource}; ")
        + "manifest-src 'self'; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    /// <summary>Registers the headers for one answer; called by the first middleware.</summary>
    public static void Add(HttpContext context, ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        IHeaderDictionary headers = context.Response.Headers;

        // All of them as the answer starts: the exception handler clears the headers before it writes a 500.
        context.Response.OnStarting(() =>
        {
            HttpRequest request = context.Request;
            headers.XContentTypeOptions = "nosniff";
            headers.XFrameOptions = "DENY";
            headers["Referrer-Policy"] = "same-origin";

            // A name the allow-list refused is the client's to choose: it is never written back, here as anywhere else.
            string? socket = HostNames.IsAllowed(request.Host, options.Hostnames)
                ? $"{(request.IsHttps ? "wss" : "ws")}://{request.Host.Value}"
                : null;
            headers[options.EnforceContentSecurityPolicy ? EnforcedHeader : ReportOnlyHeader] = Policy(socket);
            if (SendsHsts(request, options))
            {
                // With plain HTTP served beside it, a browser that was told to use HTTPS alone is told to forget that.
                headers.StrictTransportSecurity = options.PlainHttp ? "max-age=0" : Hsts;
            }

            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// HSTS only where the certificate the browser sees is one it trusts without the box's local CA: the user's own
    /// (<c>BULLSEYE_TLS_CERT</c>), or the reverse proxy's, when a listed proxy forwarded <c>https</c>. Under the local CA a renewed
    /// or changed certificate could no longer be clicked through, and the owner would be locked out (ListenSetup).
    /// </summary>
    public static bool SendsHsts(HttpRequest request, ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);

        // Behind a proxy the scheme is a listed proxy's X-Forwarded-Proto, applied by then; nobody else's is believed.
        return request.IsHttps && (options.ProxyMode || options.TlsCertificateFile is not null);
    }
}
