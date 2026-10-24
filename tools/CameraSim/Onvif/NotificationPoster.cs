using System.Text;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// Posts a Basic Notification to the address a subscriber named. It never follows a redirect: a consumer address is
/// the subscriber's word, and a redirect from it could otherwise lead the simulator to its own control paths.
/// </summary>
public sealed class NotificationPoster : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>Posts the envelope; the answer is not looked at.</summary>
    public async Task PostAsync(Uri consumer, string envelope, CancellationToken cancellation)
    {
        using var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
        using HttpResponseMessage reply = await _http.PostAsync(consumer, content, cancellation).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
