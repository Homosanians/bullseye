using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

public class HostScrubberTests
{
    private static HostScrubber Scrubber()
    {
        var scrubber = new HostScrubber();
        scrubber.AddHost("192.0.2.1", "camera 1");
        scrubber.AddHost("192.0.2.10", "camera 2");
        scrubber.AddHost("camera.example", "camera 3");
        return scrubber;
    }

    [Fact]
    public void A_known_host_becomes_its_cameras_name()
    {
        Assert.Equal(
            "Connection refused (camera 2:80)",
            Scrubber().Scrub("Connection refused (192.0.2.10:80)"));
    }

    [Fact]
    public void The_longer_host_is_replaced_first()
    {
        Assert.Equal("camera 2 and camera 1", Scrubber().Scrub("192.0.2.10 and 192.0.2.1"));
    }

    [Fact]
    public void A_host_name_is_matched_whatever_its_case()
    {
        Assert.Equal("no answer from camera 3", Scrubber().Scrub("no answer from Camera.Example"));
    }

    [Fact]
    public void An_address_loses_its_host_port_and_login()
    {
        Assert.Equal(
            "Could not reach http://camera 2/onvif/device_service and rtsp://camera 2/Streaming/Channels/101",
            Scrubber().Scrub("Could not reach http://192.0.2.10:8080/onvif/device_service and rtsp://ivan:Zx81-kettle@192.0.2.10:554/Streaming/Channels/101"));
    }

    [Fact]
    public void A_host_nobody_named_is_removed_too()
    {
        string scrubbed = Scrubber().Scrub("rtsp://other.example:554/live answered from 198.51.100.7 and [2001:db8::7]:554");

        Assert.Equal("rtsp://(address)/live answered from (address) and (address):554", scrubbed);
    }

    [Fact]
    public void The_time_of_a_log_line_and_ordinary_numbers_are_left_alone()
    {
        const string Line = "12:34:56.789 INFO Probe: 25.00 fps, 1920x1080, version 1.2.3";

        Assert.Equal(Line, Scrubber().Scrub(Line));
    }

    [Fact]
    public void A_secret_is_masked_wherever_it_appears()
    {
        HostScrubber scrubber = Scrubber();
        scrubber.AddSecret("Zx81-kettle");

        Assert.Equal("the camera said: bad password ***", scrubber.Scrub("the camera said: bad password Zx81-kettle"));
    }

    [Fact]
    public void The_writer_scrubs_every_line_however_it_is_written()
    {
        var inner = new StringWriter { NewLine = "\n" };
        using (var writer = new ScrubbingWriter(inner, Scrubber()))
        {
            writer.WriteLine("first 192.0.2.10");
            writer.Write("second ");
            writer.Write("192.0.2.1\nthird {0}\n", "camera.example");
            writer.Write("last 192.0.2.10");
        }

        Assert.Equal("first camera 2\nsecond camera 1\nthird camera 3\nlast camera 2\n", inner.ToString());
    }
}
