using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.Onvif;

public class OnvifMessagesTests
{
    private const string Envelope = "xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:tt=\"http://www.onvif.org/ver10/schema\"";

    [Fact]
    public void The_password_digest_matches_the_known_example()
    {
        // The worked example from the ONVIF application programmer's guide.
        byte[] nonce = Convert.FromBase64String("LKqI6G/AikKCQrN0zqZFlg==");
        DateTimeOffset created = new(2010, 9, 16, 7, 50, 45, TimeSpan.Zero);

        string header = OnvifMessages.UsernameToken("user", "userpassword", nonce, created);

        Assert.Contains(">tuOSpGlFlIXsozq4HFNeeGeFLEI=</Password>", header, StringComparison.Ordinal);
        Assert.Contains(">2010-09-16T07:50:45Z</Created>", header, StringComparison.Ordinal);
        Assert.Contains(">LKqI6G/AikKCQrN0zqZFlg==</Nonce>", header, StringComparison.Ordinal);
    }

    [Fact]
    public void A_user_name_with_markup_is_escaped()
    {
        string header = OnvifMessages.UsernameToken("a<b&c", "p", [1, 2, 3], DateTimeOffset.UnixEpoch);

        Assert.Contains("<Username>a&lt;b&amp;c</Username>", header, StringComparison.Ordinal);
    }

