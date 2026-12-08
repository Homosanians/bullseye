using Bullseye.Diagnostics.Redaction;

namespace Bullseye.Tests.Unit.Diagnostics.Redaction;

/// <summary>
/// The check after hiding: a seeded value in any of its written forms, or a leftover address, MAC or email, is found
/// and reported by rule and offset only.
/// </summary>
public class LeakScanTests
{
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
        var redactor = new DiagnosticsRedactor(FakeSite.Seed(), FakeSite.Key(), hide: true, FakeSite.CommonWords());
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
}
