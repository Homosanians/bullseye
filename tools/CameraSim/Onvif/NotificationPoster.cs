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

    /// <summary>
    /// The client's own limit in wall time, far past <see cref="Timeout"/>: the poster's clock decides the five seconds, and this only ends a
    /// post that would otherwise wait for ever on a clock that does not move.
    /// </summary>
    public static readonly TimeSpan Backstop = TimeSpan.FromMinutes(2);

    // The five seconds are counted on the poster's clock (below); the client's own limit is only a backstop.
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Backstop };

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
