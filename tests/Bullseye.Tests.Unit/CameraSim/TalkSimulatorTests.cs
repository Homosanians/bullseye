using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>
/// The simulator's talk cameras (Phase 1e, Task 16) as a talk test will use them: what reaches the speaker, by the ONVIF backchannel (RTP
/// over the RTSP connection) and by the Dahua-shaped HTTP post, is G.711 A-law decoded, and a 1 kHz tone shows in its Goertzel power.
/// </summary>
public sealed class TalkSimulatorTests
{
    private const double Amplitude = 8000;

    /// <summary>A second of a 1 kHz tone (or of silence) in G.711 A-law.</summary>
    private static byte[] Tone(bool silent = false) =>
        [.. Enumerable.Range(0, SimulatedSpeaker.SampleRate).Select(i => SimulatedSpeaker.LinearToALaw(silent ? (short)0 : (short)(Amplitude * Math.Sin(2 * Math.PI * 1000 * i / SimulatedSpeaker.SampleRate))))];

    [Fact]
    public void G711_a_law_comes_back_as_it_went_within_its_step()
    {
        foreach (short sample in (short[])[0, 7, -7, 100, -100, 1000, -1000, 8000, -8000, 32000, -32000])
        {
            short back = SimulatedSpeaker.ALawToLinear(SimulatedSpeaker.LinearToALaw(sample));
            Assert.True(Math.Abs(back - sample) <= Math.Max(16, Math.Abs(sample) / 16), $"{sample} came back as {back}");
        }
    }

    [Fact]
    public async Task A_tone_posted_to_the_dahua_talk_api_reaches_its_speaker_and_silence_does_not_look_like_one()
    {
        var api = new HttpTalkResponder(SimulatedCamera.DahuaTalk);
        using var http = new HttpClient(new TalkApiHandler(api));
        var talk = new Uri("http://192.0.2.31/cgi-bin/audio.cgi?action=postAudio&httptype=singlepart&channel=1");

        using HttpResponseMessage silence = await http.PostAsync(talk, new ByteArrayContent(Tone(silent: true)));
        double quiet = api.Speaker.Read().Power1k;
        using HttpResponseMessage tone = await http.PostAsync(talk, new ByteArrayContent(Tone()));
        SpeakerReading heard = api.Speaker.Read();

        Assert.True(silence.IsSuccessStatusCode && tone.IsSuccessStatusCode);
        Assert.Equal(16000L, heard.Samples);
        Assert.True(quiet < 1000, $"silence has a 1 kHz power of {quiet}");
        Assert.InRange(heard.Power1k, 0.8 * Amplitude * Amplitude / 2, 1.2 * Amplitude * Amplitude / 2);
    }

    [Fact]
    public async Task A_tone_sent_on_the_backchannel_reaches_the_talk_cameras_speaker()
    {
        await using var camera = new BackchannelResponder("viewer", "sim-password", "127.0.0.1", 9);
        camera.Start(IPAddress.Loopback, 0);
        var address = new Uri($"rtsp://127.0.0.1:{camera.Port}/cam1/main");
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, camera.Port);
        NetworkStream stream = tcp.GetStream();
        string require = $"Require: {BackchannelResponder.BackchannelRequire}\r\n";

        string described = await SendAsync(stream, "DESCRIBE", address.ToString(), 1, require);
        string set = await SendAsync(stream, "SETUP", address + "/trackID=1", 2, "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n" + require);
        string played = await SendAsync(stream, "PLAY", address.ToString(), 3, "Session: backchannel\r\n" + require);
        byte[] tone = Tone();
        for (int packet = 0; packet < 50; packet++)
        {
            await stream.WriteAsync(Interleaved(packet, tone.AsSpan(packet * 160, 160)));
        }

        Assert.Contains("a=sendonly", described, StringComparison.Ordinal);
        Assert.StartsWith("RTSP/1.0 200", set, StringComparison.Ordinal);
        Assert.StartsWith("RTSP/1.0 200", played, StringComparison.Ordinal);
        Assert.True(SpinWait.SpinUntil(() => camera.Speaker.Read().Samples == 8000, TimeSpan.FromSeconds(10)), "the tone did not arrive");
        Assert.InRange(camera.Speaker.Read().Power1k, 0.8 * Amplitude * Amplitude / 2, 1.2 * Amplitude * Amplitude / 2);
    }

    /// <summary>One request with the digest login after the challenge; the answer, body included.</summary>
    private static async Task<string> SendAsync(NetworkStream stream, string method, string uri, int cseq, string headers)
    {
        string login = TalkApiHandler.Digest(method, uri, "viewer", "sim-password");
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} {uri} RTSP/1.0\r\nCSeq: {cseq}\r\nAuthorization: {login}\r\n{headers}\r\n"));
        var head = new StringBuilder();
        byte[] one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
        {
            await stream.ReadExactlyAsync(one);
            head.Append((char)one[0]);
        }

        int length = head.ToString().Split("\r\n").Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            .Select(line => int.Parse(line["Content-Length:".Length..].Trim(), CultureInfo.InvariantCulture)).FirstOrDefault();
        byte[] body = new byte[length];
        await stream.ReadExactlyAsync(body);
        return head + Encoding.ASCII.GetString(body);
    }

    /// <summary>One RTP packet of PCMA (payload type 8) on interleaved channel 0.</summary>
    private static byte[] Interleaved(int sequence, ReadOnlySpan<byte> payload)
    {
        byte[] frame = new byte[4 + 12 + payload.Length];
        frame[0] = (byte)'$';
        frame[2] = (byte)((12 + payload.Length) >> 8);
        frame[3] = (byte)(12 + payload.Length);
        frame[4] = 0x80;
        frame[5] = 8;
        frame[6] = (byte)(sequence >> 8);
        frame[7] = (byte)sequence;
        payload.CopyTo(frame.AsSpan(16));
        return frame;
    }
}
