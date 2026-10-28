namespace Bullseye.Control.Host.Notifications;

/// <summary>One mail to one address. Nothing here is logged: the address and the text belong to the person.</summary>
public sealed record MailMessage(string To, string Subject, string Body)
{
    public override string ToString() => nameof(MailMessage);
}

/// <summary>Why a mail did not go, in the few ways a person can act on. Never carries the server's own words.</summary>
public enum MailFailure
{
    /// <summary>Nothing answers at the host and port, or the name does not resolve, or the address is not one Bullseye will connect to.</summary>
    Unreachable,

    /// <summary>The server offers no encryption, so the password is not sent to it.</summary>
    NoEncryption,

    /// <summary>The server's certificate is not one the system trusts.</summary>
    CertificateNotTrusted,

    /// <summary>The server refused the user name or password.</summary>
    LoginRefused,

    /// <summary>The server refused the recipient's address.</summary>
    RecipientRefused,

    /// <summary>The server did not finish in time.</summary>
    Timeout,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>Sends mail through the box's mail server (Task 16). A test swaps it for a fake.</summary>
public interface IMailSender
{
    /// <summary>True when a mail server is set up.</summary>
    bool IsConfigured { get; }

    /// <summary>Sends one mail. Null when it went; else why not. Gives up in about ten seconds; throws only when <paramref name="cancellation"/> is the caller's.</summary>
    Task<MailFailure?> SendAsync(MailMessage message, CancellationToken cancellation);
}