    [Fact]
    public void The_envelope_carries_the_security_header_only_when_given()
    {
        Assert.DoesNotContain("Header", OnvifMessages.Envelope("<x/>"), StringComparison.Ordinal);
        Assert.Contains("<s:Header><sec/></s:Header><s:Body><x/></s:Body>", OnvifMessages.Envelope("<x/>", "<sec/>"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_scopes_reply_gives_the_onvif_profiles_the_camera_claims_by_letter_streaming_being_s()
    {
        const string Reply = """
            <?xml version="1.0" encoding="UTF-8"?>
            <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:tds="http://www.onvif.org/ver10/device/wsdl" xmlns:tt="http://www.onvif.org/ver10/schema">
              <env:Body><tds:GetScopesResponse>
                <tds:Scopes><tt:ScopeDef>Fixed</tt:ScopeDef><tt:ScopeItem>onvif://www.onvif.org/type/video_encoder</tt:ScopeItem></tds:Scopes>
                <tds:Scopes><tt:ScopeDef>Fixed</tt:ScopeDef><tt:ScopeItem>onvif://www.onvif.org/Profile/Streaming</tt:ScopeItem></tds:Scopes>
                <tds:Scopes><tt:ScopeDef>Fixed</tt:ScopeDef><tt:ScopeItem>onvif://www.onvif.org/Profile/T</tt:ScopeItem></tds:Scopes>
                <tds:Scopes><tt:ScopeDef>Fixed</tt:ScopeDef><tt:ScopeItem>onvif://www.onvif.org/profile/m</tt:ScopeItem></tds:Scopes>
                <tds:Scopes><tt:ScopeDef>Fixed</tt:ScopeDef><tt:ScopeItem>onvif://www.onvif.org/Profile/T</tt:ScopeItem></tds:Scopes>
                <tds:Scopes><tt:ScopeDef>Configurable</tt:ScopeDef><tt:ScopeItem>onvif://www.onvif.org/name/Gate</tt:ScopeItem></tds:Scopes>
              </tds:GetScopesResponse></env:Body>
            </env:Envelope>
            """;

        Assert.Equal(["S", "T", "M"], OnvifMessages.ParseProfileScopes(Reply));
        Assert.Empty(OnvifMessages.ParseProfileScopes("""<env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope"><env:Body/></env:Envelope>"""));
    }

    [Fact]
    public void Discovery_replies_give_the_service_address_name_and_hardware()
    {
        const string Reply = """
            <?xml version="1.0" encoding="UTF-8"?>
            <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery">
              <env:Body><d:ProbeMatches><d:ProbeMatch>
                <d:Types>dn:NetworkVideoTransmitter</d:Types>
                <d:Scopes>onvif://www.onvif.org/type/video_encoder onvif://www.onvif.org/name/HiWatch%20DS-I250 onvif://www.onvif.org/hardware/DS-I250</d:Scopes>
                <d:XAddrs>http://[fe80::1]/onvif/device_service http://192.168.1.64/onvif/device_service</d:XAddrs>
              </d:ProbeMatch></d:ProbeMatches></env:Body>
            </env:Envelope>
            """;

        DiscoveredDevice device = Assert.Single(OnvifMessages.ParseProbeMatches(Reply));

        Assert.Equal(new Uri("http://192.168.1.64/onvif/device_service"), device.DeviceService);
        Assert.Equal("HiWatch DS-I250", device.Name);
        Assert.Equal("DS-I250", device.Hardware);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not xml")]
    [InlineData("<a><ProbeMatch><XAddrs></XAddrs></ProbeMatch></a>")]
    public void An_unusable_discovery_reply_yields_no_devices(string reply)
    {
        Assert.Empty(OnvifMessages.ParseProbeMatches(reply));
    }

    [Fact]
    public void The_camera_clock_is_read_as_utc()
    {
        string reply = $"""
            <s:Envelope {Envelope}><s:Body><GetSystemDateAndTimeResponse><SystemDateAndTime>
              <tt:UTCDateTime><tt:Time><tt:Hour>7</tt:Hour><tt:Minute>50</tt:Minute><tt:Second>45</tt:Second></tt:Time>
              <tt:Date><tt:Year>2026</tt:Year><tt:Month>10</tt:Month><tt:Day>12</tt:Day></tt:Date></tt:UTCDateTime>
            </SystemDateAndTime></GetSystemDateAndTimeResponse></s:Body></s:Envelope>
            """;

        Assert.Equal(new DateTimeOffset(2026, 10, 12, 7, 50, 45, TimeSpan.Zero), OnvifMessages.ParseSystemDateAndTime(reply));
    }

    [Theory]
    [InlineData("<a/>")]
    [InlineData("<a><UTCDateTime><Time><Hour>7</Hour></Time></UTCDateTime></a>")]
    [InlineData("<a><UTCDateTime><Time><Hour>7</Hour><Minute>0</Minute><Second>0</Second></Time><Date><Year>2026</Year><Month>13</Month><Day>1</Day></Date></UTCDateTime></a>")]
    public void A_clock_reply_that_cannot_be_read_is_null(string reply)
    {
        Assert.Null(OnvifMessages.ParseSystemDateAndTime(reply));
    }

    [Fact]
    public void Device_information_gives_manufacturer_model_and_firmware()
    {
        const string Reply = "<a><GetDeviceInformationResponse><Manufacturer>Dahua</Manufacturer><Model>IPC-HDW2431T</Model><FirmwareVersion>2.800</FirmwareVersion></GetDeviceInformationResponse></a>";

        Assert.Equal(new DeviceInformation("Dahua", "IPC-HDW2431T", "2.800"), OnvifMessages.ParseDeviceInformation(Reply));
    }

    [Fact]
    public void The_media_service_address_comes_from_capabilities()
    {
        string reply = $"<s:Envelope {Envelope}><s:Body><Capabilities><tt:Media><tt:XAddr>http://192.168.1.64/onvif/Media</tt:XAddr></tt:Media></Capabilities></s:Body></s:Envelope>";

        Assert.Equal(new Uri("http://192.168.1.64/onvif/Media"), OnvifMessages.ParseMediaServiceAddress(reply));
        Assert.Null(OnvifMessages.ParseMediaServiceAddress("<a/>"));
    }

    [Fact]
    public void Profiles_give_token_name_encoding_and_resolution()
    {
        string reply = $"""
            <s:Envelope {Envelope} xmlns:trt="http://www.onvif.org/ver10/media/wsdl"><s:Body><trt:GetProfilesResponse>
              <trt:Profiles token="Profile_1" fixed="true"><tt:Name>mainStream</tt:Name>
                <tt:VideoEncoderConfiguration token="v1"><tt:Name>enc</tt:Name><tt:Encoding>H264</tt:Encoding>
                  <tt:Resolution><tt:Width>2560</tt:Width><tt:Height>1440</tt:Height></tt:Resolution></tt:VideoEncoderConfiguration>
              </trt:Profiles>
              <trt:Profiles token="Profile_2"><tt:Name>subStream</tt:Name></trt:Profiles>
              <trt:Profiles><tt:Name>no token</tt:Name></trt:Profiles>
            </trt:GetProfilesResponse></s:Body></s:Envelope>
            """;

        IReadOnlyList<MediaProfile> profiles = OnvifMessages.ParseProfiles(reply);

        Assert.Equal(
            [new MediaProfile("Profile_1", "mainStream", "H264", 2560, 1440), new MediaProfile("Profile_2", "subStream", null, null, null)],
            profiles);
    }

    [Fact]
    public void The_stream_address_is_read_and_a_missing_one_is_an_error()
    {
        string reply = $"<s:Envelope {Envelope}><s:Body><MediaUri><tt:Uri> rtsp://192.168.1.64:554/Streaming/Channels/101?transportmode=unicast </tt:Uri></MediaUri></s:Body></s:Envelope>";

        Assert.Equal(new Uri("rtsp://192.168.1.64:554/Streaming/Channels/101?transportmode=unicast"), OnvifMessages.ParseStreamUri(reply));
        Assert.Throws<OnvifException>(() => OnvifMessages.ParseStreamUri("<a/>"));
        Assert.Throws<OnvifException>(() => OnvifMessages.ParseStreamUri("garbage"));
    }

    [Fact]
    public void A_fault_gives_its_reason_and_subcode()
    {
        const string Reply = """
            <env:Envelope xmlns:env="http://www.w3.org/2003/05/soap-envelope" xmlns:ter="http://www.onvif.org/ver10/error">
              <env:Body><env:Fault><env:Code><env:Value>env:Sender</env:Value>
                <env:Subcode><env:Value>ter:NotAuthorized</env:Value></env:Subcode></env:Code>
                <env:Reason><env:Text xml:lang="en">Sender not Authorized</env:Text></env:Reason></env:Fault></env:Body>
            </env:Envelope>
            """;

        Assert.Equal("Sender not Authorized (ter:NotAuthorized)", OnvifMessages.ParseFault(Reply));
        Assert.Null(OnvifMessages.ParseFault("<a><ok/></a>"));
    }

    [Fact]
    public void A_reply_with_a_document_type_is_refused()
    {
        const string Reply = "<!DOCTYPE a [<!ENTITY x \"y\">]><a><Uri>rtsp://h/&x;</Uri></a>";

        Assert.Throws<OnvifException>(() => OnvifMessages.ParseStreamUri(Reply));
    }

    [Fact]
    public void A_profile_token_with_markup_is_escaped_in_the_request()
    {
        Assert.Contains("<ProfileToken>a&lt;b</ProfileToken>", OnvifMessages.GetStreamUri("a<b"), StringComparison.Ordinal);
    }
}
