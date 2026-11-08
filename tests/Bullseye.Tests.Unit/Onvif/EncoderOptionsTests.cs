using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.Onvif;

public class EncoderOptionsTests
{
    [Fact]
    public void The_second_media_service_gives_one_entry_per_codec_including_h265()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:tr2="http://www.onvif.org/ver20/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
              <s:Body><tr2:GetVideoEncoderConfigurationOptionsResponse>
                <tr2:Options GovLengthRange="1 400" FrameRatesSupported="25 20 15 10" ProfilesSupported="Main">
                  <tt:Encoding>H265</tt:Encoding>
                  <tt:QualityRange><tt:Min>0</tt:Min><tt:Max>5</tt:Max></tt:QualityRange>
                  <tt:ResolutionsAvailable><tt:Width>2560</tt:Width><tt:Height>1440</tt:Height></tt:ResolutionsAvailable>
                  <tt:ResolutionsAvailable><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:ResolutionsAvailable>
                  <tt:BitrateRange><tt:Min>32</tt:Min><tt:Max>8192</tt:Max></tt:BitrateRange>
                </tr2:Options>
                <tr2:Options GovLengthRange="1 400" FrameRatesSupported="25">
                  <tt:Encoding>H264</tt:Encoding>
                  <tt:ResolutionsAvailable><tt:Width>1920</tt:Width><tt:Height>1080</tt:Height></tt:ResolutionsAvailable>
                </tr2:Options>
              </tr2:GetVideoEncoderConfigurationOptionsResponse></s:Body>
            </s:Envelope>
            """;

        IReadOnlyList<EncoderOptions> options = OnvifMessages.ParseEncoderOptions(Reply);

        Assert.Equal(2, options.Count);
        Assert.Equal("H265", options[0].Encoding);
        Assert.Equal([new Resolution(2560, 1440), new Resolution(1920, 1080)], options[0].Resolutions);
        Assert.Equal("25, 20, 15, 10", options[0].FrameRates);
        Assert.Equal("1-400", options[0].GovLength);
        Assert.Equal("32-8192", options[0].BitrateKbps);
        Assert.Equal("H264", options[1].Encoding);
        Assert.Null(options[1].BitrateKbps);
    }

    [Fact]
    public void The_first_media_service_gives_ranges_as_elements()
    {
        const string Reply = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope" xmlns:trt="http://www.onvif.org/ver10/media/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
              <s:Body><trt:GetVideoEncoderConfigurationOptionsResponse><trt:Options>
                <tt:QualityRange><tt:Min>0</tt:Min><tt:Max>5</tt:Max></tt:QualityRange>
                <tt:H264>
                  <tt:ResolutionsAvailable><tt:Width>640</tt:Width><tt:Height>360</tt:Height></tt:ResolutionsAvailable>
                  <tt:GovLengthRange><tt:Min>1</tt:Min><tt:Max>250</tt:Max></tt:GovLengthRange>
                  <tt:FrameRateRange><tt:Min>1</tt:Min><tt:Max>25</tt:Max></tt:FrameRateRange>
                  <tt:H264ProfilesSupported>Main</tt:H264ProfilesSupported>
                </tt:H264>
                <tt:Extension><tt:H264>
                  <tt:BitrateRange><tt:Min>64</tt:Min><tt:Max>2048</tt:Max></tt:BitrateRange>
                </tt:H264></tt:Extension>
              </trt:Options></trt:GetVideoEncoderConfigurationOptionsResponse></s:Body>
            </s:Envelope>
            """;

        EncoderOptions option = Assert.Single(OnvifMessages.ParseEncoderOptions(Reply));

        Assert.Equal("H264", option.Encoding);
        Assert.Equal([new Resolution(640, 360)], option.Resolutions);
        Assert.Equal("1-25", option.FrameRates);
        Assert.Equal("1-250", option.GovLength);
        Assert.Equal("64-2048", option.BitrateKbps);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<a><Options/></a>")]
    public void A_reply_without_options_gives_an_empty_list(string reply)
    {
        Assert.Empty(OnvifMessages.ParseEncoderOptions(reply));
    }

    [Fact]
    public void The_second_media_service_address_is_found_by_its_namespace()
    {
        const string Reply = """
            <a><Service><Namespace>http://www.onvif.org/ver10/media/wsdl</Namespace><XAddr>http://198.51.100.5/onvif/Media</XAddr></Service>
            <Service><Namespace>http://www.onvif.org/ver20/media/wsdl</Namespace><XAddr>http://198.51.100.5/onvif/Media2</XAddr></Service></a>
            """;

        Assert.Equal(new Uri("http://198.51.100.5/onvif/Media2"), OnvifMessages.ParseServiceAddress(Reply, OnvifMessages.Media2Wsdl));
        Assert.Null(OnvifMessages.ParseServiceAddress(Reply, "http://example.invalid/none"));
    }

    [Fact]
    public void Requests_escape_the_profile_token_and_pick_the_right_service()
    {
        Assert.Contains("ver20/media/wsdl", OnvifMessages.GetVideoEncoderConfigurationOptions("p", media2: true), StringComparison.Ordinal);
        Assert.Contains("ver10/media/wsdl", OnvifMessages.GetVideoEncoderConfigurationOptions("p", media2: false), StringComparison.Ordinal);
        Assert.Contains("<ProfileToken>a&amp;b</ProfileToken>", OnvifMessages.SetSynchronizationPoint("a&b"), StringComparison.Ordinal);
    }
}
