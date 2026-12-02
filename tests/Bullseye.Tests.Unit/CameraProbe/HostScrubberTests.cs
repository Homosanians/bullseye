using System.Text;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>The line-level scrub: what every printed line goes through, the tool's own words included.</summary>
public class HostScrubberTests
{
    internal static HostScrubber Scrubber()
    {
        var scrubber = new HostScrubber();
        scrubber.AddHost("192.0.2.1", "camera 1");
        scrubber.AddHost("192.0.2.10", "camera 2");
        scrubber.AddHost("camera.example", "camera 3");
        scrubber.AddHost("2001:db8::10", "camera 4");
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
            Scrubber().Scrub("Could not reach http://192.0.2.10:8080/onvif/device_service and rtsp://userb:Zx81-kettle@192.0.2.10:554/Streaming/Channels/101"));
    }

    [Fact]
    public void A_host_nobody_named_is_removed_too()
    {
        string scrubbed = Scrubber().Scrub("rtsp://other.example:554/live answered from 198.51.100.7 and [2001:db8::7]:554");

        Assert.Equal("rtsp://(address)/live answered from (address) and (address):554", scrubbed);
    }

    [Theory]
    [InlineData("12:34:56.789 INFO Probe: 25.00 fps, 1920x1080, version 1.2.3")]
    [InlineData("mac 00:11:22:33:44:55 build 10.0.26200 oid 1.3.6.1.4.1")]
    [InlineData("std::vector and Foo::Bar and :: alone, ratio 16:9:1")]
    [InlineData("[camera 1] Acme Dome-4: 2 profile(s), about 25 s each {Camera=1, Stream=main}")]
    public void Times_versions_and_ordinary_text_are_left_alone(string line)
    {
        Assert.Equal(line, Scrubber().Scrub(line));
    }

    [Theory]
    [InlineData("[2001:db8::10]:554")]
    [InlineData("2001:db8::10")]
    [InlineData("2001:DB8::10")]
    [InlineData("2001:db8:0:0:0:0:0:10")]
    [InlineData("[2001:db8:0:0:0:0:0:10]")]
    [InlineData("2001:0db8:0000:0000:0000:0000:0000:0010")]
    public void An_ipv6_host_is_known_however_it_is_spelled(string spelling)
    {
        string scrubbed = Scrubber().Scrub($"answer from {spelling}.");

        Assert.StartsWith("answer from camera 4", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("db8", scrubbed, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("fe80::1ff:fe23:4567:890a")]
    [InlineData("fe80::1%eth0")]
    [InlineData("[fe80::1%25eth0]:80")]
    [InlineData("::1")]
    [InlineData("2001:db8::7")]
    public void An_ipv6_address_nobody_named_is_removed_with_or_without_brackets(string address)
    {
        string scrubbed = Scrubber().Scrub($"answer from {address} today");

        Assert.StartsWith("answer from (address)", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("fe80", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("::", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("eth0", scrubbed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("::ffff:192.0.2.10")]
    [InlineData("[::ffff:192.0.2.10]")]
    [InlineData("::ffff:c000:20a")]
    [InlineData("::FFFF:C000:020A")]
    public void An_ipv4_host_written_as_ipv6_is_the_same_camera(string mapped)
    {
        Assert.Equal("answer from camera 2 today", Scrubber().Scrub($"answer from {mapped} today"));
    }

    [Fact]
    public void An_address_glued_to_a_word_is_still_removed()
    {
        string scrubbed = Scrubber().Scrub("cam192.0.2.10x and host198.51.100.7");

        Assert.DoesNotContain("192.0.2.10", scrubbed, StringComparison.Ordinal);
        Assert.DoesNotContain("198.51.100.7", scrubbed, StringComparison.Ordinal);
    }

    [Fact]
    public void Dots_that_only_look_different_and_characters_that_do_not_show_hide_nothing()
    {
        Assert.Equal(
            "zero width camera 2 and fullwidth camera 2",
            Scrubber().Scrub("zero width 192.0.2​.10 and fullwidth 192．0．2．10"));
    }

    [Fact]
    public void Control_and_format_characters_never_reach_the_terminal()
    {
        Assert.Equal(
            "a[31mb31mcde]0;titlef",
            Scrubber().Scrub("a\u001b[31mb\u009b31mc‮d​e\u001b]0;title\af"));
    }

    [Fact]
    public void Two_cameras_on_one_host_are_told_apart_by_their_ports()
    {
        var scrubber = new HostScrubber();
        scrubber.AddHost("192.0.2.20", 8001, "camera 5");
        scrubber.AddHost("192.0.2.20", 8002, "camera 6");

        Assert.Equal("http://camera 5/onvif", scrubber.Scrub("http://192.0.2.20:8001/onvif"));
        Assert.Equal("refused (camera 6)", scrubber.Scrub("refused (192.0.2.20:8002)"));
        Assert.Equal("somewhere on camera 5+camera 6", scrubber.Scrub("somewhere on 192.0.2.20"));
        Assert.Equal("rtsp://camera 5+camera 6/live", scrubber.Scrub("rtsp://192.0.2.20:554/live"));
    }

    [Fact]
    public void A_credential_token_is_masked_whatever_it_holds()
    {
        HostScrubber scrubber = Scrubber();

        Assert.Equal("got header Basic *** back", scrubber.Scrub("got header Basic aXZhbjpaeDgxLWtldHRsZQ== back"));
        Assert.Equal(
            "sent Digest ***",
            scrubber.Scrub("sent Digest username=\"userb\", realm=\"IP Camera(C1234)\", nonce=\"abc\", uri=\"rtsp://192.0.2.10/a\", response=\"0123\""));
        Assert.Equal(
            "bare username=\"***\", realm=\"x\", response=\"***\"",
            scrubber.Scrub("bare username=\"ubt\", realm=\"x\", response=\"0123abcd\""));
    }

    [Theory]
    [InlineData("It may need a separate ONVIF user or digest authentication.")]
    [InlineData("answering with Basic, chosen from 2 offered; Basic Authentication is weak")]
    public void Words_about_login_schemes_are_not_credentials(string line)
    {
        Assert.Equal(line, Scrubber().Scrub(line));
    }

    [Fact]
    public void The_login_packed_for_a_basic_header_is_masked_even_without_the_word_before_it()
    {
        HostScrubber scrubber = Scrubber();
        scrubber.SetLogin("userb-the-installer", "Zx81-kettle drum/&<p");
        string packed = Convert.ToBase64String(Encoding.UTF8.GetBytes("userb-the-installer:Zx81-kettle drum/&<p"));

        Assert.Equal("sent *** to camera", scrubber.Scrub($"sent {packed} to camera"));
        Assert.Equal("sent *** to camera", scrubber.Scrub($"sent {packed.TrimEnd('=')} to camera"));
    }

    [Theory]
    [InlineData("camera", "pass1234")]
    [InlineData("user", "1920")]
    [InlineData("admin", "main")]
    [InlineData("onvif", "High")]
    [InlineData("stream", "1234")]
    [InlineData("name", "25")]
    [InlineData("sub", "1")]
    public void The_tools_own_words_are_never_compared_with_the_login(string user, string password)
    {
        HostScrubber scrubber = Scrubber();
        scrubber.SetLogin(user, password);
        string[] lines =
        [
            "[camera 1] Acme: watching mainStream, and asking it for a keyframe",
            "the camera rejected the user name or password; administrator",
            "| Acme | main | h264 High | 1920x1080 | 25 fps | 12345 | sub1 |",
            "the stream did not answer in time; rtsp://camera 1/onvif/stream1 {Camera=1, Stream=sub}",
        ];

        Assert.All(lines, line => Assert.Equal(line, scrubber.Scrub(line)));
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
            writer.Write("escape \u001b[2Jd\r\n");
            writer.Write("last 192.0.2.10");
        }

        Assert.Equal("first camera 2\nsecond camera 1\nthird camera 3\nescape [2Jd\nlast camera 2\n", inner.ToString());
    }

    [Fact]
    public void A_line_without_end_is_cut_and_marked_and_the_cut_leaves_no_half_address()
    {
        var inner = new StringWriter { NewLine = "\n" };
        using (var writer = new ScrubbingWriter(inner, Scrubber()))
        {
            // The address begins a few characters before the limit and would be cut in two.
            writer.Write(string.Concat(Enumerable.Repeat("xxxx ", (ScrubbingWriter.LongestLine - 6) / 5)));
            writer.Write("192.0.2.10 and then two million more ");
            writer.Write(new string('y', 2_000_000));
            writer.Write(" 192.0.2.10\nnext 192.0.2.10\n");
        }

        string[] lines = inner.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.InRange(lines[0].Length, ScrubbingWriter.LongestLine - 300, ScrubbingWriter.LongestLine + 40);
        Assert.EndsWith(" [line cut]", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("192", lines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("y", lines[0], StringComparison.Ordinal);
        Assert.Equal("next camera 2", lines[1]);
    }

    [Fact]
    public void A_line_that_cannot_be_checked_in_time_is_not_printed()
    {
        // One unbroken run of sixty thousand letters before "://" is not text, and checking it is slow.
        string scrubbed = Scrubber().Scrub(new string('a', 60_000) + "://192.0.2.10/" + new string('a', 60_000) + "@" + new string('[', 60_000));

        Assert.DoesNotContain("192.0.2.10", scrubbed, StringComparison.Ordinal);
    }
}
