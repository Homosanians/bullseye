using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class AudioProbeTests
{
    private const string Host = "192.0.2.10";
    private const string User = "userb-the-installer";
    private const string Password = "Zx81-kettle-drum";

    [Fact]
    public void The_audio_and_talk_read_flags_are_read_and_not_taken_together()
    {
        Assert.True(ProbeOptions.Parse(["--audio", Host]).Audio);
        Assert.True(ProbeOptions.Parse(["--talk-read", Host]).TalkRead);
        Assert.Null(ProbeOptions.Parse(["--audio"]).Problem);
        Assert.NotNull(ProbeOptions.Parse(["--audio", "--talk-read"]).Problem);
    }

    [Fact]
    public void The_sdp_gives_each_audio_payload_its_encoding_clock_channels_and_fmtp_mode()
    {
        const string sdp = "v=0\r\nm=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\n"
            + "m=audio 0 RTP/AVP 97 8\r\na=rtpmap:97 MPEG4-GENERIC/16000/1\r\na=fmtp:97 streamtype=5; profile-level-id=15; mode=AAC-hbr; config=1408\r\n"
            + "m=audio 0 RTP/AVP 98\r\na=rtpmap:98 MP4A-LATM/16000\r\n";

        IReadOnlyList<AudioStreamLine> lines = AudioProbe.ParseSdp("main", sdp);

        Assert.Equal(
            [
                new AudioStreamLine("main", 97, "MPEG4-GENERIC", 16000, 1, "AAC-hbr"),
                new AudioStreamLine("main", 8, "PCMA", 8000, 1, null),
                new AudioStreamLine("main", 98, "MP4A-LATM", 16000, null, null),
            ],
            lines);
    }

    [Fact]
    public void An_encoding_that_is_not_a_plain_token_is_not_printed()
    {
        IReadOnlyList<AudioStreamLine> lines = AudioProbe.ParseSdp("main", $"m=audio 0 RTP/AVP 97\r\na=rtpmap:97 rtsp://{User}:{Password}@{Host}/8000\r\n");

        Assert.Equal("?", Assert.Single(lines).Encoding);
    }

    [Fact]
    public void The_talk_reply_keeps_numeric_fields_only()
    {
        Assert.Equal(["result=1", "table.Count=2"], AudioProbe.ParseTalk($"result=1\r\nhost={Host}\r\ntable.Count=2\r\nname=front door\r\n"));
    }

    [Fact]
    public void The_encoder_configurations_and_options_are_encodings_and_numbers()
    {
        const string configurations = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:t="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><s:Body>
            <t:GetAudioEncoderConfigurationsResponse><t:Configurations token="a"><tt:Name>Front</tt:Name><tt:Encoding>G711</tt:Encoding><tt:Bitrate>64</tt:Bitrate><tt:SampleRate>8</tt:SampleRate></t:Configurations></t:GetAudioEncoderConfigurationsResponse>
            </s:Body></s:Envelope>
            """;
        const string options = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:t="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><s:Body>
            <t:GetAudioEncoderConfigurationOptionsResponse><t:Options><tt:Options><tt:Encoding>AAC</tt:Encoding><tt:BitrateList><tt:Items>32</tt:Items><tt:Items>64</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>8</tt:Items><tt:Items>16</tt:Items></tt:SampleRateList></tt:Options></t:Options></t:GetAudioEncoderConfigurationOptionsResponse>
            </s:Body></s:Envelope>
            """;

        Assert.Equal(["G711 64 kbit/s 8 kHz"], AudioProbe.ParseEncoderConfigurations(configurations));
        Assert.Equal(["AAC: 8,16 kHz, 32,64 kbit/s"], AudioProbe.ParseEncoderOptions(options));
    }

    [Theory]
    [InlineData("--audio")]
    [InlineData("--talk-read")]
    public async Task The_audio_runs_print_no_address_user_name_or_password(string flag)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var seams = new ProbeSeams
        {
            Discover = (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([new DiscoveredDevice(new Uri($"http://{Host}/onvif/device_service"), "Acme", "Dome-4")]),
            AskLogin = () => new ProbeLogin(User, Password),
            OpenCamera = (_, _, _) => new LeakyAudioCamera(),
            WatchStreams = _ => throw new InvalidOperationException("the audio runs watch no stream"),
        };

        int exit = await new ProbeRun(ProbeOptions.Parse([flag, Host]), seams, output, error).RunAsync(CancellationToken.None);

        string all = output.ToString() + error;
        Assert.Equal(0, exit);
        Assert.DoesNotContain(Host, all, StringComparison.Ordinal);
        Assert.DoesNotContain(User, all, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, all, StringComparison.Ordinal);
        Assert.Contains(flag == "--audio" ? "MPEG4-GENERIC/16000/1, mode=AAC-hbr" : "HTTP 200", output.ToString(), StringComparison.Ordinal);
    }

    private sealed class LeakyAudioCamera : ICameraSession
    {
        private const string Leak = $"rtsp://{User}:{Password}@{Host}:554/";

        public Task<DeviceInformation> LogInAsync(CancellationToken cancellation) => Task.FromResult(new DeviceInformation("Acme", "Dome-4", "1.0"));

        public Task<IReadOnlyList<MediaProfile>> GetProfilesAsync(CancellationToken cancellation) => Task.FromResult<IReadOnlyList<MediaProfile>>([]);

        public Task<Uri> GetStreamUriAsync(string profileToken, CancellationToken cancellation) => Task.FromResult(new Uri(Leak));

        public Task<IReadOnlyList<EncoderOptions>> GetEncoderOptionsAsync(string profileToken, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<EncoderOptions>>([]);

        public Task<bool> RequestKeyframeAsync(string profileToken, CancellationToken cancellation) => Task.FromResult(true);

        public Task<AudioReading> ReadAudioAsync(CancellationToken cancellation) => Task.FromResult(new AudioReading(
            1,
            [$"G711 64 kbit/s 8 kHz {Leak}"],
            [],
            1,
            [new AudioStreamLine($"main {Host}", 97, "MPEG4-GENERIC", 16000, 1, "AAC-hbr")],
            [$"stream at {Leak} answered 401"]));

        public Task<TalkReading> ReadTalkAsync(CancellationToken cancellation) => Task.FromResult(new TalkReading(200, ["result=1", $"{User}=1"], $"from {Host}"));

        public void Dispose()
        {
        }
    }
}
