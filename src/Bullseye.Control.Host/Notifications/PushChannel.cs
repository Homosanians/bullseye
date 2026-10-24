using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security.WebPush;

namespace Bullseye.Control.Host.Notifications;

/// <summary>Browser push (<c>push</c>): a notice goes to every device the user has set up, all at once.</summary>
public sealed class PushChannel(PushSubscriptionStore subscriptions, IPushSender sender, TimeProvider time, ILoggerFactory loggers) : INotificationChannel
{
    public const string ChannelName = "push";

    /// <summary>How long a push service keeps a message for a device that is off.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    private const string Ellipsis = "…";

    private static readonly JsonSerializerOptions PayloadJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);

    public string Name => ChannelName;

    public string? UnavailableReason(UserRecord user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return subscriptions.ForUser(user.Id).Count == 0 ? "No device of this user is set up for push." : null;
    }

    /// <summary><c>high</c> for a camera or the recorder, <c>normal</c> for the rest.</summary>
    public static string UrgencyOf(string trigger) =>
        trigger is NotificationTriggers.CameraOffline or NotificationTriggers.CameraOnline or NotificationTriggers.RecorderUnreachable ? "high" : "normal";

    public async Task<DeliveryResult> DeliverAsync(UserRecord user, Notice notice, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(notice);
        IReadOnlyList<PushSubscriptionRecord> devices = subscriptions.ForUser(user.Id);
        if (devices.Count == 0)
        {
            return new DeliveryResult(DeliveryOutcome.Failed, "No device of this user is set up for push.");
        }

        byte[] payload = PayloadFor(notice);
        string urgency = UrgencyOf(notice.Trigger);

        // All devices at once: each send has a limit of its own, so the whole takes as long as the slowest and not their sum.
        PushSendResult[] results = await Task.WhenAll(devices.Select(device => SendOneAsync(device, payload, urgency, cancellation))).ConfigureAwait(false);

        if (results.Any(result => result.Outcome == PushOutcome.Delivered))
        {
            return new DeliveryResult(DeliveryOutcome.Sent, null);
        }

        PushSendResult[] retries = [.. results.Where(result => result.Outcome == PushOutcome.Retry)];
        if (retries.Length > 0)
        {
            return new DeliveryResult(DeliveryOutcome.Retry, "The push service did not take the notification.") { RetryAfter = retries.Max(result => result.RetryAfter) };
        }

        return new DeliveryResult(
            DeliveryOutcome.Failed,
            results.All(result => result.Outcome == PushOutcome.Gone) ? "The device is no longer set up for push." : "The push service refused the notification.");
    }

    /// <summary>
    /// The payload the service worker shows: <c>{"v":1,"title","body","path","eventId","at"}</c> as UTF-8 JSON, the body cut
    /// (and ended with "…") until it fits in <see cref="WebPushCrypto.MaxPlaintextBytes"/>.
    /// </summary>
    public static byte[] PayloadFor(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (Serialize(notice, notice.Body) is { } whole)
        {
            return whole;
        }

        // The longest start of the body that fits: the fit only gets worse with length, so search for it.
        int low = 0;
        int high = notice.Body.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (Serialize(notice, Cut(notice.Body, middle)) is null)
            {
                high = middle - 1;
            }
            else
            {
                low = middle;
            }
        }

        return Serialize(notice, Cut(notice.Body, low)) ?? throw new InvalidOperationException("A notice's title and path alone do not fit in one push.");
    }

    private static string Cut(string text, int length)
    {
        // Not between the halves of a surrogate pair.
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        return text[..length] + Ellipsis;
    }

    private static byte[]? Serialize(Notice notice, string body)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                v = 1,
                title = notice.Title,
                body,
                path = notice.Path,
                eventId = notice.EventId,
                at = notice.AtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            },
            PayloadJson);
        return bytes.Length <= WebPushCrypto.MaxPlaintextBytes ? bytes : null;
    }

    private async Task<PushSendResult> SendOneAsync(PushSubscriptionRecord device, byte[] payload, string urgency, CancellationToken cancellation)
    {
        PushSendResult result;
        try
        {
            result = await sender.SendDetailedAsync(device, payload, Ttl, urgency, cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One device failing must not stop the others; only the kind of exception is kept.
        catch (Exception error)
#pragma warning restore CA1031
        {
            ControlLog.PushSenderThrew(_logger, device.Id, error.GetType().Name);
            result = new PushSendResult(PushOutcome.Retry);
        }

        switch (result.Outcome)
        {
            case PushOutcome.Delivered:
                subscriptions.Delivered(device.Id, time.GetUtcNow());
                break;
            case PushOutcome.Gone:
                subscriptions.Gone(device.Id);
                string service = PushEndpoints.ForLog(device.Endpoint);
                ControlLog.PushDeviceGone(_logger, device.Id, service);
                break;
            default:
                subscriptions.Failed(device.Id);
                break;
        }

        return result;
    }
}
