namespace Bullseye.Control.Host.Notifications;

/// <summary>The words for a mail that did not go: fixed sentences, never the server's reply or an exception's text.</summary>
public static class MailTexts
{
    public static string Describe(MailFailure failure) => failure switch
    {
        MailFailure.Unreachable => "The mail server does not answer.",
        MailFailure.NoEncryption => "The mail server offers no encryption, so Bullseye will not send the password to it.",
        MailFailure.CertificateNotTrusted => "The mail server's certificate is not trusted by this server.",
        MailFailure.LoginRefused => "The mail server refused the user name or password.",
        MailFailure.RecipientRefused => "The mail server refused the address.",
        MailFailure.Timeout => "The mail server took too long.",
        _ => "The mail could not be sent.",
    };
}
