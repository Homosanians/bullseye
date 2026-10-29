using System.Xml.Linq;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>Reading and setting a camera's audio encoder: replies shaped like cameras' (with made-up values) on both media services, and the simulated camera.</summary>
public class AudioConfigTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 8, 0, 0, TimeSpan.Zero);
    private static readonly Uri Device = new("http://192.0.2.10:8581/onvif/device_service");
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Media1Options =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope" xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><SOAP-ENV:Body>
        <trt:GetAudioEncoderConfigurationOptionsResponse><trt:Options>
          <tt:Options><tt:Encoding>G711</tt:Encoding><tt:BitrateList><tt:Items>64</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>8</tt:Items></tt:SampleRateList></tt:Options>
          <tt:Options><tt:Encoding>G726</tt:Encoding><tt:BitrateList><tt:Items>16</tt:Items><tt:Items>32</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>8</tt:Items></tt:SampleRateList></tt:Options>
          <tt:Options><tt:Encoding>AAC</tt:Encoding><tt:BitrateList><tt:Items>32 64 128</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>16000</tt:Items><tt:Items>48000</tt:Items></tt:SampleRateList></tt:Options>
          <tt:Options><tt:Encoding>G729</tt:Encoding><tt:BitrateList><tt:Items>8</tt:Items></tt:BitrateList></tt:Options>
        </trt:Options></trt:GetAudioEncoderConfigurationOptionsResponse></SOAP-ENV:Body></SOAP-ENV:Envelope>
        """;

    private const string Media2Options =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:tr2="http://www.onvif.org/ver20/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><env:Body>
        <tr2:GetAudioEncoderConfigurationOptionsResponse>
          <tr2:Options><tt:Encoding>PCMU</tt:Encoding><tt:BitrateList><tt:Items>64</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>8</tt:Items></tt:SampleRateList></tr2:Options>
          <tr2:Options><tt:Encoding>MP4A-LATM</tt:Encoding><tt:BitrateList><tt:Items>32</tt:Items><tt:Items>64</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>16</tt:Items><tt:Items>32</tt:Items></tt:SampleRateList></tr2:Options>
          <tr2:Options><tt:Encoding>mpeg4-generic</tt:Encoding><tt:BitrateList><tt:Items>128</tt:Items></tt:BitrateList><tt:SampleRateList><tt:Items>48</tt:Items></tt:SampleRateList></tr2:Options>
        </tr2:GetAudioEncoderConfigurationOptionsResponse></env:Body></env:Envelope>
        """;

    private const string Media2Configuration =
        """
        <tr2:Configurations xmlns:tr2="http://www.onvif.org/ver20/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema" token="AudioEncoderToken_1">
          <tt:Name>AudioEncoder_1</tt:Name><tt:UseCount>2</tt:UseCount><tt:Encoding>MP4A-LATM</tt:Encoding>
          <tt:Multicast><tt:Address><tt:Type>IPv4</tt:Type><tt:IPv4Address>0.0.0.0</tt:IPv4Address></tt:Address><tt:Port>0</tt:Port><tt:TTL>0</tt:TTL><tt:AutoStart>false</tt:AutoStart></tt:Multicast>
          <tt:Bitrate>64</tt:Bitrate><tt:SampleRate>16</tt:SampleRate>
        </tr2:Configurations>
        """;

    private const string Media1Sources =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope" xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><SOAP-ENV:Body>
        <trt:GetAudioSourcesResponse><trt:AudioSources token="AudioSource_1"><tt:Channels>1</tt:Channels></trt:AudioSources></trt:GetAudioSourcesResponse>
        </SOAP-ENV:Body></SOAP-ENV:Envelope>
        """;

    private const string NoSources =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope" xmlns:trt="http://www.onvif.org/ver10/media/wsdl"><SOAP-ENV:Body>
        <trt:GetAudioSourcesResponse/>
        </SOAP-ENV:Body></SOAP-ENV:Envelope>
        """;

    private readonly ManualTimeProvider _time = new(Now);

    private async Task<(AudioConfig Config, OnvifResponder Responder)> ConfigFor(SimulatedCamera camera)
    {
        var responder = new OnvifResponder(camera, _time);
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        await client.SyncClockAsync(None);
        client.SetCredentials("viewer", "sim-password");
        Uri? first = await client.FindMediaServiceAsync(None);
        Uri? second = await client.GetMedia2ServiceAsync(None);
        return (new AudioConfig(client, first ?? second ?? Device, second), responder);
    }

    [Fact]
    public void Media1_options_list_the_known_encodings_with_their_rates_in_khz_and_kbps()
    {
        AudioEncoderOptions offered = AudioXml.ParseOptions(Media1Options).Options;

        Assert.Equal(["G711", "G726", "AAC"], offered.Encodings.Select(option => option.Encoding));
        Assert.Equal([16, 48], offered.For("AAC")!.SampleRatesKhz);
        Assert.Equal([32, 64, 128], offered.For("AAC")!.BitratesKbps);
        Assert.Equal([16, 32], offered.For("G726")!.BitratesKbps);
    }

    [Fact]
    public void Media2_mp4a_latm_is_read_as_aac()
    {
        (AudioEncoderOptions offered, IReadOnlyDictionary<string, string> raw) = AudioXml.ParseOptions(Media2Options);

        Assert.Equal(["G711", "AAC"], offered.Encodings.Select(option => option.Encoding));
        Assert.Equal("MP4A-LATM", raw["AAC"]);
        Assert.Equal("PCMU", raw["G711"]);
        Assert.Equal([16, 32], offered.For("aac")!.SampleRatesKhz);
        Assert.Equal(new AudioEncoderSettings("AAC", 16, 64), AudioXml.Read(XElement.Parse(Media2Configuration)));
        Assert.Equal("AAC", AudioXml.Name("mpeg4-generic"));
        Assert.Equal("G726", AudioXml.Name("G726-32"));
        Assert.Null(AudioXml.Name("G729"));
    }

    [Fact]
    public void A_patch_sets_the_camera_s_own_name_and_keeps_the_unit_it_wrote()
    {
        XElement written = XElement.Parse(Media2Configuration.Replace("<tt:SampleRate>16</tt:SampleRate>", "<tt:SampleRate>16000</tt:SampleRate>", StringComparison.Ordinal));

        XElement patched = AudioXml.Patch(written, new AudioEncoderSettings("G711", 8, 64), "PCMU");

        Assert.Equal("PCMU", patched.Elements().Single(element => element.Name.LocalName == "Encoding").Value);
        Assert.Equal("8000", patched.Elements().Single(element => element.Name.LocalName == "SampleRate").Value);
        Assert.Equal(new AudioEncoderSettings("G711", 8, 64), AudioXml.Read(patched));
        Assert.Equal("AudioEncoderToken_1", patched.Attribute("token")?.Value);
    }

    [Fact]
    public void A_g711_write_keeps_the_law_the_camera_uses_and_a_switch_to_g711_takes_the_first_offered()
    {
        IReadOnlyDictionary<string, string> offered = AudioXml.ParseOptions(Media2Options).Raw;
        XElement alaw = XElement.Parse(Media2Configuration.Replace("MP4A-LATM", "PCMA", StringComparison.Ordinal));
        XElement aac = XElement.Parse(Media2Configuration);

        Assert.Equal("PCMU", offered["G711"]);
        Assert.Equal("PCMA", AudioXml.RawEncoding(alaw, "G711", offered));
        Assert.Equal("PCMU", AudioXml.RawEncoding(aac, "G711", offered));
        Assert.Equal("MP4A-LATM", AudioXml.RawEncoding(alaw, "AAC", offered));
        Assert.Null(AudioXml.RawEncoding(alaw, null, offered));
        Assert.Equal("PCMA", AudioXml.Patch(alaw, new AudioEncoderSettings("G711", 8, 64), AudioXml.RawEncoding(alaw, "G711", offered)).Elements().Single(element => element.Name.LocalName == "Encoding").Value);
    }

    [Fact]
    public void A_new_encoding_takes_its_first_rate_where_the_old_one_is_not_offered_and_a_named_rate_off_the_list_is_an_error()
    {
        AudioEncoderOptions offered = AudioXml.ParseOptions(Media2Options).Options;
        var g711 = new AudioEncoderSettings("G711", 8, 64);

        (AudioEncoderSettings? whole, _) = AudioXml.Complete(new AudioEncoderSettings("AAC", null, null), g711, offered);
        (AudioEncoderSettings? kept, _) = AudioXml.Complete(new AudioEncoderSettings("AAC", 32, 64), g711, offered);
        (AudioEncoderSettings? refused, IReadOnlyList<EncoderFieldError> errors) = AudioXml.Complete(new AudioEncoderSettings("AAC", 44, null), g711, offered);
        (_, IReadOnlyList<EncoderFieldError> notOffered) = AudioXml.Complete(new AudioEncoderSettings("OPUS", null, null), g711, offered);

        Assert.Equal(new AudioEncoderSettings("AAC", 16, 32), whole);
        Assert.Equal(new AudioEncoderSettings("AAC", 32, 64), kept);
        Assert.Null(refused);
        Assert.Equal("sampleRateKhz", Assert.Single(errors).Field);
        Assert.Equal("encoding", Assert.Single(notOffered).Field);
    }

    [Fact]
    public void A_camera_with_no_audio_source_reads_as_none()
    {
        Assert.Empty(AudioXml.ParseSources(NoSources));
        Assert.Equal(new AudioSourceInfo("AudioSource_1", 1), Assert.Single(AudioXml.ParseSources(Media1Sources)));
    }

    [Fact]
    public async Task A_simulated_camera_with_no_audio_source_lists_none_and_offers_nothing()
    {
        (AudioConfig config, _) = await ConfigFor(SimulatedCamera.Mute);

        Assert.Empty(await config.GetSourcesAsync(None));
        Assert.Null(await config.GetCurrentAsync("main", None));
        Assert.Empty((await config.GetOptionsAsync("main", None)).Encodings);
    }

    [Fact]
    public async Task A_profile_without_an_audio_encoder_reads_as_off_with_turn_on_offered()
    {
        (AudioConfig config, OnvifResponder responder) = await ConfigFor(SimulatedCamera.Cam1);

        Assert.Single(await config.GetSourcesAsync(None));
        Assert.Null(await config.GetCurrentAsync("sub", None));
        Assert.True(await config.CanTurnOnAsync("sub", None));

        Assert.True(await config.TurnOnAsync("sub", None));

        Assert.Equal(new AudioEncoderSettings("G711", 8, 64), await config.GetCurrentAsync("sub", None));
        responder.AudioOf("sub", out bool attached);
        Assert.True(attached);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_switch_to_aac_is_read_back_and_a_refusal_is_reported(bool media2)
    {
        SimulatedCamera camera = media2 ? SimulatedCamera.Cam1 : SimulatedCamera.Cam1 with { HasSecondMediaService = false };
        (AudioConfig config, OnvifResponder responder) = await ConfigFor(camera);
        Assert.Equal(new AudioEncoderSettings("G711", 8, 64), await config.GetCurrentAsync("main", None));

        AudioEncoderSettings? after = await config.ApplyAsync("main", new AudioEncoderSettings("AAC", 16, 32), None);
        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => config.ApplyAsync("main", new AudioEncoderSettings("AAC", 48, 32), None));

        Assert.Equal(new AudioEncoderSettings("AAC", 16, 32), after);
        Assert.Equal(new SimulatedAudioSetting("AAC", 16, 32), responder.AudioOf("main", out _));
        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.Equal(after, await config.GetCurrentAsync("main", None));
        Assert.Empty(AudioXml.Differences(new AudioEncoderSettings("AAC", 16, 32), after!));
    }

    [Fact]
    public async Task A_g726_only_camera_offers_no_aac()
    {
        (AudioConfig config, _) = await ConfigFor(SimulatedCamera.Porch);

        AudioEncoderOptions offered = await config.GetOptionsAsync("main", None);

        Assert.Equal(["G726"], offered.Encodings.Select(option => option.Encoding));
        Assert.Equal(new AudioEncoderSettings("G726", 8, 32), await config.GetCurrentAsync("main", None));
    }
}
