using System.Net.Sockets;
using System.Security.Authentication;

namespace Bullseye.Control.Host.Network;

/// <summary>One answer of the connectivity check. <paramref name="Detail"/> is always one of the fixed sentences of <see cref="ConnectivityCheck"/>.</summary>
public sealed record CheckModel(string Target, bool Ok, string Detail);

/// <summary>The body of <c>POST network/check</c>.</summary>
public sealed record NetworkChecksModel(IReadOnlyList<CheckModel> Checks);

/// <summary>Where the mail server is: what Task 16's store holds. Never carries a login.</summary>
public sealed record MailEndpoint(string Host, int Port);

/// <summary>Opens a TCP connection and closes it again. The product's is <see cref="ConnectivityCheck.OpenTcpAsync"/>; a test's answers what the test set.</summary>
public delegate Task TcpProbe(string host, int port, CancellationToken cancellation);

/// <summary>
/// The network page's connectivity check (decision D22, owner question Q14): can the box reach the
/// push services and its mail server. The targets are fixed here; no request goes anywhere else, and
/// nothing a user typed is put in an address. The checks run one at a time, 5 s each, through the named
/// <see cref="ClientName"/> client: <c>HEAD</c>, where any answer, a 405 included, counts as reachable.
/// The mail server is a TCP connect to the host and port the mail settings name, and is left out when
/// there are none. A result never repeats an address: the detail is one of six fixed sentences.
/// Task 16 must validate the host and port it hands over as the mail endpoint.
/// </summary>
public sealed class ConnectivityCheck(IHttpClientFactory clients, TimeProvider time, Func<MailEndpoint?> mailServer, TcpProbe? connect = null)
{
    /// <summary>The name of the <see cref="HttpClient"/> this check uses (registered in <c>ControlApp</c>).</summary>
    public const string ClientName = "network-check";

    public const string Reachable = "Reachable.";
    public const string NotResolved = "The name does not resolve.";
    public const string NoAnswer = "No answer within 5 s.";
    public const string Refused = "The connection was refused.";
    public const string NotTrusted = "The certificate is not trusted.";
    public const string Failed = "The connection failed.";

    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The fixed services, in the order they are checked.</summary>
    public static IReadOnlyList<(string Target, Uri Address)> Services { get; } =
    [
        ("pushGoogle", new Uri("https://fcm.googleapis.com/")),
        ("pushMozilla", new Uri("https://updates.push.services.mozilla.com/")),
        ("pushApple", new Uri("https://web.push.apple.com/")),
        ("pushMicrosoft", new Uri("https://wns2-par02p.notify.windows.com/")),
    ];

    private readonly TcpProbe _connect = connect ?? OpenTcpAsync;

    public async Task<IReadOnlyList<CheckModel>> RunAsync(CancellationToken cancellation)
    {
        List<CheckModel> checks = [];
        foreach ((string target, Uri address) in Services)
        {
            checks.Add(await CheckAsync(target, token => HeadAsync(address, token), cancellation).ConfigureAwait(false));
        }

        if (mailServer() is { } mail)
        {
            checks.Add(await CheckAsync("mailServer", token => _connect(mail.Host, mail.Port, token), cancellation).ConfigureAwait(false));
        }

        return checks;
    }

    public static async Task OpenTcpAsync(string host, int port, CancellationToken cancellation)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(host, port, cancellation).ConfigureAwait(false);
    }

    private async Task HeadAsync(Uri address, CancellationToken cancellation)
    {
        using HttpClient http = clients.CreateClient(ClientName);
        using var request = new HttpRequestMessage(HttpMethod.Head, address);

        // Any answer proves the way is open; the status is of no interest.
        using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
    }

    private async Task<CheckModel> CheckAsync(string target, Func<CancellationToken, Task> attempt, CancellationToken cancellation)
    {
        using var limit = new CancellationTokenSource(Limit, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, limit.Token);
        try
        {
            await attempt(linked.Token).ConfigureAwait(false);
            return new CheckModel(target, true, Reachable);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new CheckModel(target, false, NoAnswer);
        }
        catch (Exception error)
        {
            // Whatever else went wrong (a bad port, a refused setup) is a row, never a 500.
            return new CheckModel(target, false, DetailOf(error));
        }
    }

    /// <summary>The fixed sentence for a failed attempt. Only a socket refusal is a refusal; what is none of the named cases is <see cref="Failed"/>.</summary>
    internal static string DetailOf(Exception error)
    {
        for (Exception? at = error; at is not null; at = at.InnerException)
        {
            switch (at)
            {
                case AuthenticationException:
                    return NotTrusted;
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData }:
                    return NotResolved;
                case SocketException { SocketErrorCode: SocketError.TimedOut }:
                    return NoAnswer;
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }:
                    return Refused;
                case HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }:
                    return NotResolved;
            }
        }

        return Failed;
    }
}
