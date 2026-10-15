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

    /// <summary>The address the probe asks.</summary>
    public static Uri AddressFor(ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string scheme = options.ProxyMode ? "http" : "https";
        int port = options.ProxyMode ? options.HttpPort : options.HttpsPort;
        return new Uri($"{scheme}://127.0.0.1:{port}{options.BasePath}/api/v1/health/ready");
    }

    /// <returns>0 when the control plane answers 200, 1 otherwise.</returns>
    public static async Task<int> RunAsync(ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false };

        // Any certificate: the box's own self-signed one or the user's, which names no loopback address. The request
        // goes to 127.0.0.1 and never leaves the machine, and it carries nothing secret and reads only "ready".
#pragma warning disable CA5359
        handler.SslOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
#pragma warning restore CA5359
        using var http = new HttpClient(handler) { Timeout = Timeout };
        try
        {
            using HttpResponseMessage response = await http.GetAsync(AddressFor(options)).ConfigureAwait(false);
            return response.StatusCode == System.Net.HttpStatusCode.OK ? 0 : 1;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return 1;
        }
    }
}
