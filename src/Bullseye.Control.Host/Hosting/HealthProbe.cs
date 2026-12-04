namespace Bullseye.Control.Host.Hosting;

/// <summary>
/// The container's health check: this same executable started with <c>--health</c> asks the
/// running control plane, over the loopback, whether it answers (<c>GET api/v1/health/ready</c>).
/// The image has no curl, and needs none. It opens no database and no key, makes nothing and logs
/// nothing: the running control plane holds the database's lock.
/// <para>
/// Directly reached, the box serves HTTPS on <see cref="ControlOptions.HttpsPort"/> with its own
/// certificate, which is accepted here because the request never leaves the loopback; its plain
/// port only redirects to a port nothing listens on inside the container. Behind a proxy, the plain
/// port under the base path is the one served, and the loopback is let through it.
/// </para>
/// </summary>
public static class HealthProbe
{
    /// <summary>How long the probe waits for the answer; the image's health check gives it 10 s in all.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The client's own limit in wall time, far past <see cref="Timeout"/>: the clock given decides the five seconds, and this only ends a
    /// request that would otherwise wait for ever on a clock that does not move.
    /// </summary>
    internal static readonly TimeSpan Backstop = TimeSpan.FromMinutes(2);

    /// <summary>The address the probe asks.</summary>
    public static Uri AddressFor(ControlOptions options) => AddressFor(options, "health/ready");

    /// <summary>The loopback address of an API route, <paramref name="route"/> under <c>api/v1/</c>; the update gate asks its own.</summary>
    public static Uri AddressFor(ControlOptions options, string route)
    {
        ArgumentNullException.ThrowIfNull(options);
        string scheme = options.ProxyMode ? "http" : "https";
        int port = options.ProxyMode ? options.HttpPort : options.HttpsPort;
        return new Uri($"{scheme}://127.0.0.1:{port}{options.BasePath}/api/v1/{route}");
    }

    /// <returns>0 when the control plane answers 200, 1 otherwise.</returns>
    public static Task<int> RunAsync(ControlOptions options) => RunAsync(options, TimeProvider.System);

    /// <summary>The probe with its <see cref="Timeout"/> counted on <paramref name="time"/>.</summary>
    /// <returns>0 when the control plane answers 200, 1 otherwise.</returns>
    internal static async Task<int> RunAsync(ControlOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        // The five seconds are counted on the clock given; the client's own limit is only a backstop.
        using HttpClient http = NewClient(Backstop);
        using var deadline = new CancellationTokenSource(Timeout, time);
        try
        {
            using HttpResponseMessage response = await http.GetAsync(AddressFor(options), deadline.Token).ConfigureAwait(false);
            return response.StatusCode == System.Net.HttpStatusCode.OK ? 0 : 1;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }

    /// <summary>A client for the loopback, which follows no redirect, keeps no cookie, uses no proxy and waits <see cref="Timeout"/>.</summary>
    internal static HttpClient NewClient() => NewClient(Timeout);

    private static HttpClient NewClient(TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };

        // Any certificate: the box's own self-signed one or the user's, which names no loopback address. The request goes to
        // 127.0.0.1 and never leaves the machine. It reads "ready", or for the update gate the token-guarded health/update, whose
        // token comes from a file in the same container.
#pragma warning disable CA5359
        handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
#pragma warning restore CA5359
        return new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
    }
}
