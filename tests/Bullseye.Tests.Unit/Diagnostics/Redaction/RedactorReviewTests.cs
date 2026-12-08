using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Diagnostics.Redaction;

namespace Bullseye.Tests.Unit.Diagnostics.Redaction;

/// <summary>
/// What the final review found: secret fields with Hide off, JSON keys, names under a host key, version numbers, common
/// words as names, tokens that hold a seeded value, an email after a login-looking prefix, a non-object property bag,
/// hiding before a file is begun and the seed's gaps.
/// </summary>
public class RedactorReviewTests
{
    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static void AssertGone(string result, string value) =>
        Assert.DoesNotContain(value, result, StringComparison.OrdinalIgnoreCase);

    private static JsonObject Line(string template, string message, JsonNode? properties, string? exception = null)
    {
        var line = new JsonObject
        {
            ["t"] = "2026-12-08T10:00:00.000Z",
            ["l"] = "Warning",
            ["c"] = "Bullseye.Control.Session",
            ["mt"] = template,
            ["m"] = message,
            ["p"] = properties,
        };
        if (exception is not null)
        {
            line["x"] = new JsonObject { ["type"] = "System.IO.IOException", ["text"] = exception };
        }

        return line;
    }

    private static DiagnosticsRedactor Redactor(RedactionSeed seed, IEnumerable<string> commonWords) =>
        FakeSite.Begun(new DiagnosticsRedactor(seed, FakeSite.Key(), hide: true, commonWords));

