using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// One thing to tell a user. The title and body are plain words with a camera's name and never hold an address, a login or
/// an error's text. <paramref name="Path"/> is the in-app route the notice opens (<c>#/devices/&lt;camera&gt;</c>,
/// <c>#/settings/storage</c> or <c>#/live</c>).
/// </summary>
public sealed record Notice(string EventId, string Phase, string Trigger, string? CameraId, string Title, string Body, string Path, DateTimeOffset AtUtc)
{
    /// <summary>
    /// The picture a push shows, as an address relative to the app (<c>api/v1/devices/&lt;camera&gt;/footage/still?at=…</c>,
    /// <see cref="NoticeTexts.StillPath"/>, or an alert's <see cref="NoticeTexts.BestFramePath"/>); null for none. The device fetches it
    /// with the user's session, as the app does.
    /// </summary>
    public string? Image { get; init; }

    /// <summary>For an alert of our detector, what it is about besides its words (D28); null for every other notice.</summary>
    public AlertFacts? Alert { get; init; }

    /// <summary>
    /// True for a notice the user's quiet hours let through without a sound (an important one, <see cref="Domain.Notifications.NoticeDelivery.Silent"/>):
    /// a push shows it silently and asks the push service for no hurry. E-mail makes no sound of its own and sends it as it is.
    /// </summary>
    public bool Silent { get; init; }
}

/// <summary>What an alert of our detector names: the camera's display name, the label, and the alert zone's name (empty for the whole frame).</summary>
public sealed record AlertFacts(string CameraName, string Label, string Zone);

/// <summary>How one send went.</summary>
public enum DeliveryOutcome
{
    /// <summary>It went.</summary>
    Sent,

    /// <summary>It did not, but may another time (the service did not answer, the server was busy).</summary>
    Retry,

    /// <summary>It did not, and trying again will not help (a refused address, nothing set up).</summary>
    Failed,
}

/// <param name="Outcome">How it went.</param>
/// <param name="Problem">Plain words for the user when it did not go; never the text of an exception or a server's answer. Not logged.</param>
public sealed record DeliveryResult(DeliveryOutcome Outcome, string? Problem)
{
    /// <summary>For a <see cref="DeliveryOutcome.Retry"/>: the wait the service asked for (<c>Retry-After</c>). The dispatcher waits at least this long, up to an hour.</summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>
/// A way of reaching a user: e-mail (Task 16) and push (Task 17) plug in here, registered as
/// <see cref="INotificationChannel"/> services. The dispatcher decides who is told what and when; a channel only sends.
/// </summary>
public interface INotificationChannel
{
    /// <summary><c>push</c> or <c>email</c>: the name of the matrix column it serves.</summary>
    string Name { get; }

    /// <summary>Null when the user can get this channel; else why not, in plain words.</summary>
    string? UnavailableReason(UserRecord user);

    /// <summary>
    /// Sends one notice to the user. A channel that throws is treated as <see cref="DeliveryOutcome.Retry"/>.
    /// <para>
    /// For the channels of Tasks 16 and 17: the dispatcher handles changes one at a time, in order, on one task, so a slow send
    /// delays every notice behind it. Give every network call a short time limit of its own, a few seconds, and return
    /// <see cref="DeliveryOutcome.Retry"/> when it runs out. The dispatcher's own limit (60 s) is only the last resort.
    /// </para>
    /// </summary>
    Task<DeliveryResult> DeliverAsync(UserRecord user, Notice notice, CancellationToken cancellation);
}
