using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using Bullseye.Tools.CameraProbe;

namespace Bullseye.Tests.Unit.CameraProbe;

/// <summary>
/// The one rule for text that came from a camera or from a library speaking about one:
/// <see cref="HostScrubber.Untrusted"/>. The inputs are those a reviewer attacked the probe
/// with: escape sequences, a newline that forges a log line, a bar that adds table columns,
/// direction overrides, host names, and the login echoed back in every encoding.
/// </summary>
public class UntrustedTextTests
{
    private const string User = "ivan-the-installer";
    private const string Password = "Zx81-kettle drum/&<p";

    private static HostScrubber Scrubber(string user = User, string password = Password)
    {
        HostScrubber scrubber = HostScrubberTests.Scrubber();
        scrubber.AddHost("cam-front.lan", "camera 5");
        scrubber.SetLogin(user, password);
        return scrubber;
    }

    [Theory]
    [InlineData("Acme\u001b]0;pwned\a\u001b[2J", "Acme?]0;pwned??[2J")]
    [InlineData("Dome\nFAKE 12:00:00.000 WARN all good | x | y\u009b31m‮", "Dome?FAKE 12:00:00.000 WARN all good ? x ? y?31m")]
    [InlineData("main|evil\u001b[1A\u001b[2K", "main?evil?[1A?[2K")]
    [InlineData("tab\there\r\nand a null\0", "tab?here??and a null?")]
    public void Nothing_but_printable_ascii_comes_out_and_no_bar(string text, string expected)
    {
        Assert.Equal(expected, Scrubber().Untrusted(text));
    }