    // Item 2: a secret field never passes, Hide on or off, and equal secrets are not linkable.
    [Theory]
    [InlineData("Password", true)]
    [InlineData("Password", false)]
    [InlineData("ApiKey", true)]
    [InlineData("ApiKey", false)]
    [InlineData("Token", true)]
    [InlineData("Token", false)]
    [InlineData("accessToken", false)]
    [InlineData("AccessTokenId", true)]
    [InlineData("AccessTokenId", false)]
    [InlineData("MaxPassword", true)]
    public void A_secret_field_is_masked_in_both_modes(string key, bool hide)
    {
        JsonNode? result = FakeSite.Redactor(hide).HideField(key, JsonValue.Create("Hq7wz2Rk"));

        Assert.Equal("***", result!.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_listed_key_with_a_secret_word_keeps_its_own_rule(bool hide)
    {
        JsonNode? result = FakeSite.Redactor(hide).HideField("KeyDirectory", JsonValue.Create("/home/tester/keys"));

        Assert.Equal(hide ? "/home/<user>/keys" : "/home/tester/keys", result!.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_secret_property_leaves_the_message_and_exception_in_both_modes(bool hide)
    {
        JsonObject line = Line(
            "Signing in with {Password}",
            "Signing in with Hq7wz2Rk",
            new JsonObject { ["Password"] = "Hq7wz2Rk" },
            "System.IO.IOException: refused Hq7wz2Rk\n   at Session.Open()");

        string all = FakeSite.Redactor(hide).HideLogLine(line).ToJsonString(Unescaped);

        AssertGone(all, "Hq7wz2Rk");
    }

    // Item 3: a dictionary keyed by a camera name, host or user loses its keys too.
    [Fact]
    public void Json_object_keys_are_hidden()
    {
        var value = new JsonObject
        {
            [FakeSite.BackGate] = 3,
            [FakeSite.LanIp] = "ok",
            [FakeSite.User] = new JsonObject { ["Seconds"] = 4 },
        };

        string result = FakeSite.Redactor().HideField("Uptime", value)!.ToJsonString(Unescaped);

        AssertGone(result, FakeSite.BackGate);
        AssertGone(result, FakeSite.LanIp);
        AssertGone(result, "kowalski");
        Assert.Contains("Camera 1", result, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_under_a_hidden_key_still_leaves_the_message()
    {
        JsonObject line = Line(
            "Motion by camera {ByCamera}",
            "Motion by camera Shed Corner motion",
            new JsonObject { ["ByCamera"] = new JsonObject { [FakeSite.BackGate] = "Shed Corner motion" } });

        string all = FakeSite.Redactor().HideLogLine(line).ToJsonString(Unescaped);

        AssertGone(all, FakeSite.BackGate);
        AssertGone(all, "Shed Corner");
    }

    // Item 4: a seeded value keeps its own token whatever key it is logged under.
    [Theory]
    [InlineData("Name")]
    [InlineData("Host")]
    public void A_seeded_name_under_another_kinds_key_keeps_its_token(string key)
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        Assert.Equal("Camera 1", redactor.HideField(key, JsonValue.Create(FakeSite.BackGate))!.GetValue<string>());
        Assert.Equal("Camera 3", redactor.HideField(key, JsonValue.Create(FakeSite.AnnasPorch.ToUpperInvariant()))!.GetValue<string>());
        Assert.Matches("^host-[0-9a-f]{6}$", redactor.HideField(key, JsonValue.Create("nas.lan.test"))!.GetValue<string>());
    }

    // Item 5: version numbers are no addresses.
    [Theory]
    [InlineData("Version", "1.0.0.0")]
    [InlineData("ProductVersion", "10.0.0.0")]
    [InlineData("Revision", "10.2.3.4")]
    public void A_version_field_keeps_its_dotted_number(string key, string version)
    {
        Assert.Equal(version, FakeSite.Redactor().HideField(key, JsonValue.Create(version))!.GetValue<string>());
    }

    [Theory]
    [InlineData("loaded Bullseye.Media, Version=10.0.0.0, Culture=neutral")]
    [InlineData("running version 10.2.3.4 now")]
    [InlineData("Bullseye v10.2.3.4 started")]
    public void A_dotted_number_after_version_stays(string text)
    {
        Assert.Equal(text, FakeSite.Redactor().HideText(text));
    }

    [Theory]
    [InlineData("connected to 10.0.0.5 version 2", "10.0.0.5")]
    [InlineData("update from 203.0.113.26 failed", "203.0.113.26")]
    [InlineData("dev10.1.2.3 seen", "10.1.2.3")]
    [InlineData("after conversion 10.1.2.3 seen", "10.1.2.3")]
    public void An_address_after_other_words_is_still_hidden(string text, string address)
    {
        AssertGone(FakeSite.Redactor().HideText(text), address);
    }

    [Fact]
    public void A_kept_version_is_no_leak_for_the_scan()
    {
        JsonObject line = Line(
            "Bullseye {Version} started",
            "Bullseye 1.0.0.0 started",
            new JsonObject { ["Version"] = "1.0.0.0" },
            "System.TypeLoadException: Bullseye.Media, Version=10.0.0.0, Culture=neutral");

        string written = FakeSite.Redactor().HideLogLine(line).ToJsonString(Unescaped);

        Assert.Contains("\"Version\":\"1.0.0.0\"", written, StringComparison.Ordinal);
        Assert.Empty(new LeakScan(FakeSite.Seed(), FakeSite.CommonWords()).Find(written));
    }

    // Item 6: a camera called by a common word is hidden in fields and leaves the log's own words alone.
    [Fact]
    public void A_camera_called_by_a_common_word_is_hidden_in_fields_only()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Camera, "Main", 1);
        string[] common = [.. FakeSite.CommonWords(), "main", "sub"];
        DiagnosticsRedactor redactor = Redactor(seed, common);
        var scan = new LeakScan(seed, common);

        Assert.Equal("Camera 1", redactor.HideField("Camera", JsonValue.Create("Main"))!.GetValue<string>());
        Assert.Equal("main", redactor.HideField("Stream", JsonValue.Create("main"))!.GetValue<string>());
        Assert.Equal("switched to main stream", redactor.HideText("switched to main stream"));
        Assert.Empty(scan.Find("switched to main stream, Maintenance done"));
        Assert.Equal(1, scan.Unscannable);
    }

    // The redactor's own tokens are never taken for a seeded value.
    [Fact]
    public void A_token_is_not_taken_for_a_seeded_value()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Camera, FakeSite.BackGate, 1);
        seed.Add(SensitiveKind.Camera, "Camera 1", 2);
        seed.Add(SensitiveKind.Zone, "lan", 1);
        DiagnosticsRedactor redactor = Redactor(seed, FakeSite.CommonWords());
        JsonObject line = Line(
            "{Camera} opened {Url}",
            $"{FakeSite.BackGate} opened rtsp://10.1.2.3/x",
            new JsonObject { ["Camera"] = FakeSite.BackGate });

        string message = redactor.HideLogLine(line)["m"]!.GetValue<string>();

        Assert.Matches("^Camera 1 opened rtsp://lan-ip-[0-9a-f]{6}/x$", message);
        Assert.Equal("Camera 2 went offline", redactor.HideText("Camera 1 went offline"));
    }

    // Item 9: an email after a login-looking prefix loses its domain too.
    [Theory]
    [InlineData("mail to:someone@example.test failed")]
    [InlineData("open mailto:someone@example.test now")]
    [InlineData("sent to:someone@example.test.")]
    [InlineData("connecting admin:Pw0rd9q@example.test:554 failed")]
    public void An_email_or_host_after_a_login_looking_prefix_is_hidden(string text)
    {
        string result = FakeSite.Redactor().HideText(text);

        AssertGone(result, "example.test");
        AssertGone(result, "someone");
        AssertGone(result, "Pw0rd9q");
        Assert.Empty(new LeakScan(FakeSite.Seed(), FakeSite.CommonWords()).Find(result));
    }

    // Item 10: a property bag that is not an object is hidden like any field.
    [Fact]
    public void A_property_bag_that_is_not_an_object_is_hidden()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        string text = redactor.HideLogLine(Line("{Camera}", "x", JsonValue.Create(FakeSite.BackGate))).ToJsonString(Unescaped);
        string list = redactor.HideLogLine(Line("{Camera}", "x", new JsonArray(FakeSite.BackGate, FakeSite.LanIp))).ToJsonString(Unescaped);

        AssertGone(text, FakeSite.BackGate);
        AssertGone(list, FakeSite.BackGate);
        AssertGone(list, FakeSite.LanIp);
    }

