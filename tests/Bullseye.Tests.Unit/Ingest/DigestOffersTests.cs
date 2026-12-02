using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// A camera that offered Digest once is never answered with Basic afterwards: a later offer of Basic alone is more likely someone on the
/// path than a changed camera, and Basic sends the password in the clear.
/// </summary>
public class DigestOffersTests
{
    private const string Digest = "Digest realm=\"IP Camera\", nonce=\"abc123\"";
    private const string Basic = "Basic realm=\"IP Camera\"";
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public void Basic_alone_is_refused_from_a_camera_that_offered_digest_before_and_the_reason_says_so()
    {
        ChallengeChoice choice = LoginPolicy.Choose([Basic], fullOfferKnown: true, digestOfferedBefore: true);

        Assert.Null(choice.Challenge);
        Assert.Contains("offered Digest before", choice.Refusal, StringComparison.Ordinal);
        Assert.Contains("offered Digest before", LoginPolicy.Decide(true, choice.Challenge, false, false, 0, choice.Refusal).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Digest_is_still_answered_and_basic_still_is_from_a_camera_never_seen_to_offer_digest()
    {
        Assert.Equal(Digest, LoginPolicy.Choose([Basic, Digest], fullOfferKnown: true, digestOfferedBefore: true).Challenge);
        Assert.Equal(Basic, LoginPolicy.Choose([Basic], fullOfferKnown: true, digestOfferedBefore: false).Challenge);
    }

    [Fact]
    public void A_camera_is_told_apart_by_host_and_port_whatever_the_path_the_case_or_how_the_default_port_is_written()
    {
        var offers = new DigestOffers();
        Assert.False(offers.OfferedBefore(new Uri("rtsp://cam.example/main")));

        offers.Remember(new Uri("rtsp://Cam.Example/main"));

        Assert.True(offers.OfferedBefore(new Uri("rtsp://cam.example:554/sub")));
        Assert.True(offers.OfferedBefore(new Uri("rtsp://CAM.example/other?x=1")));
        Assert.False(offers.OfferedBefore(new Uri("rtsp://cam.example:8554/main")));
        Assert.False(offers.OfferedBefore(new Uri("rtsp://other.example/main")));
        Assert.False(offers.OfferedBefore(new Uri("rtsps://cam.example/main")));

        offers.Remember(new Uri("rtsps://cam.example:322/main"));
        Assert.True(offers.OfferedBefore(new Uri("rtsps://cam.example/main")));
    }

    [Fact]
    public async Task A_later_session_to_a_camera_that_offered_digest_never_sends_basic_when_only_basic_is_offered()
    {
        using var camera = new TcpListener(IPAddress.Loopback, 0);
        camera.Start();
        int port = ((IPEndPoint)camera.LocalEndpoint).Port;
        var offers = new DigestOffers();
        RtspStreamOptions Options() => new()
        {
            CameraId = "gate",
            Role = StreamRole.Main,
            Address = new Uri($"rtsp://127.0.0.1:{port}/main"),
            UserName = "viewer",
            Password = "do-not-send-in-clear",
            ReceiveAudio = false,
            DigestOffers = offers,
        };

        // The real camera: it offers Digest, and turns the login down.
        Task<List<string>> first = AnswerAsync(camera, "WWW-Authenticate: " + Digest + "\r\n");
        BackchannelFinding refused = await RtspDescribeProbe.ProbeBackchannelAsync(Options(), TimeProvider.System, NullLogger.Instance, CancellationToken.None).WaitAsync(Soon);
        Assert.Contains(await first.WaitAsync(Soon), request => request.Contains("Authorization: Digest", StringComparison.Ordinal));

        // Someone on the path in its place: Basic alone.
        Task<List<string>> second = AnswerAsync(camera, "WWW-Authenticate: " + Basic + "\r\n");
        BackchannelFinding downgraded = await RtspDescribeProbe.ProbeBackchannelAsync(Options(), TimeProvider.System, NullLogger.Instance, CancellationToken.None).WaitAsync(Soon);
        List<string> requests = await second.WaitAsync(Soon);

        Assert.Equal(RtspEndReason.AuthenticationFailed, refused.Ended);
        Assert.Equal(RtspEndReason.AuthenticationFailed, downgraded.Ended);
        Assert.All(requests, request => Assert.DoesNotContain("Authorization", request, StringComparison.Ordinal));
        Assert.Single(requests);
    }

    /// <summary>Takes one connection and answers every request on it 401 with <paramref name="challenge"/>; the requests, until it closes.</summary>
    private static async Task<List<string>> AnswerAsync(TcpListener listener, string challenge)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        var requests = new List<string>();
        while (await ReadRequestAsync(stream) is { Length: > 0 } request)
        {
            requests.Add(request);
            string cseq = request.Split("\r\n").First(line => line.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase))["CSeq:".Length..].Trim();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"RTSP/1.0 401 Unauthorized\r\nCSeq: {cseq}\r\n{challenge}\r\n"));
            await stream.FlushAsync();
        }

        return requests;
    }

    private static async Task<string> ReadRequestAsync(NetworkStream stream)
    {
        var request = new StringBuilder();
        byte[] one = new byte[1];
        while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            int read;
            try
            {
                read = await stream.ReadAsync(one);
            }
            catch (IOException)
            {
                return string.Empty;
            }

            if (read == 0)
            {
                return string.Empty;
            }

            request.Append((char)one[0]);
        }

        return request.ToString();
    }
}
