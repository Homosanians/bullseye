using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Onvif;

/// <summary>Reading and setting a camera's video encoder: replies shaped like cameras' (with made-up values), and the simulated camera.</summary>
public class StreamConfigTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 8, 0, 0, TimeSpan.Zero);
    private static readonly Uri Device = new("http://192.0.2.10:8581/onvif/device_service");
    private static readonly CancellationToken None = CancellationToken.None;

    private const string Media2Reply =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:tr2="http://www.onvif.org/ver20/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><env:Body>
        <tr2:GetVideoEncoderConfigurationOptionsResponse>
          <tr2:Options GovLengthRange="1 150" FrameRatesSupported="30 25 20 15 10 5" ProfilesSupported="Baseline Main High" ConstantBitRateSupported="true">
            <tt:Encoding>H264</tt:Encoding>
            <tt:QualityRange><tt:Min>1</tt:Min><tt:Max>6</tt:Max></tt:QualityRange>
            <tt:ResolutionsAvailable><tt:Width>2560</tt:Width><tt:Height>1440</tt:Height></tt:ResolutionsAvailable>
            <tt:ResolutionsAvailable><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:ResolutionsAvailable>
            <tt:ResolutionsAvailable><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:ResolutionsAvailable>
            <tt:BitrateRange><tt:Min>64</tt:Min><tt:Max>16384</tt:Max></tt:BitrateRange>
          </tr2:Options>
          <tr2:Options GovLengthRange="1 300" FrameRatesSupported="25 15" ProfilesSupported="Main">
            <tt:Encoding>H265</tt:Encoding>
            <tt:ResolutionsAvailable><tt:Width>2560</tt:Width><tt:Height>1440</tt:Height></tt:ResolutionsAvailable>
            <tt:BitrateRange><tt:Min>32</tt:Min><tt:Max>8192</tt:Max></tt:BitrateRange>
          </tr2:Options>
          <tr2:Options><tt:Encoding>JPEG</tt:Encoding><tt:ResolutionsAvailable><tt:Width>640</tt:Width><tt:Height>480</tt:Height></tt:ResolutionsAvailable></tr2:Options>
        </tr2:GetVideoEncoderConfigurationOptionsResponse></env:Body></env:Envelope>
        """;

    private const string Media1Reply =
        """
        <?xml version="1.0" encoding="utf-8"?>
        <SOAP-ENV:Envelope xmlns:SOAP-ENV="http://www.w3.org/2003/05/soap-envelope" xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema"><SOAP-ENV:Body>
        <trt:GetVideoEncoderConfigurationOptionsResponse><trt:Options>
          <tt:QualityRange><tt:Min>0</tt:Min><tt:Max>5</tt:Max></tt:QualityRange>
          <tt:JPEG><tt:ResolutionsAvailable><tt:Width>640</tt:Width><tt:Height>480</tt:Height></tt:ResolutionsAvailable><tt:FrameRateRange><tt:Min>1</tt:Min><tt:Max>5</tt:Max></tt:FrameRateRange></tt:JPEG>
          <tt:H264>
            <tt:ResolutionsAvailable><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:ResolutionsAvailable>
            <tt:ResolutionsAvailable><tt:Width>1280</tt:Width><tt:Height>720</tt:Height></tt:ResolutionsAvailable>
            <tt:GovLengthRange><tt:Min>1</tt:Min><tt:Max>200</tt:Max></tt:GovLengthRange>
            <tt:FrameRateRange><tt:Min>1</tt:Min><tt:Max>25</tt:Max></tt:FrameRateRange>
            <tt:EncodingIntervalRange><tt:Min>1</tt:Min><tt:Max>1</tt:Max></tt:EncodingIntervalRange>
            <tt:H264ProfilesSupported>Baseline</tt:H264ProfilesSupported>
            <tt:H264ProfilesSupported>Main</tt:H264ProfilesSupported>
          </tt:H264>
          <tt:Extension><tt:H264><tt:BitrateRange><tt:Min>128</tt:Min><tt:Max>12000</tt:Max></tt:BitrateRange></tt:H264></tt:Extension>
        </trt:Options></trt:GetVideoEncoderConfigurationOptionsResponse></SOAP-ENV:Body></SOAP-ENV:Envelope>
        """;

    private readonly ManualTimeProvider _time = new(Now);

    private async Task<(StreamConfig Config, OnvifResponder Responder)> ConfigFor(SimulatedCamera camera)
    {
        var responder = new OnvifResponder(camera, _time);
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(new SimulatedCameraHandler(responder)), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        await client.SyncClockAsync(None);
        client.SetCredentials("viewer", "sim-password");
        Uri? first = await client.FindMediaServiceAsync(None);
        Uri? second = await client.GetMedia2ServiceAsync(None);
        return (new StreamConfig(client, first ?? second ?? Device, second), responder);
    }

    [Fact]
    public void Options_of_the_second_media_service_list_each_codec_with_its_rates_resolutions_and_modes()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);

        Assert.Equal(["H264", "H265"], offered.Codecs.Select(codec => codec.Encoding));
        CodecCapability h264 = offered.For("h264")!;
        Assert.Equal([new Resolution(2560, 1440), new Resolution(1920, 1080)], h264.Resolutions);
        Assert.Equal([5d, 10, 15, 20, 25, 30], h264.FrameRates);
        Assert.Equal((new IntRange(1, 150), new IntRange(64, 16384), new DecimalRange(1, 6)), (h264.GovLengthRange, h264.BitrateRangeKbps, h264.QualityRange));
        Assert.Equal(["Baseline", "Main", "High"], h264.Profiles);
        Assert.Equal([RateControlMode.Vbr, RateControlMode.Cbr], h264.RateControls);
        CodecCapability h265 = offered.For("H265")!;
        Assert.Equal([RateControlMode.Vbr], h265.RateControls);
        Assert.Equal(new IntRange(1, 300), h265.GovLengthRange);
        Assert.Null(h265.QualityRange);
        Assert.True(offered.Media2);
    }

    [Fact]
    public void Options_of_the_first_media_service_give_h264_only_with_ranges_and_the_bitrate_from_the_extension()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media1Reply, media2: false);

        CodecCapability only = Assert.Single(offered.Codecs);
        Assert.Equal("H264", only.Encoding);
        Assert.Equal([new Resolution(1920, 1080), new Resolution(1280, 720)], only.Resolutions);
        Assert.Empty(only.FrameRates);
        Assert.Equal((new DecimalRange(1, 25), new IntRange(1, 200), new IntRange(128, 12000), new DecimalRange(0, 5)), (only.FrameRateRange, only.GovLengthRange, only.BitrateRangeKbps, only.QualityRange));
        Assert.Equal(["Baseline", "Main"], only.Profiles);
        Assert.Empty(only.RateControls);
        Assert.True(only.TakesFrameRate(12.5));
        Assert.False(only.TakesFrameRate(30));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<a><Options><Encoding>JPEG</Encoding></Options></a>")]
    public void Options_that_hold_no_h264_or_h265_are_empty(string reply)
    {
        Assert.Empty(EncoderXml.ParseCapabilities(reply, media2: true).Codecs);
    }

    [Fact]
    public void A_request_is_judged_against_the_codec_it_would_have()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);
        var current = new EncoderSettings("H264", 1920, 1080, 25, 50, 4096, RateControlMode.Vbr, 3, "Main");

        Assert.Empty(EncoderXml.Validate(new EncoderSettings(FrameRate: 15, GovLength: 25, BitrateKbps: 2000, RateControl: RateControlMode.Cbr), current, offered));
        string[] fields = [.. EncoderXml.Validate(new EncoderSettings("H264", 800, 600, 24, 999, 10, null, 9, "Extended"), current, offered).Select(error => error.Field)];
        Assert.Equal(["width", "frameRate", "govLength", "bitrateKbps", "quality", "profile"], fields);
    }

    [Fact]
    public void A_codec_the_camera_does_not_offer_is_refused_and_the_other_checks_use_the_codecs_own_offer()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);
        var current = new EncoderSettings("H264", 1920, 1080, 25, 50, 4096, RateControlMode.Vbr, 3, "Main");

        Assert.Equal("encoding", Assert.Single(EncoderXml.Validate(new EncoderSettings("MPEG4"), current, offered)).Field);

        // 1920x1080 is on offer for H.264 only; 30 fps is not on offer for H.265; CBR is not either.
        string[] fields = [.. EncoderXml.Validate(new EncoderSettings("H265", 1920, 1080, 30, RateControl: RateControlMode.Cbr), current, offered).Select(error => error.Field)];
        Assert.Equal(["width", "frameRate", "rateControl"], fields);
    }

    [Fact]
    public void A_change_of_codec_judges_the_members_kept_against_the_new_codecs_offer()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);
        var current = new EncoderSettings("H264", 1920, 1080, 25, 50, 4096, RateControlMode.Cbr, 3, "High");

        // H.265 here offers 2560x1440 only, no constant bitrate and the Main profile only: what is kept from H.264 does not carry over.
        string[] fields = [.. EncoderXml.Validate(new EncoderSettings("H265"), current, offered).Select(error => error.Field)];

        Assert.Equal(["width", "rateControl", "profile"], fields);
    }

    [Fact]
    public void A_change_of_codec_that_names_the_members_it_changes_is_judged_by_those()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);
        var current = new EncoderSettings("H264", 1920, 1080, 25, 50, 4096, RateControlMode.Cbr, 3, "High");

        var change = new EncoderSettings("H265", 2560, 1440, RateControl: RateControlMode.Vbr, Profile: "Main");

        Assert.Empty(EncoderXml.Validate(change, current, offered));
    }

    [Fact]
    public void A_change_that_keeps_the_codec_does_not_judge_what_it_does_not_touch()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);
        var current = new EncoderSettings("H264", 1920, 1080, 25, 50, 99999, RateControlMode.Cbr, 3, "Extended");

        Assert.Empty(EncoderXml.Validate(new EncoderSettings(FrameRate: 15), current, offered));
    }

    [Fact]
    public async Task A_set_that_went_through_and_could_not_be_read_back_answers_null()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam2, _time);
        var inner = new SimulatedCameraHandler(responder);
        bool set = false;
        var handler = new HookedHandler(inner, async (body, _) =>
        {
            if (set)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
            }

            set = body.Contains("SetVideoEncoderConfiguration", StringComparison.Ordinal);
            return null;
        });
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(handler), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        await client.SyncClockAsync(None);
        client.SetCredentials("viewer", "sim-password");
        var config = new StreamConfig(client, (await client.FindMediaServiceAsync(None))!, await client.GetMedia2ServiceAsync(None));
        await config.GetOptionsAsync("main", None);

        EncoderSettings? after = await config.ApplyAsync("main", new EncoderSettings(BitrateKbps: 1000), None);

        Assert.Null(after);
        Assert.True(set);
    }

    [Fact]
    public void A_resolution_needs_both_sides()
    {
        EncoderCapabilities offered = EncoderXml.ParseCapabilities(Media2Reply, media2: true);

        Assert.Equal("width", Assert.Single(EncoderXml.Validate(new EncoderSettings(Width: 1920), new EncoderSettings("H264"), offered)).Field);
    }

    [Fact]
    public void A_restart_is_needed_for_codec_resolution_frame_rate_or_keyframe_interval_and_for_nothing_else()
    {
        var before = new EncoderSettings("H264", 1920, 1080, 25, 50, 4096, RateControlMode.Vbr, 3, "Main");

        Assert.False(EncoderXml.NeedsRestart(before, before with { BitrateKbps = 8000, RateControl = RateControlMode.Cbr, Quality = 5, Profile = "High" }));
        Assert.False(EncoderXml.NeedsRestart(before, before with { FrameRate = 25.004 }));
        Assert.True(EncoderXml.NeedsRestart(before, before with { Encoding = "H265" }));
        Assert.True(EncoderXml.NeedsRestart(before, before with { Width = 1280, Height = 720 }));
        Assert.True(EncoderXml.NeedsRestart(before, before with { FrameRate = 15 }));
        Assert.True(EncoderXml.NeedsRestart(before, before with { GovLength = 25 }));
    }

    [Fact]
    public async Task A_second_media_service_camera_is_set_and_read_back_with_every_member()
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Cam2);
        EncoderCapabilities offered = await config.GetOptionsAsync("main", None);
        EncoderSettings before = await config.GetCurrentAsync("main", None);

        EncoderSettings after = (await config.ApplyAsync("main", new EncoderSettings("H264", 640, 360, 12, 20, 1500, RateControlMode.Cbr, 4, "Main"), None))!;

        Assert.True(offered.Media2);
        Assert.Equal(new EncoderSettings("H265", 1280, 720, 25, 30, 2048, RateControlMode.Vbr, 3, "Main"), before);
        Assert.Equal(new EncoderSettings("H264", 640, 360, 12, 20, 1500, RateControlMode.Cbr, 4, "Main"), after);
        Assert.Equal(after, await config.GetCurrentAsync("main", None));
        Assert.Equal(before, await (await ConfigFor(SimulatedCamera.Cam2)).Config.GetCurrentAsync("main", None));
    }

    [Fact]
    public async Task A_first_media_service_camera_is_set_through_its_profile_and_has_no_rate_control_to_offer()
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Open);
        EncoderCapabilities offered = await config.GetOptionsAsync("sub", None);

        EncoderSettings after = (await config.ApplyAsync("sub", new EncoderSettings(FrameRate: 10, GovLength: 40, BitrateKbps: 900), None))!;

        Assert.False(offered.Media2);
        Assert.Empty(offered.Codecs[0].RateControls);
        Assert.Equal(new EncoderSettings("H264", 640, 360, 10, 40, 900, null, 3, "Main"), after);
    }

    [Fact]
    public async Task A_camera_that_clamps_shows_the_difference_between_what_was_asked_and_what_it_holds()
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Clamp);
        var wanted = new EncoderSettings(FrameRate: 25, BitrateKbps: 3000);

        EncoderSettings after = (await config.ApplyAsync("main", wanted, None))!;

        Assert.Equal(15, after.FrameRate);
        EncoderDifference difference = Assert.Single(EncoderXml.Differences(wanted, after));
        Assert.Equal(new EncoderDifference("frameRate", "25", "15"), difference);
    }

    [Fact]
    public async Task A_resolution_the_camera_lists_and_refuses_is_a_fault_and_changes_nothing()
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Picky);
        EncoderCapabilities offered = await config.GetOptionsAsync("main", None);
        EncoderSettings before = await config.GetCurrentAsync("main", None);

        OnvifException refused = await Assert.ThrowsAsync<OnvifException>(() => config.ApplyAsync("main", new EncoderSettings(Width: 2560, Height: 1440, FrameRate: 20), None));

        Assert.Contains(new Resolution(2560, 1440), offered.Codecs[0].Resolutions);
        Assert.Equal(OnvifFailure.Fault, refused.Failure);
        Assert.DoesNotContain("2560", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, await config.GetCurrentAsync("main", None));
    }

    [Fact]
    public async Task A_camera_that_lists_every_encoder_configuration_gives_the_sub_stream_its_own_values()
    {
        SimulatedCamera camera = SimulatedCamera.Cam2 with { ListsEveryEncoderConfiguration = true };
        (StreamConfig config, _) = await ConfigFor(camera);

        EncoderSettings sub = await config.GetCurrentAsync("sub", None);
        EncoderSettings main = await config.GetCurrentAsync("main", None);

        Assert.Equal((640, 360), (sub.Width, sub.Height));
        Assert.Equal((1280, 720), (main.Width, main.Height));
    }

    [Fact]
    public async Task Setting_the_sub_stream_of_a_camera_that_lists_every_configuration_leaves_the_main_stream_alone()
    {
        SimulatedCamera camera = SimulatedCamera.Cam2 with { ListsEveryEncoderConfiguration = true };
        (StreamConfig config, _) = await ConfigFor(camera);
        EncoderSettings mainBefore = await config.GetCurrentAsync("main", None);

        EncoderSettings after = (await config.ApplyAsync("sub", new EncoderSettings(FrameRate: 10), None))!;

        Assert.Equal((640, 360, 10), (after.Width, after.Height, after.FrameRate));
        Assert.Equal(mainBefore, await config.GetCurrentAsync("main", None));
    }

    [Fact]
    public async Task A_camera_that_lists_only_its_first_configuration_gives_the_sub_stream_none_and_changes_nothing()
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Cam2 with { ListsOnlyFirstEncoderConfiguration = true });

        await Assert.ThrowsAsync<OnvifException>(() => config.GetCurrentAsync("sub", None));
        await Assert.ThrowsAsync<OnvifException>(() => config.ApplyAsync("sub", new EncoderSettings(FrameRate: 10), None));
        Assert.Equal(1280, (await config.GetCurrentAsync("main", None)).Width);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task A_profile_that_names_no_encoder_or_whose_profile_list_is_refused_is_not_read(bool namesNone, bool refuses)
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Cam2 with { Media2ProfilesNameNoEncoder = namesNone, RefusesMedia2Profiles = refuses });

        OnvifException error = await Assert.ThrowsAsync<OnvifException>(() => config.GetCurrentAsync("sub", None));

        Assert.NotNull(error);
    }

    [Fact]
    public async Task A_set_is_not_sent_when_the_profile_says_the_configuration_is_not_its_own()
    {
        var responder = new OnvifResponder(SimulatedCamera.Cam2, _time);
        int profileLists = 0;
        bool set = false;
        var handler = new HookedHandler(new SimulatedCameraHandler(responder), (body, _) =>
        {
            set |= body.Contains("SetVideoEncoderConfiguration", StringComparison.Ordinal);

            // The first list (the read's) is true; the check before the set is told another token.
            if (body.Contains("<Type>VideoEncoder</Type>", StringComparison.Ordinal) && ++profileLists == 2)
            {
                return Task.FromResult<HttpResponseMessage?>(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:tr2="http://www.onvif.org/ver20/media/wsdl"><s:Body><tr2:GetProfilesResponse><tr2:Profiles token="sub"><tr2:Configurations><tr2:VideoEncoder token="enc_other"/></tr2:Configurations></tr2:Profiles></tr2:GetProfilesResponse></s:Body></s:Envelope>""",
                        System.Text.Encoding.UTF8,
                        "application/soap+xml"),
                });
            }

            return Task.FromResult<HttpResponseMessage?>(null);
        });
