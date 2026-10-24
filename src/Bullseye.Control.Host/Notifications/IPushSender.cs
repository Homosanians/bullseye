using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>How one push to one device went.</summary>
public enum PushOutcome
{
    /// <summary>The push service took it (201 or 202).</summary>
    Delivered,

    /// <summary>The push service says the device is gone (404 or 410): the subscription is deleted.</summary>
    Gone,

    /// <summary>The push service is busy or did not answer in time (429, 5xx, a time out): try again later.</summary>
    Retry,

    /// <summary>It will not go and trying again will not help.</summary>
    Failed,
}

/// <summary><see cref="PushOutcome"/> with the wait the push service asked for (<c>Retry-After</c>), when it did.</summary>
public readonly record struct PushSendResult(PushOutcome Outcome, TimeSpan? RetryAfter = null, int? Status = null);

/// <summary>Sends one push to one device.</summary>
public interface IPushSender
{
    /// <param name="subscription">The device.</param>
    /// <param name="payload">The plain payload (UTF-8 JSON); the sender encrypts it.</param>
    /// <param name="ttl">How long the push service keeps the message for a device that is off.</param>
    /// <param name="urgency"><c>very-low</c>, <c>low</c>, <c>normal</c> or <c>high</c>.</param>
    Task<PushOutcome> SendAsync(PushSubscriptionRecord subscription, ReadOnlyMemory<byte> payload, TimeSpan ttl, string urgency, CancellationToken cancellation);

    /// <summary>The same, with the <c>Retry-After</c> the service gave. A sender with no such wait to report need not override it.</summary>
    async Task<PushSendResult> SendDetailedAsync(PushSubscriptionRecord subscription, ReadOnlyMemory<byte> payload, TimeSpan ttl, string urgency, CancellationToken cancellation) =>
        new(await SendAsync(subscription, payload, ttl, urgency, cancellation).ConfigureAwait(false));
}
