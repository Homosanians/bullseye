using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security.WebPush;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Sends one Web Push (RFC 8030) over HTTPS: the payload encrypted for the device (RFC 8291) and the request signed with the
/// box's VAPID key (RFC 8292). It POSTs only to <see cref="PushEndpoints"/>, never follows a redirect (the named client is
/// built without), gives up after <see cref="Limit"/> in all (connect included) so that a hung service cannot stall the
/// notifications behind it, and writes the service's host suffix in the log, never the address, the keys or the payload.
/// </summary>
public sealed class WebPushSender : IPushSender
{
    /// <summary>The name of the <see cref="HttpClient"/> the box sends push with.</summary>
    public const string ClientName = "push";

    /// <summary>The whole send, connect included.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>The longest wait a <c>Retry-After</c> may ask for; more is cut to this.</summary>
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromHours(1);

    private const string FallbackSubject = "https://bullseye.invalid/";

    private readonly IHttpClientFactory _clients;
    private readonly VapidSigner _signer;
    private readonly Func<string?> _contact;
    private readonly IReadOnlyCollection<string> _extraHosts;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <param name="contact">The first admin's e-mail address when one is set, else null (read at every send).</param>
    /// <param name="extraHosts">Exact host names allowed besides the push services; empty outside tests.</param>
    public WebPushSender(IHttpClientFactory clients, VapidSigner signer, Func<string?> contact, IReadOnlyCollection<string> extraHosts, TimeProvider time, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(signer);
        ArgumentNullException.ThrowIfNull(contact);
        ArgumentNullException.ThrowIfNull(extraHosts);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(loggers);
        _clients = clients;
        _signer = signer;
        _contact = contact;
        _extraHosts = extraHosts;
        _time = time;
        _logger = loggers.CreateLogger(ControlLog.HostCategory);
        if (extraHosts.Count > 0)
        {
            string hosts = string.Join(", ", extraHosts);
            ControlLog.PushExtraHostsEnabled(_logger, PushEndpoints.ExtraHostsVariable, hosts);
        }
    }

    /// <summary>The handler of the <c>push</c> client: 5 s to connect, no redirect, no cookie.</summary>
    public static SocketsHttpHandler CreateHandler() => new() { ConnectTimeout = TimeSpan.FromSeconds(5), AllowAutoRedirect = false, UseCookies = false };

    public async Task<PushOutcome> SendAsync(PushSubscriptionRecord subscription, ReadOnlyMemory<byte> payload, TimeSpan ttl, string urgency, CancellationToken cancellation) =>
        (await SendDetailedAsync(subscription, payload, ttl, urgency, cancellation).ConfigureAwait(false)).Outcome;

    public async Task<PushSendResult> SendDetailedAsync(PushSubscriptionRecord subscription, ReadOnlyMemory<byte> payload, TimeSpan ttl, string urgency, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentException.ThrowIfNullOrEmpty(urgency);
        if (!Uri.TryCreate(subscription.Endpoint, UriKind.Absolute, out Uri? endpoint) || !PushEndpoints.IsAllowed(endpoint, _extraHosts))
        {
            // Never a request to a host that is not a push service, whatever was stored.
            ControlLog.PushEndpointNotAllowed(_logger, subscription.Id);
            return new PushSendResult(PushOutcome.Failed);
        }

        string where = PushEndpoints.ForLog(subscription.Endpoint);
        string subject = _contact() is { Length: > 0 } address ? "mailto:" + address : FallbackSubject;
        byte[] body;
        try
        {
            body = WebPushCrypto.Encrypt(payload.Span, subscription.P256dh, subscription.Auth);
        }
        catch (Exception error) when (error is ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            // The device's key cannot be used (or the payload is too long): trying again changes nothing, and nothing is sent unencrypted.
            ControlLog.PushUnreachable(_logger, subscription.Id, where, error.GetType().Name);
            return new PushSendResult(PushOutcome.Failed);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("TTL", ((long)ttl.TotalSeconds).ToString(CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Urgency", urgency);
        request.Headers.TryAddWithoutValidation("Authorization", _signer.AuthorizationFor(endpoint, subject));

        try
        {
            using var limit = new CancellationTokenSource(Limit, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
            using HttpClient client = _clients.CreateClient(ClientName);
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            PushOutcome outcome = response.StatusCode switch
            {
                HttpStatusCode.Created or HttpStatusCode.Accepted => PushOutcome.Delivered,
                HttpStatusCode.NotFound or HttpStatusCode.Gone => PushOutcome.Gone,
                HttpStatusCode.TooManyRequests => PushOutcome.Retry,
                >= HttpStatusCode.InternalServerError => PushOutcome.Retry,
                _ => PushOutcome.Failed,
            };

            if (outcome != PushOutcome.Delivered)
            {
                ControlLog.PushRefused(_logger, subscription.Id, where, (int)response.StatusCode);
            }

            return new PushSendResult(outcome, outcome == PushOutcome.Retry ? RetryAfterOf(response) : null, (int)response.StatusCode);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException)
        {
            // A time out or a connection that failed: the service may answer another time. Only the kind is kept.
            ControlLog.PushUnreachable(_logger, subscription.Id, where, error.GetType().Name);
            return new PushSendResult(PushOutcome.Retry);
        }
    }

    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        RetryConditionHeaderValue? header = response.Headers.RetryAfter;
        TimeSpan? wait = header?.Delta ?? (header?.Date is { } date ? date - _time.GetUtcNow() : null);
        return wait is { } value && value > TimeSpan.Zero ? (value > MaxRetryAfter ? MaxRetryAfter : value) : null;
    }
}