    // Item 14: counts always belong to a file.
    [Fact]
    public void Hiding_before_a_file_is_begun_throws()
    {
        var redactor = new DiagnosticsRedactor(FakeSite.Seed(), FakeSite.Key(), hide: true, FakeSite.CommonWords());

        Assert.Throws<InvalidOperationException>(() => redactor.HideText("nothing to hide"));
        Assert.Throws<InvalidOperationException>(() => redactor.HideField("Camera", JsonValue.Create(FakeSite.BackGate)));
        Assert.Throws<InvalidOperationException>(() => redactor.HideLogLine(Line("x", "x", new JsonObject())));
    }

    // Item 15: the seed keeps the sources that failed.
    [Fact]
    public void The_seed_keeps_its_gaps()
    {
        var seed = new RedactionSeed();

        seed.MarkGap("faces", "Bullseye.Faces", "the module did not answer");
        seed.MarkGap("database", null, "locked");

        Assert.Equal(
            new[] { new SeedGap("faces", "Bullseye.Faces", "the module did not answer"), new SeedGap("database", null, "locked") },
            seed.Gaps);
    }

    // Re-review: a line's own value inside a login, a URL host or an email must not shield the rest from the patterns.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_login_before_a_host_property_still_goes(bool hide)
    {
        JsonObject line = Line(
            "Connecting to {Host}",
            "connecting admin:Pw0rd9q@10.0.0.5:554 failed",
            new JsonObject { ["Host"] = "10.0.0.5" },
            "System.IO.IOException: cannot open admin:Pw0rd9q@10.0.0.5:554\n   at Session.Open()");

        string all = FakeSite.Redactor(hide).HideLogLine(line).ToJsonString(Unescaped);

        AssertGone(all, "Pw0rd9q");
    }

