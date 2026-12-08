using System.Text.Json.Nodes;
using Bullseye.Diagnostics.Redaction;

namespace Bullseye.Tests.Unit.Diagnostics.Redaction;

/// <summary>
/// The check after hiding: a seeded value in any of its written forms, or a leftover address, MAC or email, is found
/// and reported by rule and offset only.
/// </summary>
public class LeakScanTests
{
    /// <summary>The tokens a redactor wrote, for a scan of text made up by hand.</summary>
    private static HashSet<string> Written(params string[] tokens) => new(tokens, StringComparer.Ordinal);

    private static IReadOnlyList<Leak> Find(string text) => new LeakScan(FakeSite.Seed(), FakeSite.CommonWords()).Find(text);

    [Fact]
    public void Finds_a_seeded_value_url_encoded()
    {
        const string text = "GET /api/cameras?name=Back%20Gate HTTP/1.1";

        IReadOnlyList<Leak> leaks = Find(text);

        Assert.Contains(leaks, leak => leak.Offset == text.IndexOf("Back%20Gate", StringComparison.Ordinal));
    }

    [Fact]
    public void Finds_it_json_escaped()
    {
        const string text = """{"name":"Anna\u0027s Porch"}""";

        IReadOnlyList<Leak> leaks = Find(text);

        Assert.Contains(leaks, leak => leak.Offset == text.IndexOf("Anna", StringComparison.Ordinal));
    }

    [Fact]
    public void Finds_a_seeded_value_in_another_case()
    {
        const string text = "plate a123bc77 read";

        IReadOnlyList<Leak> leaks = Find(text);

        Assert.Contains(leaks, leak => leak.Offset == text.IndexOf("a123bc77", StringComparison.Ordinal));
    }

    [Fact]
    public void Finds_a_leftover_ip_mac_or_email()
    {
        string[] leftovers = ["10.1.2.3", "2001:db8:5::9", "0a:1b:2c:3d:4e:5f", "someone.else@example.test"];

        foreach (string leftover in leftovers)
        {
            string text = $"peer {leftover} seen";

            IReadOnlyList<Leak> leaks = Find(text);

            Assert.Contains(leaks, leak => leak.Offset == text.IndexOf(leftover, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_redacted_text_has_no_leaks()
    {
        var redactor = FakeSite.Begun(new DiagnosticsRedactor(FakeSite.Seed(), FakeSite.Key(), hide: true, FakeSite.CommonWords()));
        string text =
            $"{FakeSite.BackGate} and {FakeSite.AnnasPorch} in {FakeSite.Zone}: {FakeSite.Person} ({FakeSite.User}, {FakeSite.Email}) " +
            $"plate {FakeSite.Plate}, serial {FakeSite.Serial}, mac {FakeSite.MacDashes}, {FakeSite.RtspUrl}, " +
            $"{FakeSite.PublicIp}, {FakeSite.Ip6Short}, {FakeSite.Ip6LinkLocal}, {FakeSite.LinuxPath}";

        string redacted = redactor.HideText(text);

        Assert.Empty(Find(redacted));
    }

    [Fact]
    public void A_leak_holds_no_value()
    {
        string text = $"{FakeSite.BackGate} at {FakeSite.LanIp}, {FakeSite.MacColons}, {FakeSite.Email}";

        IReadOnlyList<Leak> leaks = Find(text);

        Assert.NotEmpty(leaks);
        foreach (Leak leak in leaks)
        {
            Assert.DoesNotContain("Back", leak.Rule, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("192.168", leak.Rule, StringComparison.Ordinal);
            Assert.DoesNotContain("aa:bb", leak.Rule, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("tester", leak.Rule, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(FakeSite.BackGate, leak.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void A_template_word_value_cannot_be_scanned_and_is_counted()
    {
        Assert.Equal(1, new LeakScan(FakeSite.Seed(), FakeSite.CommonWords()).Unscannable);
        Assert.Empty(Find("Error while reading Camera 2"));
    }

    [Fact]
    public void Loopback_and_unspecified_addresses_are_no_leaks()
    {
        Assert.Empty(Find("listening on 127.0.0.1 and :: now, also [::1]:8080"));
    }

    [Fact]
    public void A_leak_on_a_later_line_is_found_at_its_offset_in_the_whole_text()
    {
        const string text = "first line is clean\nsecond holds Back Gate\r\nthird holds 10.1.2.3";

        IReadOnlyList<Leak> leaks = Find(text);

        Assert.Contains(leaks, leak => leak.Rule == "seed-CAMERA" && leak.Offset == text.IndexOf("Back Gate", StringComparison.Ordinal));
        Assert.Contains(leaks, leak => leak.Rule == "ipv4" && leak.Offset == text.IndexOf("10.1.2.3", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"Version":"1.0.0.0","Revision":"10.2.3.4"}""")]
    [InlineData("Bullseye.Media, Version=10.0.0.0, Culture=neutral")]
    [InlineData("running version 10.2.3.4, Bullseye v10.2.3.4")]
    public void A_version_number_is_no_leak(string text)
    {
        Assert.Empty(Find(text));
    }

    [Fact]
    public void A_redactor_token_holding_a_seeded_value_is_no_leak()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Camera, "Camera 1", 2);
        seed.Add(SensitiveKind.Zone, "lan", 1);
        seed.Add(SensitiveKind.User, "mac", 1);
        seed.Add(SensitiveKind.Serial, "ip6", 1);
        var scan = new LeakScan(seed, FakeSite.CommonWords());

        Assert.Empty(scan.Find("Camera 1 and Camera 12 at lan-ip-0a1b2c, mac-00ffee, ip6-link-abcdef, /home/<user>/x, ***@host-123abc", Written("Camera 1", "Camera 12", "lan-ip-0a1b2c", "mac-00ffee", "ip6-link-abcdef", "<user>", "host-123abc")));
        Assert.NotEmpty(scan.Find("camera 1 seen", Written("Camera 1")));
        Assert.NotEmpty(scan.Find("zone lan seen"));
        Assert.NotEmpty(scan.Find("lan-ip-0a1b2c lan", Written("lan-ip-0a1b2c")));
    }

    [Fact]
    public void A_json_escaped_user_token_is_no_leak_for_a_user_called_user()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.User, "user", 1);
        var scan = new LeakScan(seed, FakeSite.CommonWords());

        string written = new JsonObject { ["m"] = "saving to /home/<user>/clips" }.ToJsonString();

        Assert.Contains("u003Cuser", written, StringComparison.Ordinal);
        Assert.Empty(scan.Find(written, Written("<user>")));
        Assert.NotEmpty(scan.Find("""{"m":"signed in as user"}"""));
    }
}
