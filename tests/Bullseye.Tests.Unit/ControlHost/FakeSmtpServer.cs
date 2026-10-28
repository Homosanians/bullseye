using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Enough of an SMTP server (RFC 5321) for a mail client to talk to over loopback: <c>EHLO</c>, <c>STARTTLS</c> with a test
/// certificate (or TLS from the first byte), <c>AUTH PLAIN</c>, <c>MAIL</c>, <c>RCPT</c>, <c>DATA</c> and <c>QUIT</c>. It records what
/// it was sent, and answers as the test sets. It listens on loopback only; no mail ever leaves the test.
/// </summary>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private static readonly Lazy<X509Certificate2> Certificate = new(MakeCertificate);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly List<string> _commands = [];
    private readonly List<string> _recipients = [];
    private readonly List<string> _passwords = [];
    private readonly List<string> _messages = [];
    private Task _accepting = Task.CompletedTask;

    public FakeSmtpServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    /// <summary>A certificate check for a test client: only this server's own certificate passes, nothing else.</summary>
    public static bool TrustTestCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors) =>
        certificate is not null && string.Equals(certificate.GetCertHashString(), Certificate.Value.GetCertHashString(), StringComparison.Ordinal);

    /// <summary>Lists STARTTLS in the answer to EHLO (the default). Without it the server also offers AUTH in clear, to show it is not used.</summary>
    public bool OffersStartTls { get; set; } = true;

    /// <summary>TLS from the first byte (port 465 style).</summary>
    public bool ImplicitTls { get; set; }

    /// <summary>The answer to a login, or null to accept it (<c>235</c>).</summary>
    public string? AuthReply { get; set; }

    /// <summary>The answer to <c>RCPT TO</c>, or null to accept it (<c>250</c>).</summary>
    public string? RcptReply { get; set; }

    /// <summary>When set, a client is accepted and never answered.</summary>
    public bool Silent { get; set; }

    /// <summary>Every command line received, in the clear or not, with the payload of <c>AUTH</c> removed.</summary>
    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_gate)
            {
                return [.. _commands];
            }
        }
    }

    /// <summary>The addresses of every <c>RCPT TO</c>.</summary>
    public IReadOnlyList<string> Recipients
    {
        get
        {
            lock (_gate)
            {
                return [.. _recipients];
            }
        }
    }

    /// <summary>The passwords of every <c>AUTH PLAIN</c>.</summary>
    public IReadOnlyList<string> Passwords
    {
        get
        {
            lock (_gate)
            {
                return [.. _passwords];
            }
        }
    }

    /// <summary>The text of every message received (headers and body).</summary>
    public IReadOnlyList<string> Messages
    {
        get
        {
            lock (_gate)
            {
                return [.. _messages];
            }
        }
    }

    public void Start() => _accepting = Task.Run(AcceptAsync);

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        try
        {
            await _accepting.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception error) when (error is OperationCanceledException or TimeoutException or ObjectDisposedException or SocketException)
        {
            // The listener was closed under it.
        }

        _stop.Dispose();
    }

    private static X509Certificate2 MakeCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        // A key that was made in memory is not one the TLS stack on Windows can use until it has been through a PFX.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (Silent)
                {
                    await Task.Delay(Timeout.Infinite, _stop.Token);
                    return;
                }

                bool secured = false;
                if (ImplicitTls)
                {
                    stream = await UpgradeAsync(stream);
                    secured = true;
                }

                var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                await WriteAsync(stream, "220 fake.test ESMTP ready");
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    string verb = line.Split(' ', 2)[0].ToUpperInvariant();
                    Record(verb == "AUTH" ? "AUTH" : line);
                    switch (verb)
                    {
                        case "EHLO":
                        case "HELO":
                            string offers = "250-fake.test\r\n"
                                + (OffersStartTls && !secured ? "250-STARTTLS\r\n" : string.Empty)
                                + (secured || !OffersStartTls ? "250-AUTH PLAIN LOGIN\r\n" : string.Empty)
                                + "250 8BITMIME";
                            await WriteAsync(stream, offers);
                            break;
                        case "STARTTLS":
                            await WriteAsync(stream, "220 go ahead");
                            stream = await UpgradeAsync(stream);
                            reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
                            secured = true;
                            break;
                        case "AUTH":
                            string[] parts = line.Split(' ', 3);
                            string payload = parts.Length > 2 ? parts[2] : string.Empty;
                            if (payload.Length == 0)
                            {
                                await WriteAsync(stream, "334 ");
                                payload = await reader.ReadLineAsync(_stop.Token) ?? string.Empty;
                            }

                            // PLAIN: authorization id, user name and password, separated by NUL.
                            string[] fields = Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Split('\0');
                            lock (_gate)
                            {
                                _passwords.Add(fields[^1]);
                            }

                            await WriteAsync(stream, AuthReply ?? "235 2.7.0 accepted");
                            break;
                        case "MAIL":
                            await WriteAsync(stream, "250 ok");
                            break;
                        case "RCPT":
                            int open = line.IndexOf('<', StringComparison.Ordinal);
                            int close = line.IndexOf('>', StringComparison.Ordinal);
                            lock (_gate)
                            {
                                _recipients.Add(line[(open + 1)..close]);
                            }

                            await WriteAsync(stream, RcptReply ?? "250 ok");
                            break;
                        case "DATA":
                            await WriteAsync(stream, "354 end with a dot");
                            var text = new StringBuilder();
                            while (await reader.ReadLineAsync(_stop.Token) is { } row && row != ".")
                            {
                                text.AppendLine(row.StartsWith("..", StringComparison.Ordinal) ? row[1..] : row);
                            }

                            lock (_gate)
                            {
                                _messages.Add(text.ToString());
                            }

                            await WriteAsync(stream, "250 queued");
                            break;
                        case "QUIT":
                            await WriteAsync(stream, "221 bye");
                            return;
                        default:
                            await WriteAsync(stream, "250 ok");
                            break;
                    }
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or AuthenticationException or ObjectDisposedException or SocketException)
            {
                // The client went away, or the test ended.
            }
        }
    }

    private void Record(string line)
    {
        lock (_gate)
        {
            _commands.Add(line);
        }
    }

    private static async Task<SslStream> UpgradeAsync(Stream inner)
    {
        var tls = new SslStream(inner, leaveInnerStreamOpen: false);
        await tls.AuthenticateAsServerAsync(Certificate.Value, clientCertificateRequired: false, SslProtocols.Tls12 | SslProtocols.Tls13, checkCertificateRevocation: false);
        return tls;
    }

    private static async Task WriteAsync(Stream stream, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text + "\r\n");
        await stream.WriteAsync(bytes);
        await stream.FlushAsync();
    }
}
