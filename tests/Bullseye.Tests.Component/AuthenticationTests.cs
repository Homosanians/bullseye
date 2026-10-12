using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Media.Ingest.Rtsp;

namespace Bullseye.Tests.Component;

/// <summary>
/// Logging in to the simulator's protected path, which asks for digest authentication on
/// one port and basic on the other. A wrong password must end the stream for good, with
/// its own reason and after a single try: cameras lock an account that is hammered.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public class AuthenticationTests
{
    private const string ProtectedPath = "secure/main";
    private const string WrongPassword = "not-the-password";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    public static TheoryData<string> Schemes => ["digest", "basic"];

    private static Uri Protected(string scheme) =>
        scheme == "digest" ? CameraSim.Address(ProtectedPath) : CameraSim.BasicAddress(ProtectedPath);

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task The_right_password_gets_video(string scheme)
    {
        await using StreamRun run = StreamRun.Start(Protected(scheme), CameraSim.User, CameraSim.Password);

        await run.UntilAsync(r => r.VideoCount >= 25, Soon, "a second of video");

        Assert.Empty(run.Ends);
        Assert.Contains("asked for a login", run.Log, StringComparison.Ordinal);
        Assert.Contains(scheme, run.Log, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(CameraSim.Password, run.Log, StringComparison.Ordinal);
    }

    [SimulatorFact]
    public async Task A_login_given_inside_the_address_works_and_stays_out_of_the_log()
    {
        var address = new UriBuilder(CameraSim.Address(ProtectedPath)) { UserName = CameraSim.User, Password = CameraSim.Password }.Uri;
        await using StreamRun run = StreamRun.Start(address);

        await run.UntilAsync(r => r.VideoCount >= 25, Soon, "a second of video");

        Assert.DoesNotContain(CameraSim.Password, run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraSim.User + ":", run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(CameraSim.User + "@", run.Log, StringComparison.Ordinal);
    }

    [SimulatorTheory]
    [MemberData(nameof(Schemes))]
    public async Task A_wrong_password_ends_with_the_authentication_reason_after_one_try(string scheme)
    {
        await using StreamRun run = StreamRun.Start(Protected(scheme), CameraSim.User, WrongPassword);

        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Equal(RtspEndReason.AuthenticationFailed, Assert.Single(run.Ends).Item.Reason);
        Assert.Equal(0, run.VideoCount);

        // One connection, and on it one request without a login and one with: no retry storm.
        string log = run.Log;
        Assert.True(Count(log, "Connecting to") == 1, log);
        Assert.True(Count(log, "DESCRIBE answered 401") == 2, log);
        Assert.Contains("rejected the user name or password", log, StringComparison.Ordinal);
        Assert.Contains("will not retry", log, StringComparison.Ordinal);
        Assert.DoesNotContain(WrongPassword, log, StringComparison.Ordinal);
    }

    [SimulatorFact]
    public async Task A_protected_stream_without_any_login_ends_with_the_authentication_reason()
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address(ProtectedPath));

        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Equal(1, Count(run.Log, "Connecting to"));
        Assert.Equal(1, Count(run.Log, "DESCRIBE answered 401"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_camera_that_offers_digest_and_basic_is_answered_with_digest_whichever_comes_last(bool basicLast)
    {
        // No simulator needed: a few lines of RTSP from a local socket. The password must never
        // cross it in a form that can be read back, which Basic is.
        const string Secret = "do-not-send-in-clear";
        const string Digest = "WWW-Authenticate: Digest realm=\"sim\", nonce=\"5ccc069c403ebaf9f0171e9517f40e41\"\r\n";
        const string Basic = "WWW-Authenticate: Basic realm=\"sim\"\r\n";
        using var camera = new TcpListener(IPAddress.Loopback, 0);
        camera.Start();
        int port = ((IPEndPoint)camera.LocalEndpoint).Port;
        Task<string> answering = Task.Run(async () =>
        {
            using TcpClient client = await camera.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            string options = await ReadRequestAsync(stream);
            await WriteAsync(stream, $"RTSP/1.0 200 OK\r\nCSeq: {CSeqOf(options)}\r\nPublic: OPTIONS, DESCRIBE, SETUP, PLAY\r\n\r\n");
            string describe = await ReadRequestAsync(stream);
            string challenges = basicLast ? Digest + Basic : Basic + Digest;
            await WriteAsync(stream, $"RTSP/1.0 401 Unauthorized\r\nCSeq: {CSeqOf(describe)}\r\n{challenges}\r\n");
            string withLogin = await ReadRequestAsync(stream);
            await WriteAsync(stream, $"RTSP/1.0 401 Unauthorized\r\nCSeq: {CSeqOf(withLogin)}\r\n\r\n");
            return withLogin;
        });

        await using StreamRun run = StreamRun.Start(new Uri($"rtsp://127.0.0.1:{port}/stream"), CameraSim.User, Secret);
        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);
        string request = await answering.WaitAsync(Soon);

        Assert.Contains("Authorization: Digest username=\"viewer\"", request, StringComparison.Ordinal);
        Assert.DoesNotContain("Basic", request, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.ASCII.GetBytes($"{CameraSim.User}:{Secret}")), request, StringComparison.Ordinal);
        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
        Assert.Contains("chosen from 2 offered", run.Log, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, run.Log, StringComparison.Ordinal);
    }

    private static async Task<string> ReadRequestAsync(NetworkStream stream)
    {
        var request = new StringBuilder();
        byte[] buffer = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            if (await stream.ReadAsync(buffer) == 0)
            {
                break;
            }

            request.Append((char)buffer[0]);
        }

        return request.ToString();
    }

    private static string CSeqOf(string request) =>
        request.Split("\r\n").First(line => line.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase))[5..].Trim();

    private static async Task WriteAsync(NetworkStream stream, string answer) =>
        await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));

    [SimulatorFact]
    public async Task A_wrong_user_name_is_an_authentication_failure_too()
    {
        await using StreamRun run = StreamRun.Start(CameraSim.Address(ProtectedPath), "nobody", CameraSim.Password);

        RtspSessionEnd end = await run.EndsByItselfAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, end.Reason);
    }
}