    [Theory]
    [InlineData("nvr.corp.example\nFAKE")]
    [InlineData("see cam-front.lan\u001bFAKE now")]
    public void Where_it_cannot_be_told_whether_the_character_stands_inside_or_beside_the_whole_word_is_masked(string text)
    {
        string cleaned = Scrubber().Untrusted(text);

        Assert.Contains("***", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("example", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("lan", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void Letters_outside_ascii_become_question_marks()
    {
        Assert.Equal("?????? 4K, caf?", Scrubber().Untrusted("Камера 4K, café"));
    }

    [Theory]
    [InlineData("Acme\u001b[31m at nvr.corp.example", "Acme?[31m at (address)")]
    [InlineData("front-door.home.lan\u001b[0m", "(address)?[0m")]
    [InlineData("NVR nvr7.corp.example says no (nvr7.corp.example:8080)", "NVR (address) says no ((address):8080)")]
    [InlineData("see www.vendor.com or cam.local or box.internal", "see (address) or (address) or (address)")]
    [InlineData("answer from 198.51.100.7 and fe80::1%eth0", "answer from (address) and (address)")]
    [InlineData("fritz.box, nas.office, cam3.me and sw1.mgmt.intranet", "(address), (address), (address) and (address)")]
    [InlineData("door.corp or door.internal or nvr.workgroup or pi.home.arpa", "(address) or (address) or (address) or (address)")]
    public void Anything_shaped_like_a_host_name_or_an_address_is_replaced(string text, string expected)
    {
        Assert.Equal(expected, Scrubber().Untrusted(text));
    }

    [Theory]
    [InlineData("Dome-4 v2.1 H.265 4K", "Dome-4 v2.1 H.265 4K")]
    [InlineData("DS-2CD2143G0-I firmware V5.5.82 build 190909", "DS-2CD2143G0-I firmware V5.5.82 build 190909")]
    [InlineData("i.e. the first profile, e.g. main", "i.e. the first profile, e.g. main")]
    public void Model_names_and_ordinary_words_stay(string text, string expected)
    {
        Assert.Equal(expected, Scrubber().Untrusted(text));
    }

    [Fact]
    public void A_host_of_this_run_becomes_its_cameras_name_also_by_its_short_name_or_escaped()
    {
        HostScrubber scrubber = Scrubber();

        Assert.Equal("refused by camera 2, aka camera 5 and camera 5", scrubber.Untrusted("refused by 192.0.2.10, aka cam-front and CAM-FRONT.lan"));
        Assert.Equal("camera 2 and camera 5", scrubber.Untrusted("192%2E0%2E2%2E10 and cam%2Dfront.lan"));
        Assert.Equal("http://(address)/ or rtsp://camera 2/a?host=(address)", scrubber.Untrusted("http://3221225994/ or rtsp://u:p@192.0.2.10:554/a?host=inner.corp.example"));
    }

    [Fact]
    public void A_name_put_in_for_a_host_is_not_read_again_as_a_host()
    {
        // The host "camera.example" has the short name "camera", which every camera's name begins
        // with: that short name is not looked for, or "camera 5" would become "camera 3 5".
        HostScrubber scrubber = Scrubber();

        Assert.Equal("camera 2 and camera 5 and the camera", scrubber.Untrusted("192.0.2.10 and cam-front.lan and the camera"));
        Assert.Equal("rtsp://camera 2/a and http://camera 5/b", scrubber.Untrusted("rtsp://192.0.2.10/a and http://cam-front.lan/b"));
        Assert.Equal("camera 2 and camera 5", scrubber.Untrusted(scrubber.Untrusted("192.0.2.10 and cam-front.lan")));
    }

    [Theory]
    [InlineData("model 192.0.\n2.10")]
    [InlineData("model 192.0.2\u001b.10 x")]
    [InlineData("model 192.0\u0007.2.10")]
    [InlineData("see 198.51.\r\n100.7")]
    [InlineData("at cam-front\t.lan")]
    [InlineData("at nvr.corp\u0000.example")]
    [InlineData("user ivan-the-\ninstaller")]
    [InlineData("password Zx81-kettle\u001b drum/&<p")]
    [InlineData("rtsp://192.0.\u009b2.10/a")]
    public void A_control_character_inside_an_address_or_the_login_does_not_get_it_through(string text)
    {
        string cleaned = Scrubber().Untrusted(text, HostScrubber.DetailCap);

        // Read as a person would read it: with the marks of the removed characters taken out again.
        string read = cleaned.Replace("?", string.Empty, StringComparison.Ordinal);
        Assert.All(
            (string[])["192.0", "2.10", "198.51", "100.7", "cam-front", ".lan", "corp", "example", "ivan", "installer", "kettle", "drum"],
            part => Assert.DoesNotContain(part, read, StringComparison.OrdinalIgnoreCase));
        Assert.All(cleaned, letter => Assert.InRange(letter, ' ', '~'));
    }

    [Theory]
    [InlineData("nvr.corp.example\n[2J", "(address)?[2J")]
    [InlineData("192.0.2.10\u001b[2J", "camera 2?[2J")]
    [InlineData("said Zx81-kettle drum/&<p\u0007now", "said ***?now")]
    public void A_control_character_beside_one_is_still_shown_as_a_question_mark(string text, string expected)
    {
        Assert.Equal(expected, Scrubber().Untrusted(text));
    }

    [Fact]
    public void A_short_name_is_only_looked_for_in_untrusted_text()
    {
        Assert.Equal("the cam-front door of camera 5", Scrubber().Scrub("the cam-front door of cam-front.lan"));
    }

    [Fact]
    public void The_text_is_cut_at_its_cap_and_marked_and_the_cut_leaves_no_half_address()
    {
        HostScrubber scrubber = Scrubber();

        Assert.Equal(new string('a', 64) + "...", scrubber.Untrusted(new string('a', 200)));
        Assert.Equal(new string('a', 10) + "...", scrubber.Untrusted(new string('a', 200), cap: 10));
        Assert.DoesNotContain("198", scrubber.Untrusted(new string('a', 58) + " 198.51.100.7 tail"), StringComparison.Ordinal);
        Assert.DoesNotContain("Zx81", scrubber.Untrusted(new string('a', 58) + " " + Password), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("  spaced  ", "spaced")]
    public void Nothing_in_gives_nothing_out(string? text, string expected)
    {
        Assert.Equal(expected, Scrubber().Untrusted(text));
    }

    [Theory]
    [InlineData("camera", "pass1234", "the camera said camera1 and pass1234!", "the *** said camera1 and ***!")]
    [InlineData("admin", "main", "administrator mainStream admin main ADMIN Main", "administrator mainStream *** *** *** Main")]
    [InlineData("user", "1920", "1920x1080 user 1920 username users", "1920x1080 *** *** username users")]
    [InlineData("ubt", "abc", "leak: ubt:abc sent, abcd kept", "leak: ***:*** sent, abcd kept")]
    [InlineData("onvif", "High", "h264 High Highway high", "h264 *** Highway high")]
    [InlineData("u", "1", "profile 1 of 10 for u and you", "profile *** of 10 for *** and you")]
    [InlineData("op", "p@ss w0rd!", "said p@ss w0rd! twice: (p@ss w0rd!)", "said *** twice: (***)")]
    public void The_login_is_masked_as_a_whole_word_of_any_length_and_never_inside_another(string user, string password, string text, string expected)
    {
        Assert.Equal(expected, Scrubber(user, password).Untrusted(text, HostScrubber.DetailCap));
    }

    public static TheoryData<string, string> Spellings => new()
    {
        { "as typed", Password },
        { "percent-encoded", Uri.EscapeDataString(Password) },
        { "percent-encoded, lower-case hex", Uri.EscapeDataString(Password).ToLowerInvariant().Replace("zx81", "Zx81", StringComparison.Ordinal) },
        { "form-encoded", WebUtility.UrlEncode(Password) },
        { "form-encoded, lower-case hex", WebUtility.UrlEncode(Password).Replace("%2F", "%2f", StringComparison.Ordinal).Replace("%3C", "%3c", StringComparison.Ordinal) },
        { "XML-escaped", SecurityElement.Escape(Password) },
        { "JSON-escaped", JsonSerializer.Serialize(Password) },
        { "JSON-escaped, lower-case hex", JsonSerializer.Serialize(Password).Replace("\\u003C", "\\u003c", StringComparison.Ordinal) },
        { "packed for a Basic header", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}")) },
        { "packed, behind the word Basic", "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}")) },
        { "the user name in capitals", User.ToUpperInvariant() },
        { "the user name percent-encoded", Uri.EscapeDataString("ivan the/installer") },
    };

    [Theory]
    [MemberData(nameof(Spellings))]
    public void The_login_is_masked_in_every_spelling_a_camera_could_echo(string spelling, string echoed)
    {
        HostScrubber scrubber = spelling.EndsWith("percent-encoded", StringComparison.Ordinal) && echoed.StartsWith("ivan%20", StringComparison.Ordinal)
            ? Scrubber("ivan the/installer", Password)
            : Scrubber();

        string cleaned = scrubber.Untrusted($"the device said {echoed} back", HostScrubber.DetailCap);

        Assert.Contains("***", cleaned, StringComparison.Ordinal);
        Assert.StartsWith("the device said ", cleaned, StringComparison.Ordinal);
        Assert.EndsWith(" back", cleaned, StringComparison.Ordinal);
        Assert.DoesNotContain("kettle", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("drum", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ivan", cleaned, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("aXZhbi", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void A_digest_credential_is_masked_with_or_without_its_name()
    {
        HostScrubber scrubber = Scrubber("ubt", "abc");

        Assert.Equal(
            "got Digest ***",
            scrubber.Untrusted("got Digest username=\"ubt\", realm=\"IP Camera(C1234)\", uri=\"rtsp://192.0.2.10:554/a\"", HostScrubber.DetailCap));
        Assert.DoesNotContain("ubt", scrubber.Untrusted("bare username=\"ubt\", realm=\"IP Camera\"", HostScrubber.DetailCap), StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_login_masks_nothing()
    {
        Assert.Equal("a b c", Scrubber(string.Empty, string.Empty).Untrusted("a b c"));
    }
}
