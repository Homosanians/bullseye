using Bullseye.Control.Onvif;

namespace Bullseye.Tests.Unit.Onvif;

public class StreamAddressTests
{
    private static readonly Uri Device = new("http://192.0.2.10/onvif/device_service");

    [Fact]
    public void An_address_on_the_cameras_own_host_is_kept_as_it_is()
    {
        var address = new Uri("rtsp://192.0.2.10:554/Streaming/Channels/101?transportmode=unicast");

        Assert.Equal(address, StreamAddress.Clean(address, Device));
    }

    [Fact]
    public void A_stream_address_with_a_login_in_it_is_stripped()
    {
        Uri cleaned = StreamAddress.Clean(new Uri("rtsp://admin:sim-password@192.0.2.10:554/stream1"), Device);

        Assert.Equal("rtsp://192.0.2.10:554/stream1", cleaned.OriginalString);
        Assert.Empty(cleaned.UserInfo);
        Assert.DoesNotContain("sim-password", cleaned.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_stream_address_keeps_the_host_the_camera_was_reached_on()
    {
        // The camera names its own LAN address; the box reached it through another one.
        Uri cleaned = StreamAddress.Clean(new Uri("rtsp://10.0.0.5:8554/live/main"), Device);

        Assert.Equal(new Uri("rtsp://192.0.2.10:8554/live/main"), cleaned);
    }

    [Fact]
    public void The_default_port_stays_the_default_port()
    {
        Assert.Equal(new Uri("rtsp://192.0.2.10/live"), StreamAddress.Clean(new Uri("rtsp://10.0.0.5/live"), Device));
    }

    [Fact]
    public void A_login_and_another_host_together_are_both_dropped()
    {
        Uri cleaned = StreamAddress.Clean(new Uri("rtsp://admin:sim-password@10.0.0.5:554/live?profile=1"), Device);

        Assert.Equal("rtsp://192.0.2.10:554/live?profile=1", cleaned.OriginalString);
    }

    [Fact]
    public void A_parameter_named_like_a_password_is_dropped_and_the_others_stay()
    {
        Uri cleaned = StreamAddress.Clean(new Uri("rtsp://192.0.2.10/live?user=admin&password=sim-password&profile=1&PASS=x"), Device);

        Assert.Equal("rtsp://192.0.2.10/live?user=admin&profile=1", cleaned.OriginalString);
        Assert.DoesNotContain("sim-password", cleaned.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_address_that_is_all_a_password_parameter_has_no_query_left_and_no_fragment()
    {
        Uri cleaned = StreamAddress.Clean(new Uri("rtsp://192.0.2.10/live?password=sim-password#frag"), Device);

        Assert.Equal("rtsp://192.0.2.10/live", cleaned.OriginalString);
    }

    [Fact]
    public void A_password_in_the_path_is_refused_because_it_cannot_be_cut_out()
    {
        var address = new Uri("rtsp://192.0.2.10/live;password=sim-password/main");

        OnvifException error = Assert.Throws<OnvifException>(() => StreamAddress.Clean(address, Device));

        Assert.Equal(OnvifFailure.Other, error.Failure);
        Assert.DoesNotContain("sim-password", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://192.0.2.10/video.mjpg")]
    [InlineData("rtsp:///nohost")]
    public void An_address_that_is_not_a_usable_rtsp_address_is_refused(string address)
    {
        OnvifException error = Assert.Throws<OnvifException>(() => StreamAddress.Clean(new Uri(address), Device));

        Assert.Equal(OnvifFailure.Other, error.Failure);
    }

    [Fact]
    public void The_message_of_a_refusal_holds_nothing_the_camera_wrote()
    {
        OnvifException error = Assert.Throws<OnvifException>(() => StreamAddress.Clean(new Uri("http://nvr7.corp.example/x"), Device));

        Assert.DoesNotContain("nvr7", error.Message, StringComparison.Ordinal);
    }
}