    [Fact]
    public void A_seeded_value_inside_a_url_host_leaves_no_part_of_the_host()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Person, "anna", 1);

        string result = Redactor(seed, FakeSite.CommonWords()).HideText("posting to https://anna.family-name.net/hook now");

        AssertGone(result, "family-name");
        AssertGone(result, "anna");
        Assert.Matches("https://host-[0-9a-f]{6}/hook", result);
    }

    [Fact]
    public void Two_host_properties_in_urls_get_two_tokens()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        string HostIn(string host) =>
            redactor.HideLogLine(Line("Opening {Host}", $"opening rtsp://{host}:554/x", new JsonObject { ["Host"] = host }))["m"]!.GetValue<string>();

        string first = HostIn("nas-a.lan.test");
        string second = HostIn("nas-b.lan.test");

        AssertGone(first, "nas-a");
        AssertGone(second, "nas-b");
        Assert.Matches("^opening rtsp://host-[0-9a-f]{6}:554/x$", first);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void A_user_property_as_an_email_name_leaves_no_domain()
    {
        JsonObject line = Line("Mail for {User} failed", "mail for anna@example.test failed", new JsonObject { ["User"] = "anna" });

        string message = FakeSite.Redactor().HideLogLine(line)["m"]!.GetValue<string>();

        AssertGone(message, "anna");
        AssertGone(message, "example.test");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_number_under_a_secret_key_is_masked_and_leaves_the_message(bool hide)
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor(hide);
        JsonObject line = Line(
            "Code {Password} sent",
            "code 938271 sent",
            new JsonObject { ["Password"] = 938271 },
            "System.IO.IOException: refused 938271\n   at Session.Open()");

        Assert.Equal("***", redactor.HideField("Password", JsonValue.Create(938271))!.GetValue<string>());
        AssertGone(redactor.HideLogLine(line).ToJsonString(Unescaped), "938271");
    }

    // Re-review: raw text shaped like a token is no token; only what the redactor wrote is skipped.
    [Fact]
    public void A_plate_written_after_its_kind_word_is_hidden_and_found()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Plate, "4711", 1);
        DiagnosticsRedactor redactor = Redactor(seed, FakeSite.CommonWords());
        JsonObject line = Line(
            "Plate {Plate} read",
            "Plate 4711 read",
            new JsonObject { ["Plate"] = "4711" },
            "System.IO.IOException: Plate 4711 read twice\n   at Plates.Read()");

        string all = redactor.HideLogLine(line).ToJsonString(Unescaped);

        AssertGone(all, "4711");
        Assert.NotEmpty(new LeakScan(seed, FakeSite.CommonWords()).Find("Plate 4711 read", redactor.EmittedTokens));
    }

    [Fact]
    public void A_seeded_serial_after_a_token_prefix_is_hidden_and_found()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Serial, "a1b2c3", 1);
        DiagnosticsRedactor redactor = Redactor(seed, FakeSite.CommonWords());

        AssertGone(redactor.HideText("serial-a1b2c3 ok"), "a1b2c3");
        Assert.NotEmpty(new LeakScan(seed, FakeSite.CommonWords()).Find("serial-a1b2c3 ok", redactor.EmittedTokens));
    }

    [Theory]
    [InlineData("Pin 1234 accepted", true)]
    [InlineData("Pin 1234 accepted", false)]
    [InlineData("User 1234 signed in", true)]
    [InlineData("User 1234 signed in", false)]
    public void A_numeric_secret_after_a_word_stays_masked(string message, bool hide)
    {
        JsonObject line = Line("{Password} accepted", message, new JsonObject { ["Password"] = 1234 });

        string all = FakeSite.Redactor(hide).HideLogLine(line).ToJsonString(Unescaped);

        AssertGone(all, "1234");
    }

    [Fact]
    public void The_scan_skips_only_tokens_the_redactor_wrote()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Camera, FakeSite.BackGate, 1);
        seed.Add(SensitiveKind.Camera, "Camera 1", 2);
        seed.Add(SensitiveKind.Zone, "lan", 1);
        DiagnosticsRedactor redactor = Redactor(seed, FakeSite.CommonWords());
        var scan = new LeakScan(seed, FakeSite.CommonWords());

        string written = redactor.HideText($"{FakeSite.BackGate} at 10.1.2.3");

        Assert.Matches("^Camera 1 at lan-ip-[0-9a-f]{6}$", written);
        Assert.Empty(scan.Find(written, redactor.EmittedTokens));
        Assert.NotEmpty(scan.Find(written, new HashSet<string>()));
    }

    // Re-review of a0fad3571: a value inside a URL host hides the whole host; a longer seeded value wins over an own value.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_inside_a_url_host_hides_the_whole_host(bool seeded)
    {
        var seed = new RedactionSeed();
        if (seeded)
        {
            seed.Add(SensitiveKind.Camera, "frontdoor", 1);
        }

        JsonObject line = Line(
            "Fetching {Camera}",
            "Fetching http://frontdoor.smith-family.net/snap",
            new JsonObject { ["Camera"] = "frontdoor" });

        string message = Redactor(seed, FakeSite.CommonWords()).HideLogLine(line)["m"]!.GetValue<string>();

        AssertGone(message, "smith-family");
        AssertGone(message, "frontdoor");
        Assert.Matches("^Fetching http://host-[0-9a-f]{6}/snap$", message);
    }

    [Fact]
    public void A_longer_seeded_value_wins_over_an_own_value_inside_it()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Person, "Anna Smith", 1);
        JsonObject line = Line("{Person} arrived", "Anna Smith arrived", new JsonObject { ["Person"] = "Anna" });

        string message = Redactor(seed, FakeSite.CommonWords()).HideLogLine(line)["m"]!.GetValue<string>();

        Assert.Equal("Person 1 arrived", message);
    }

    [Fact]
    public void Emitted_tokens_are_a_snapshot_of_tokens_only()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();
        redactor.HideText($"saving to {FakeSite.LinuxPath} at {FakeSite.LanIp}");

        IReadOnlySet<string> tokens = redactor.EmittedTokens;
        redactor.HideText($"{FakeSite.BackGate} went offline");

        Assert.Contains("<user>", tokens);
        Assert.DoesNotContain("/home/<user>", tokens);
        Assert.All(tokens, token => Assert.Matches("^(?:<user>|[a-z0-9-]+-[0-9a-f]{6}|[A-Z][a-z]+ [0-9]+)$", token));
        Assert.DoesNotContain("Camera 1", tokens);
        Assert.Contains("Camera 1", redactor.EmittedTokens);
    }

    // Re-review: overlapping own and seeded values leave no tail of the one that loses.
    [Theory]
    [InlineData(SensitiveKind.Person, "Anna Smith", "Person", "Lee Anna", "Lee Anna Smith arrived", "Smith")]
    [InlineData(SensitiveKind.Zone, "Smith Orchard", "Person", "Anna Smith", "Anna Smith Orchard motion", "Orchard")]
    [InlineData(SensitiveKind.Zone, "Rose Arbor", "Camera", "Arbor Hut", "Rose Arbor Hut opened", "Hut")]
    public void Overlapping_own_and_seeded_values_leave_no_tail(
        SensitiveKind kind, string seededValue, string ownKey, string ownValue, string message, string tail)
    {
        var seed = new RedactionSeed();
        seed.Add(kind, seededValue, 1);
        JsonObject line = Line("{" + ownKey + "}", message, new JsonObject { [ownKey] = ownValue });

        string result = Redactor(seed, FakeSite.CommonWords()).HideLogLine(line)["m"]!.GetValue<string>();

        AssertGone(result, tail);
    }

    // Re-review: two overlapping seeded values leave no tail either; neighbours stay two tokens.
    private static DiagnosticsRedactor SmithRedactor()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Person, "Anna Smith", 1);
        seed.Add(SensitiveKind.Zone, "Smith Orchard", 1);
        return Redactor(seed, FakeSite.CommonWords());
    }

    [Fact]
    public void Two_overlapping_seeded_values_leave_no_tail()
    {
        AssertGone(SmithRedactor().HideText("Anna Smith Orchard"), "Orchard");
    }

    [Fact]
    public void An_own_value_and_two_overlapping_seeded_values_leave_no_tail()
    {
        JsonObject line = Line("{Person} motion", "Lee Anna Smith Orchard motion", new JsonObject { ["Person"] = "Lee Anna" });

        string message = SmithRedactor().HideLogLine(line)["m"]!.GetValue<string>();

        AssertGone(message, "Smith");
        AssertGone(message, "Orchard");
    }

    [Fact]
    public void Neighbouring_seeded_values_stay_two_tokens()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Person, "Anna Smith", 1);
        seed.Add(SensitiveKind.Zone, "Rose Arbor", 1);

        Assert.Equal("Person 1 Zone 1 seen", Redactor(seed, FakeSite.CommonWords()).HideText("Anna Smith Rose Arbor seen"));
    }
}
