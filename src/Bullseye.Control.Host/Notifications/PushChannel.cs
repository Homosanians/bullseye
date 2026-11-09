using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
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

    /// <summary>How many devices of one user are sent to at once.</summary>
    public const int MaxParallelSends = 4;

    /// <summary>A device the push service refused (400 or 403) this many times in a row is removed.</summary>
    public const int PruneAfterRefusals = 10;

    private const string Ellipsis = "…";

    private static readonly JsonSerializerOptions PayloadJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.HostCategory);

    public string Name => ChannelName;

    public string? UnavailableReason(UserRecord user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return subscriptions.ForUser(user.Id).Count == 0 ? "No device of this user is set up for push." : null;
    }

    /// <summary><c>high</c> for a camera, the recorder, or an alert of our detector (someone in a zone now), <c>normal</c> for the rest.</summary>
    public static string UrgencyOf(string trigger) =>
        trigger is NotificationTriggers.CameraOffline or NotificationTriggers.CameraOnline or NotificationTriggers.RecorderUnreachable || NotificationTriggers.IsDetectorAlert(trigger)
            ? "high"
            : "normal";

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
        string urgency = notice.Silent ? "normal" : UrgencyOf(notice.Trigger);

        // Up to four devices at once: each send has a limit of its own, so the whole takes a few of the slowest and not their sum.
        using var slots = new SemaphoreSlim(MaxParallelSends);
        PushSendResult[] results = await Task.WhenAll(devices.Select(async device =>
        {
            await slots.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                return await SendOneAsync(device, payload, urgency, cancellation).ConfigureAwait(false);
            }
            finally
            {
                slots.Release();
            }
        })).ConfigureAwait(false);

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
    /// Sends <paramref name="notice"/> to one device only (a device's "Send a test"), as a notice goes to each of the
    /// user's devices: a push that gets through clears the device's "Not getting through", one that fails counts, and a device the
    /// service says is gone is deleted. A refused test never prunes the device (<see cref="PruneAfterRefusals"/>): only real notices do.
    /// </summary>
    public async Task<PushSendResult> DeliverToDeviceAsync(PushSubscriptionRecord device, Notice notice, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(notice);
        string urgency = notice.Silent ? "normal" : UrgencyOf(notice.Trigger);
        return await SendOneAsync(device, PayloadFor(notice), urgency, cancellation, prune: false).ConfigureAwait(false);
    }

    /// <summary>
    /// The payload the service worker shows: <c>{"v":1,"title","body","path","eventId","at"}</c> as UTF-8 JSON, with
    /// <c>"image"</c> (the notice's still or best frame, relative to the app) when it has one, and for an alert of our detector
    /// <c>"cameraId"</c>, <c>"camera"</c>, <c>"label"</c> and <c>"zone"</c>, fitted in <see cref="WebPushCrypto.MaxPlaintextBytes"/>:
    /// the picture goes first, then the body is cut (and ended with "…"), then the title.
    /// </summary>
    public static byte[] PayloadFor(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (Serialize(notice, notice.Title, notice.Body) is { } whole)
        {
            return whole;
        }

        // The words matter more than the picture: a payload that is too long goes without it before any word is cut.
        notice = notice with { Image = null };
        if (Serialize(notice, notice.Title, notice.Body) is { } withoutImage)
        {
            return withoutImage;
        }

        // The longest start of the body that fits: the fit only gets worse with length, so search for it.
        if (Longest(notice.Body, body => Serialize(notice, notice.Title, body)) is { } cutBody)
        {
            return cutBody;
        }

        // Not even an empty body fits: the title is cut too (never an exception: the notice must still go).
        return Longest(notice.Title, title => Serialize(notice, title, string.Empty))
            ?? Serialize(notice with { Path = string.Empty, EventId = string.Empty }, string.Empty, string.Empty)!;
    }

    private static byte[]? Longest(string text, Func<string, byte[]?> serialize)
    {
        int low = -1;
        int high = text.Length;
        byte[]? best = null;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            byte[]? fitted = serialize(Cut(text, middle));
            if (fitted is null)
            {
                high = middle - 1;
            }
            else
            {
                low = middle;
                best = fitted;
            }
        }

        return best;
    }

    private static string Cut(string text, int length)
    {
        if (length <= 0)
        {
            return string.Empty;
        }

        // Not between the halves of a surrogate pair.
        if (length < text.Length && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        return text[..length] + Ellipsis;
    }

    private static byte[]? Serialize(Notice notice, string title, string body)
    {
        string at = notice.AtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var payload = new JsonObject { ["v"] = 1, ["title"] = title, ["body"] = body, ["path"] = notice.Path, ["eventId"] = notice.EventId, ["at"] = at };
        if (notice.Image is { } image)
        {
            payload["image"] = image;
        }

        if (notice.Silent)
        {
            // An important notice in the user's quiet hours: the service worker shows it without a sound.
            payload["silent"] = true;
        }

        if (notice.Alert is { } alert)
        {
            // D28: an alert names its camera, label and zone besides its words; never a picture's bytes.
            payload["cameraId"] = notice.CameraId;
            payload["camera"] = alert.CameraName;
            payload["label"] = alert.Label;
            payload["zone"] = alert.Zone;
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, PayloadJson);
        return bytes.Length <= WebPushCrypto.MaxPlaintextBytes ? bytes : null;
    }

    private async Task<PushSendResult> SendOneAsync(PushSubscriptionRecord device, byte[] payload, string urgency, CancellationToken cancellation, bool prune = true)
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
                if (prune && result.Outcome == PushOutcome.Failed && result.Status is 400 or 403
                    && subscriptions.Find(device.Id) is { } failing && failing.Failures >= PruneAfterRefusals)
                {
                    subscriptions.Gone(device.Id);
                    string where = PushEndpoints.ForLog(device.Endpoint);
                    ControlLog.PushDevicePruned(_logger, device.Id, where, failing.Failures);
                }

                break;
        }

        return result;
    }
}
