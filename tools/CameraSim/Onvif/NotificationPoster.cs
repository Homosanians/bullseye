using System.Text;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// Posts a Basic Notification to the address a subscriber named. It never follows a redirect: a consumer address is
/// the subscriber's word, and a redirect from it could otherwise lead the simulator to its own control paths.
/// </summary>
public sealed class NotificationPoster(TimeProvider time) : IDisposable
{
    /// <summary>How long a post waits for its answer, as a camera waits, before it is dropped.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time;

    // The five seconds are counted on the poster's clock (below), not by the client.
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>A poster that counts its five seconds on the wall clock, as a camera does.</summary>
    public NotificationPoster()
        : this(TimeProvider.System)
    {
    }

    /// <summary>Posts the envelope; the answer is not looked at.</summary>
    public async Task PostAsync(Uri consumer, string envelope, CancellationToken cancellation)
    {
        using var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
        using var deadline = new CancellationTokenSource(Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        using HttpResponseMessage reply = await _http.PostAsync(consumer, content, linked.Token).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
