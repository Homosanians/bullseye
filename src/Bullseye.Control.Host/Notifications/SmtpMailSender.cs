using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// Sends mail through the mail server the admin set, with MailKit.
/// <list type="bullet">
/// <item>The login never travels in clear: STARTTLS must succeed (a server that offers none is refused before the login) or the
/// connection is TLS from the first byte.</item>
/// <item>The certificate is judged by the system's trust store; nothing overrides it in the product (<paramref name="trust"/> is for tests).</item>
/// <item>No protocol logger is attached, so the conversation (which holds the password) is never written anywhere.</item>
/// <item>Every exception is reduced to a <see cref="MailFailure"/> by its type. Neither the exception nor its message, nor the
/// server's reply, reaches a log or an answer. One warning names the failure and the host, not the user name.</item>
/// <item>The whole send, connecting included, has <see cref="Limit"/>: the dispatcher sends one notice at a time, so a hung server
/// must not hold up every other delivery.</item>
/// </list>
/// </summary>
public sealed class SmtpMailSender(MailServerStore store, TimeProvider time, ILogger logger, MailTargets targets, RemoteCertificateValidationCallback? trust = null, TimeSpan? limit = null) : IMailSender
{
    /// <summary>The longest one mail may take from the first connect to the last reply.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private enum Phase
    {
        Connect,
        Login,
        Send,
    }

    private readonly TimeSpan _limit = limit ?? Limit;

    public bool IsConfigured => store.Read() is not null;

    public async Task<MailFailure?> SendAsync(MailMessage message, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var deadline = new CancellationTokenSource(_limit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        Phase phase = Phase.Connect;
        MailServerSettings? settings = null;
        try
        {
            settings = store.Read();
            if (settings is null)
            {
                return MailFailure.Other;
            }

            string? password = settings.UserName.Length > 0 ? store.Password() : null;
            MimeMessage mime = Build(settings, message);
            using var client = new SmtpClient();
            client.Timeout = (int)_limit.TotalMilliseconds;
            if (trust is not null)
            {
                client.ServerCertificateValidationCallback = trust;
            }

            using Socket socket = await targets.ConnectAsync(settings.Host, settings.Port, linked.Token).ConfigureAwait(false);
            await client.ConnectAsync(socket, settings.Host, settings.Port, settings.Security == MailSecurity.Tls ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls, linked.Token).ConfigureAwait(false);
            if (settings.UserName.Length > 0)
            {
                phase = Phase.Login;
                await client.AuthenticateAsync(settings.UserName, password ?? string.Empty, linked.Token).ConfigureAwait(false);
            }

            phase = Phase.Send;
            await client.SendAsync(mime, linked.Token).ConfigureAwait(false);
            await QuitAsync(client).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Every failure is reduced to its kind; the exception and its text are dropped on purpose.
        catch (Exception error)
#pragma warning restore CA1031
        {
            MailFailure failure = Classify(error, phase);
            ControlLog.MailSendFailed(logger, settings?.Host ?? "-", failure.ToString());
            return failure;
        }
    }

    /// <summary>The kind of a failure, from the type of the exception and the step it came in. The text of the exception is never read.</summary>
    private static MailFailure Classify(Exception error, Phase phase)
    {
        switch (error)
        {
            case OperationCanceledException or TimeoutException:
                return MailFailure.Timeout;
            case SslHandshakeException:
                return MailFailure.CertificateNotTrusted;
            case MailKit.Security.AuthenticationException:
                return MailFailure.LoginRefused;
            case SmtpCommandException { ErrorCode: SmtpErrorCode.RecipientNotAccepted }:
                return MailFailure.RecipientRefused;
            case SmtpCommandException when phase == Phase.Login:
                return MailFailure.LoginRefused;
            case SocketException { SocketErrorCode: SocketError.TimedOut }:
                return MailFailure.Timeout;
            case SocketException:
                return MailFailure.Unreachable;
            case System.IO.IOException { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut } }:
                return MailFailure.Timeout;
            case System.IO.IOException:
                return MailFailure.Unreachable;

            // MailKit's STARTTLS option throws this when the server lists no STARTTLS; the same type comes from a missing AUTH later.
            case NotSupportedException when phase == Phase.Connect:
                return MailFailure.NoEncryption;
            case ParseException:
                return MailFailure.RecipientRefused;
            default:
                return MailFailure.Other;
        }
    }

    private static MimeMessage Build(MailServerSettings settings, MailMessage message)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress("Bullseye", settings.FromAddress));
        mime.To.Add(MailboxAddress.Parse(message.To));

        // A subject is one line: a line break in it (from a camera's name) would start a header of its own.
        mime.Subject = message.Subject.Replace('\r', ' ').Replace('\n', ' ');
        var body = new TextPart("plain");
        body.SetText(Encoding.UTF8, message.Body);
        mime.Body = body;
        return mime;
    }

    private async Task QuitAsync(SmtpClient client)
    {
        // The mail is sent; a server that does not say goodbye properly has not failed it.
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(2), time);
            await client.DisconnectAsync(true, wait.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
            // Dropped.
        }
    }
}
