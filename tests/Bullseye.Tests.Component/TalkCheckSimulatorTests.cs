using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Host.Talk;
using Bullseye.Control.Onvif;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Ingest.Rtsp;
using Microsoft.Extensions.Logging.Abstractions;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Component;

/// <summary>
/// The talk check (Phase 1e, Task 16) against the simulator's two talk cameras: the real ONVIF client reads each camera's maker, outputs
/// and stream address; the media core's own backchannel probe (DESCRIBE only, its own session, the digest login) asks the stream; and the
/// Dahua-shaped camera's HTTP audio API is read over the network with HTTP digest. The talk camera's other sessions are passed on to the
/// RTSP server, so a DESCRIBE without the backchannel's header gets cam1's description.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class TalkCheckSimulatorTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http = new() { Timeout = Patience };

    public void Dispose() => _http.Dispose();

    /// <summary>The media core's probe as <c>ProbeBackchannel</c> runs it, without the gRPC in between.</summary>
    private static async Task<Wire.BackchannelProbeReply> ProbeAsync(Wire.BackchannelProbeRequest request, CancellationToken cancellation)
    {
        var options = new RtspStreamOptions
        {
            CameraId = "talk-probe",
            Role = StreamRole.Main,
            Address = new Uri(request.Address),
            UserName = request.UserName,
            Password = request.Password,
            ReceiveAudio = false,
        };
        return MediaControl.ReplyOf(await RtspDescribeProbe.ProbeBackchannelAsync(options, TimeProvider.System, NullLogger.Instance, cancellation));
    }

    private static TalkCheck Check() =>
        new(ProbeAsync, _ => new SocketsHttpHandler { UseProxy = false }, TalkProfiles.Builtin(), TimeProvider.System, NullLoggerFactory.Instance);

    /// <summary>What a camera says of itself over ONVIF: its maker, its audio outputs and its main stream's address.</summary>
    private async Task<(TalkTarget Target, int Outputs)> ReadAsync(Uri deviceService, string mainProfile, CancellationToken cancellation)
    {
        var client = new OnvifClient(_http, deviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(cancellation);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        DeviceInformation device = await client.GetDeviceInformationAsync(cancellation);
        Uri media = await client.GetMediaServiceAsync(cancellation);
        Uri main = await client.GetStreamUriAsCameraWroteItAsync(media, mainProfile, cancellation);
        int outputs = (await client.GetAudioOutputsAsync(media, cancellation)).Count;
        return (new TalkTarget(device.Manufacturer, deviceService, CameraSim.User, CameraSim.Password, [main]), outputs);
    }

    [OnvifSimulatorFact]
    public async Task The_simulator_talk_camera_reads_as_backchannel_and_dahua_talk_as_its_audio_api()
    {
        using var patience = new CancellationTokenSource(Patience);
        TalkProfiles profiles = TalkProfiles.Builtin();
        (TalkTarget talk, int talkOutputs) = await ReadAsync(OnvifSim.TalkDeviceService, "main", patience.Token);
        (TalkTarget dahua, int dahuaOutputs) = await ReadAsync(OnvifSim.DahuaTalkDeviceService, "MediaProfile00000", patience.Token);

        TalkFacts? talkFacts = await Check().CheckAsync("talk", talk, patience.Token);
        TalkFacts? dahuaFacts = await Check().CheckAsync("dahua-talk", dahua, patience.Token);

        Assert.Equal((1, 1), (talkOutputs, dahuaOutputs));
        Assert.Equal(TalkFacts.Backchannel("PCMA", 8000), talkFacts);
        Assert.Equal("Talk: supported (ONVIF backchannel)", talkFacts!.Words(profiles));
        Assert.Equal(("Dahua", new TalkFacts(true, TalkHows.Vendor, "dahua", "PCMA", 8000)), (dahua.Manufacturer, dahuaFacts));
        Assert.Equal("Talk: supported (Dahua audio API)", dahuaFacts!.Words(profiles));
    }

    [OnvifSimulatorFact]
    public async Task The_talk_camera_passes_a_session_that_does_not_ask_for_the_backchannel_on_to_cam1s_stream()
    {
        using var patience = new CancellationTokenSource(Patience);
        (TalkTarget talk, _) = await ReadAsync(OnvifSim.TalkDeviceService, "main", patience.Token);

        string sdp = await DescribeAsync(talk.StreamAddresses[0], patience.Token);

        Assert.Contains("H264/90000", sdp, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PCMA/8000", sdp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sendonly", sdp, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The SDP of a plain DESCRIBE (no Require header), logged in with digest after the challenge, on one connection.</summary>
    private static async Task<string> DescribeAsync(Uri address, CancellationToken cancellation)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(address.Host, address.Port, cancellation);
        NetworkStream stream = tcp.GetStream();
        (string head, _) = await ExchangeAsync(stream, $"DESCRIBE {address} RTSP/1.0\r\nCSeq: 1\r\nAccept: application/sdp\r\n\r\n", cancellation);
        Assert.StartsWith("RTSP/1.0 401", head, StringComparison.Ordinal);
        string challenge = head.Split("\r\n").First(line => line.StartsWith("WWW-Authenticate:", StringComparison.OrdinalIgnoreCase));
        string realm = Field(challenge, "realm");
        string nonce = Field(challenge, "nonce");
        string response = Md5($"{Md5($"{CameraSim.User}:{realm}:{CameraSim.Password}")}:{nonce}:{Md5($"DESCRIBE:{address}")}");
        string login = $"Digest username=\"{CameraSim.User}\", realm=\"{realm}\", nonce=\"{nonce}\", uri=\"{address}\", response=\"{response}\"";

        (string answer, string body) = await ExchangeAsync(stream, $"DESCRIBE {address} RTSP/1.0\r\nCSeq: 2\r\nAccept: application/sdp\r\nAuthorization: {login}\r\n\r\n", cancellation);

        Assert.StartsWith("RTSP/1.0 200", answer, StringComparison.Ordinal);
        return body;
    }

    private static async Task<(string Head, string Body)> ExchangeAsync(NetworkStream stream, string request, CancellationToken cancellation)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), cancellation);
        var head = new StringBuilder();
        byte[] one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one, cancellation);
            head.Append((char)one[0]);
        }

        int length = head.ToString().Split("\r\n").Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            .Select(line => int.Parse(line["Content-Length:".Length..].Trim(), CultureInfo.InvariantCulture)).FirstOrDefault();
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellation);
        return (head.ToString(), Encoding.ASCII.GetString(body));
    }

    private static string Field(string header, string name)
    {
        int start = header.IndexOf(name + "=\"", StringComparison.Ordinal) + name.Length + 2;
        return header[start..header.IndexOf('"', start)];
    }

#pragma warning disable CA5351 // RTSP digest is MD5 by its standard; the login is the simulator's fixture.
    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
#pragma warning restore CA5351
}
