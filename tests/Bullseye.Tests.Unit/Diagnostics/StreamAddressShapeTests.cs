using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>The only way an address that failed a check is named: its shape, never a value, a login or a host.</summary>
public class StreamAddressShapeTests
{
    [Theory]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?channel=1&subtype=0&unicast=true&proto=Onvif", "rtsp://<camera>:554/cam/realmonitor?channel=…&subtype=…&unicast=…&proto=…")]
    [InlineData("rtsp://192.0.2.7/axis-media/media.amp?videocodec=h264&camera=1", "rtsp://<camera>/axis-media/media.amp?videocodec=…&camera=…")]
    [InlineData("rtsps://cam.example.test:322/stream1", "rtsps://<camera>:322/stream1")]
    [InlineData("RTSP://192.0.2.7:554/Streaming/Channels/101", "rtsp://<camera>:554/Streaming/Channels/101")]
    [InlineData("rtsp://192.0.2.7:554/live?real_stream", "rtsp://<camera>:554/live?…")]
    [InlineData("rtsp://[2001:db8::7]:554/live", "rtsp://<camera>:554/live")]
    public void An_address_is_shown_as_its_scheme_port_path_and_query_names(string address, string shape)
    {
        Assert.Equal(shape, StreamAddressShape.Of(address));
    }

