namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// The contact the push services see (the VAPID subject), read at every use: see <see cref="WebPushSender.ContactOf"/>.
/// Null when the box has none, and Apple's push service then refuses every push.
/// </summary>
public sealed class PushContact(Func<string?> read)
{
    /// <summary>The address, or null when no admin has an e-mail address and the mail server has no sender.</summary>
    public string? Current => read();

    /// <summary>The words added to a refused test when the box has no contact.</summary>
    public const string MissingHint = "Apple refuses push until an admin has an e-mail address.";

    /// <summary>Whether a device's endpoint is Apple's push service, the one that refuses push without a contact.</summary>
    public static bool IsApple(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? address)
        && address.Host.EndsWith(".push.apple.com", StringComparison.OrdinalIgnoreCase);
}
