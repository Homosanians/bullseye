using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// The e-mail channel (<c>email</c> in the matrix): one plain-text mail to the user's address through <see cref="IMailSender"/>.
/// A mail that could not reach the server or timed out is tried again; a refusal is not. Three failures in a row raise the
/// <c>mail-failing</c> alert until a mail goes. Nothing here logs an address or a text.
/// </summary>
public sealed class MailChannel(IMailSender sender, SettingsStore settings, MailFailureAlerts alerts, TimeProvider time, ILogger logger) : INotificationChannel
{
    public const string ChannelName = "email";

    public string Name => ChannelName;

    public string? UnavailableReason(UserRecord user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!sender.IsConfigured)
        {
            return "No mail server is set up.";
        }

        return string.IsNullOrWhiteSpace(user.Email) ? "This user has no e-mail address." : null;
    }

    public async Task<DeliveryResult> DeliverAsync(UserRecord user, Notice notice, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(notice);
        if (UnavailableReason(user) is { } reason)
        {
            return new DeliveryResult(DeliveryOutcome.Failed, reason);
        }

        var message = new MailMessage(user.Email!, "[Bullseye] " + notice.Title, BodyOf(notice));
        MailFailure? failure = await sender.SendAsync(message, cancellation).ConfigureAwait(false);
        if (failure is not { } failed)
        {
            if (alerts.Succeeded())
            {
                ControlLog.MailFailingCleared(logger);
            }

            return new DeliveryResult(DeliveryOutcome.Sent, null);
        }

        // One user's refused address says nothing about the server, so it neither counts nor clears.
        if (failed != MailFailure.RecipientRefused && alerts.Failed(failed, time.GetUtcNow()))
        {
            ControlLog.MailFailingRaised(logger, MailFailureAlerts.Threshold, failed.ToString());
        }

        DeliveryOutcome outcome = failed is MailFailure.Unreachable or MailFailure.Timeout ? DeliveryOutcome.Retry : DeliveryOutcome.Failed;
        return new DeliveryResult(outcome, MailTexts.Describe(failed));
    }

    private string BodyOf(Notice notice)
    {
        string where = settings.ResolveGlobal().Settings.PublicUrl is { } address
            ? "Open: " + SettingsCodec.PublicUrlText(address) + "/" + notice.Path
            : "Open Bullseye to see more.";
        return notice.Body + "\n\n" + where;
    }
}