    [Theory]
    [InlineData("rtsp://sim-user:sim-password@192.0.2.7:554/live")]
    [InlineData("rtsp://sim-user:p@ss@192.0.2.7:554/live")]
    [InlineData("rtsp://sim-user@192.0.2.7:554/live")]
    [InlineData("rtsp://192.0.2.7:554/live?user=sim-user&password=sim-password&token=sim-password")]
    [InlineData("rtsp://192.0.2.7:554/live?sim-password")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user_password=sim-password_channel=1_stream=0.sdp?real_stream")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user&password=sim-password&channel=1")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user;password=sim-password;channel=1")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user_password=a_b@c%41_channel=1")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user_x=sim-user2_password=sim-password_channel=1")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user&x=sim-user2&password=sim-password&channel=1")]
    [InlineData("rtsp://192.0.2.7:554/user=sim-user_password=sim-password_b=sim-password2_channel=1")]
    [InlineData("rtsp://192.0.2.7:554/live;pwd=sim-password/main")]
    [InlineData("rtsp://192.0.2.7:554/live#password=sim-password")]
    public void A_shape_never_holds_a_user_a_password_or_the_host(string address)
    {
        string shape = StreamAddressShape.Of(address);

        Assert.DoesNotContain("sim-user", shape, StringComparison.Ordinal);
        Assert.DoesNotContain("sim-password", shape, StringComparison.Ordinal);
        Assert.DoesNotContain("a_b@c", shape, StringComparison.Ordinal);
        Assert.DoesNotContain("c%41", shape, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.7", shape, StringComparison.Ordinal);
        Assert.DoesNotContain("2001:db8", shape, StringComparison.Ordinal);
        Assert.StartsWith("rtsp://<camera>", shape, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rtsp://admin:12345/xy@192.0.2.7:554/x", "rtsp://<camera>/x")]
    [InlineData("rtsp://admin:12345/xy@192.0.2.7/x?a=1", "rtsp://<camera>/x")]
    [InlineData("rtsp://admin:12345#x@192.0.2.7/x", "rtsp://<camera>/x")]
    [InlineData("rtsp://admin:12345?x@192.0.2.7:554/y", "rtsp://<camera>/y")]
    [InlineData("rtsp://admin:12?ab=cd@192.0.2.7/y?q=1", "rtsp://<camera>/y")]
    [InlineData("rtsp://admin:12#ab=cd@192.0.2.7/y", "rtsp://<camera>/y")]
    [InlineData("rtsp://192.0.2.7:554/live/sim-user@sim-password", "rtsp://<camera>/")]
    public void A_password_with_a_raw_slash_leaves_no_port_and_none_of_its_start(string address, string shape)
    {
        string said = StreamAddressShape.Of(address);

        Assert.Equal(shape, said);
        Assert.DoesNotContain("12345", said, StringComparison.Ordinal);
        Assert.DoesNotContain("admin", said, StringComparison.Ordinal);
        Assert.DoesNotContain("ab", said, StringComparison.Ordinal);
        Assert.DoesNotContain("12", said, StringComparison.Ordinal);
    }

    [Fact]
    public void User_info_beside_a_path_login_with_an_at_sign_prints_no_port_and_no_secret()
    {
        string shape = StreamAddressShape.Of("rtsp://admin:12345/x@192.0.2.1:554/user=front_password=y@z_channel=1");

        Assert.Equal("rtsp://<camera>/user=…_password=…_channel=…", shape);
    }

    [Theory]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?channel=1&user=a&password=b", "rtsp://<camera>/cam/realmonitor")]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?channel=1&authbasic=YWI6Y2Q", "rtsp://<camera>/cam/realmonitor")]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?channel=1&authbasic=64", "rtsp://<camera>:554/cam/realmonitor?channel=…&authbasic=…")]
    [InlineData("rtsp://192.0.2.7:554/cam/realmonitor?authbasic=", "rtsp://<camera>:554/cam/realmonitor?authbasic=…")]
    public void A_login_key_anywhere_drops_the_port_and_the_query_but_a_flag_does_not(string address, string shape)
    {
        Assert.Equal(shape, StreamAddressShape.Of(address));
    }

    [Fact]
    public void The_path_login_values_are_replaced_and_the_rest_of_the_path_stays()
    {
        Assert.Equal(
            "rtsp://<camera>/user=…_password=…_channel=…_stream=…",
            StreamAddressShape.Of("rtsp://192.0.2.7:554/user=sim-user_password=sim-password_channel=1_stream=0.sdp?real_stream"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not an address")]
    [InlineData("://192.0.2.7/x")]
    [InlineData("a-very-long-scheme-name://192.0.2.7/x")]
    public void Text_that_is_not_an_address_is_not_quoted(string? text)
    {
        Assert.Equal(StreamAddressShape.Unreadable, StreamAddressShape.Of(text));
    }

    [Fact]
    public void A_long_address_is_cut_and_a_hostile_query_name_is_not_printed()
    {
        string shape = StreamAddressShape.Of("rtsp://192.0.2.7/" + new string('a', 1000) + "?" + new string('k', 100) + "=1&na me=2&x\"<script>=3");

        Assert.True(shape.Length < 260, shape.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain("script", StreamAddressShape.Of("rtsp://192.0.2.7/x?x\"<script>=3"), StringComparison.Ordinal);
        Assert.Equal("rtsp://<camera>/x??=…", StreamAddressShape.Of("rtsp://192.0.2.7/x?x\"<script>=3"));
    }

    [Fact]
    public void A_uri_is_shown_the_same_way_as_its_text()
    {
        Assert.Equal("rtsp://<camera>:554/live?a=…", StreamAddressShape.Of(new Uri("rtsp://192.0.2.7:554/live?a=sim-password")));
        Assert.Equal(StreamAddressShape.Unreadable, StreamAddressShape.Of((Uri?)null));
    }

    [Theory]
    [InlineData("password=x&channel=1", "password")]
    [InlineData("/live;secret=x/main", "secret")]
    [InlineData("user=a_pwd=b", "a_pwd")]
    [InlineData("channel=1", null)]
    [InlineData(null, null)]
    public void The_first_secret_named_parameter_is_found_by_name_only(string? text, string? name)
    {
        Assert.Equal(name, StreamAddressShape.FirstSecretName(text));
    }

    [Theory]
    [InlineData("pass word", "password")]
    [InlineData("tok\"en<>", "token")]
    [InlineData("", "?")]
    [InlineData("ter:InvalidArgVal", "ter:InvalidArgVal")]
    public void A_cameras_word_is_cut_down_to_harmless_characters(string text, string name)
    {
        Assert.Equal(name, StreamAddressShape.Name(text));
        Assert.Equal(3, StreamAddressShape.Name("abcdef", 3).Length);
    }
}
