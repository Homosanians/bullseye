using System.Text.Json.Nodes;
using Bullseye.Diagnostics.Redaction;

namespace Bullseye.Tests.Unit.Diagnostics.Redaction;

/// <summary>
/// Values glued to file names and stream suffixes, encoded names, secrets outside a scheme URL, list properties and
/// keys that carry text a user typed or a camera sent: the cases a word-edge match or a too-trusting key list misses.
/// </summary>
public class RedactorEdgeTests
{
    private static void AssertGone(string result, string value) =>
        Assert.DoesNotContain(value, result, StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("cam_10.1.2.3", "10.1.2.3")]
    [InlineData("10.1.2.3_main", "10.1.2.3")]
    [InlineData("snapshot_192.168.1.64.jpg", "192.168.1.64")]
    [InlineData("IPC_192.168.1.64", "192.168.1.64")]
    [InlineData("rec_2a01:4f8:c0c:1234::1_main", "2a01:4f8")]
    public void An_address_glued_to_a_name_is_hidden(string written, string address)
    {
        string result = FakeSite.Redactor().Text($"wrote {written} now");

        AssertGone(result, address);
    }

    [Theory]
    [InlineData("Back Gate_main")]
    [InlineData("Back Gate2")]
    [InlineData("Back Gate_2026-12-08.mp4")]
    public void A_seeded_name_glued_to_a_suffix_is_hidden(string written)
    {
        string result = FakeSite.Redactor().Text($"wrote {written} now");

        AssertGone(result, FakeSite.BackGate);
    }

    [Fact]
    public void An_own_property_value_glued_to_a_suffix_is_hidden_in_the_message()
    {
        var line = new JsonObject
        {
            ["t"] = "2026-12-08T10:00:00.000Z",
            ["l"] = "Information",
            ["c"] = "Bullseye.Control.Onvif",
            ["mt"] = "Device scope {Scope}",
            ["m"] = $"Device scope {FakeSite.Scope}_main",
            ["p"] = new JsonObject { ["Scope"] = FakeSite.Scope },
        };

        JsonObject result = FakeSite.Redactor().LogLine(line);

        AssertGone(result["m"]!.GetValue<string>(), "Krasnaya");
    }