#pragma warning disable CA2000 // The client lives as long as the test.
        var client = new OnvifClient(new HttpClient(handler), Device, _time, NullLogger<OnvifClient>.Instance);
#pragma warning restore CA2000
        await client.SyncClockAsync(None);
        client.SetCredentials("viewer", "sim-password");
        var config = new StreamConfig(client, (await client.FindMediaServiceAsync(None))!, await client.GetMedia2ServiceAsync(None));
        await config.GetOptionsAsync("sub", None);

        await Assert.ThrowsAsync<OnvifException>(() => config.ApplyAsync("sub", new EncoderSettings(FrameRate: 10), None));

        Assert.False(set);
    }

    [Fact]
    public async Task An_encoder_configuration_used_by_more_than_one_profile_is_said_to_be_shared()
    {
        Assert.True(await (await ConfigFor(SimulatedCamera.Cam2 with { SharedEncoderConfiguration = true })).Config.IsSharedAsync("sub", None));
        Assert.True(await (await ConfigFor(SimulatedCamera.Open with { SharedEncoderConfiguration = true })).Config.IsSharedAsync("sub", None));
        Assert.False(await (await ConfigFor(SimulatedCamera.Cam2)).Config.IsSharedAsync("sub", None));
    }

    [Fact]
    public async Task A_camera_whose_options_list_no_resolution_offers_none_and_still_reports_the_one_it_holds()
    {
        (StreamConfig config, _) = await ConfigFor(SimulatedCamera.Cam2 with { OffersNoResolutions = true });

        EncoderCapabilities offered = await config.GetOptionsAsync("sub", None);
        EncoderSettings current = await config.GetCurrentAsync("sub", None);

        Assert.All(offered.Codecs, codec => Assert.Empty(codec.Resolutions));
        Assert.Equal((640, 360), (current.Width, current.Height));
    }

    [Fact]
    public void A_request_is_worded_from_its_own_values_and_never_from_a_cameras_words()
    {
        Assert.Equal("2560×1440 at 25 fps for H.265", EncoderWords.Describe(new EncoderSettings("H265", 2560, 1440, 25)));
        Assert.Equal("12.5 fps", EncoderWords.Describe(new EncoderSettings(FrameRate: 12.5)));
        Assert.Equal("these settings", EncoderWords.Describe(new EncoderSettings(BitrateKbps: 100)));
        Assert.Equal("another codec", EncoderWords.Codec("<script>"));
    }

    [Fact]
    public void Differences_name_only_the_members_asked_for()
    {
        var actual = new EncoderSettings("H264", 1280, 720, 15, 30, 2048, RateControlMode.Vbr, 3, "Main");

        Assert.Empty(EncoderXml.Differences(new EncoderSettings(), actual));
        Assert.Equal(
            ["encoding", "width", "bitrateKbps", "rateControl"],
            EncoderXml.Differences(new EncoderSettings("H265", 1920, 720, 15, 30, 1000, RateControlMode.Cbr), actual).Select(difference => difference.Field));
    }
}