    [Fact]
    public void The_scan_finds_a_seeded_value_inside_a_word()
    {
        const string text = "file xBack Gatex.mp4";

        IReadOnlyList<Leak> leaks = LeakScan.Find(text, FakeSite.Seed(), FakeSite.TemplateWords());

        Assert.Contains(leaks, leak => leak.Offset == text.IndexOf("Back Gate", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("GET /api/cameras?name=Back%20Gate HTTP/1.1")]
    [InlineData("GET /api/cameras?name=Back+Gate HTTP/1.1")]
    public void An_encoded_seeded_name_is_hidden_and_then_not_found(string text)
    {
        string result = FakeSite.Redactor().Text(text);

        AssertGone(result, "Back%20Gate");
        AssertGone(result, "Back+Gate");
        Assert.Empty(LeakScan.Find(result, FakeSite.Seed(), FakeSite.TemplateWords()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_secret_parameter_without_a_scheme_goes(bool hide)
    {
        string result = FakeSite.Redactor(hide).Text("GET /live?token=Zq7Wv3x HTTP/1.1 then password=Mm4kTt2");

        AssertGone(result, "Zq7Wv3x");
        AssertGone(result, "Mm4kTt2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_login_without_a_scheme_goes(bool hide)
    {
        string result = FakeSite.Redactor(hide).Text("connecting admin:Pw0rd9q@10.0.0.5:554 failed");

        AssertGone(result, "Pw0rd9q");
        AssertGone(result, "admin:");
    }

    [Fact]
    public void A_list_property_item_is_hidden_in_the_message()
    {
        var line = new JsonObject
        {
            ["t"] = "2026-12-08T10:00:00.000Z",
            ["l"] = "Warning",
            ["c"] = "Bullseye.Control.Push",
            ["mt"] = "Push is also sent to {Hosts}",
            ["m"] = "Push is also sent to nas.lan.test",
            ["p"] = new JsonObject { ["Hosts"] = new JsonArray("nas.lan.test") },
        };

        JsonObject result = FakeSite.Redactor().LogLine(line);

        AssertGone(result["p"]!.ToJsonString(), "nas.lan.test");
        AssertGone(result["m"]!.GetValue<string>(), "nas.lan.test");
    }

    [Theory]
    [InlineData("Change")]
    [InlineData("Trigger")]
    [InlineData("Result")]
    [InlineData("Outcome")]
    [InlineData("Service")]
    [InlineData("Route")]
    public void A_key_that_can_carry_typed_or_camera_text_is_hidden(string key)
    {
        JsonNode? result = FakeSite.Redactor().Field(key, JsonValue.Create("Shed Corner motion"));

        AssertGone(result!.GetValue<string>(), "Shed Corner");
    }

    [Theory]
    [InlineData(true, '"')]
    [InlineData(false, '"')]
    [InlineData(true, '\'')]
    [InlineData(false, '\'')]
    public void A_quoted_login_without_a_scheme_goes(bool hide, char quote)
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor(hide);
        string quoted = $"{quote}admin:Pw0rd9q@10.0.0.5{quote}";
        var line = new JsonObject
        {
            ["t"] = "2026-12-08T10:00:00.000Z",
            ["l"] = "Error",
            ["c"] = "Bullseye.Media.Session",
            ["mt"] = "Session ended: {Reason}",
            ["m"] = "Session ended: refused",
            ["x"] = new JsonObject
            {
                ["type"] = "System.IO.IOException",
                ["text"] = $"System.IO.IOException: cannot open {quoted}\n   at Session.Open()",
            },
        };

        string text = redactor.Text($"cannot open {quoted} now");
        string exception = redactor.LogLine(line)["x"]!["text"]!.GetValue<string>();

        AssertGone(text, "Pw0rd9q");
        AssertGone(exception, "Pw0rd9q");
        AssertGone(exception, "admin:");
    }

    [Fact]
    public void A_short_seeded_value_inside_a_word_is_no_leak()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Zone, "Up", 1);

        Assert.Empty(LeakScan.Find("Update done, Upstairs", seed, FakeSite.TemplateWords()));
        Assert.NotEmpty(LeakScan.Find("motion in Up now", seed, FakeSite.TemplateWords()));
    }

    [Fact]
    public void A_seeded_value_of_four_letters_inside_a_word_is_a_leak()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Zone, "Shed", 1);
        const string text = "file toolshedding.mp4";

        IReadOnlyList<Leak> leaks = LeakScan.Find(text, seed, FakeSite.TemplateWords());

        Assert.Contains(leaks, leak => leak.Offset == text.IndexOf("shed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("cam2a01:4f8::1", "2a01:4f8")]
    [InlineData("ipv6addr2a01:4f8:c0c:1234::1", "2a01:4f8")]
    [InlineData("camg00:11:22:33:44:55", "00:11:22:33:44:55")]
    [InlineData("cam00:11:22:33:44:55x", "00:11:22:33:44:55")]
    public void An_ipv6_or_mac_glued_to_letters_is_hidden_and_found(string written, string value)
    {
        string text = $"wrote {written} now";

        string result = FakeSite.Redactor().Text(text);

        AssertGone(result, value);
        Assert.Contains(
            LeakScan.Find(text, FakeSite.Seed(), FakeSite.TemplateWords()),
            leak => leak.Offset == text.IndexOf(value, StringComparison.Ordinal));
    }

    [Fact]
    public void Code_with_double_colons_stays()
    {
        const string text = "threw in std::vector and Foo::Bar, Error::Code";

        Assert.Equal(text, FakeSite.Redactor().Text(text));
        Assert.Empty(LeakScan.Find(text, FakeSite.Seed(), FakeSite.TemplateWords()));
    }

    [Theory]
    [InlineData("cafe2a01:4f8::1", "2a01:4f8::1")]
    [InlineData("eth02a01:4f8:c0c:1234::1", "2a01:4f8")]
    [InlineData("cafe00:11:22:33:44:55", "00:11:22:33:44:55")]
    public void The_scan_finds_an_address_glued_to_hex_letters(string written, string value)
    {
        string text = $"wrote {written} now";

        IReadOnlyList<Leak> leaks = LeakScan.Find(text, FakeSite.Seed(), FakeSite.TemplateWords());

        Assert.Contains(leaks, leak => leak.Offset == text.IndexOf(value, StringComparison.Ordinal));
    }

    [Fact]
    public void The_scan_leaves_code_with_double_colons_glued_to_words()
    {
        // "Cafe::Bead" standing alone is a valid IPv6 address (cafe::bead), so the guard has it glued to a word.
        const string text = "threw in Interface::Add, MyCafe::Bead and std::vector";

        Assert.Empty(LeakScan.Find(text, FakeSite.Seed(), FakeSite.TemplateWords()));
    }
}
