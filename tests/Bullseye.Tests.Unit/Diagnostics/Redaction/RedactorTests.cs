using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bullseye.Diagnostics.Redaction;

namespace Bullseye.Tests.Unit.Diagnostics.Redaction;

/// <summary>
/// The diagnostics redactor over a made-up site (<see cref="FakeSite"/>) with Hide on: no seeded value, address, MAC,
/// email, path user name or secret may be left in what it returns, in any letter case. Over-hiding is fine; leaking is not.
/// </summary>
public class RedactorTests
{
    /// <summary>Writes JSON without escaping quotes and brackets, so a value is searched as it would be read.</summary>
    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static void AssertGone(string result, string value) =>
        Assert.DoesNotContain(value, result, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Every_seeded_value_is_hidden_in_text_in_any_case()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        foreach (string value in FakeSite.FreeTextValues())
        {
            foreach (string spelling in new[] { value, value.ToUpperInvariant(), value.ToLowerInvariant() })
            {
                string result = redactor.HideText($"Saw {spelling} at noon, then nothing.");

                AssertGone(result, value);
                Assert.StartsWith("Saw ", result, StringComparison.Ordinal);
                Assert.EndsWith(" at noon, then nothing.", result, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Public_ipv6_is_hidden_in_every_spelling()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();
        string[] spellings = [FakeSite.Ip6Short, FakeSite.Ip6Long, FakeSite.Ip6Short.ToUpperInvariant(), FakeSite.Ip6WithPort];
        var tokens = new HashSet<string>(StringComparer.Ordinal);

        foreach (string spelling in spellings)
        {
            string result = redactor.HideText($"peer {spelling} closed");

            AssertGone(result, "2001:db8");
            AssertGone(result, "c0c:1234");
            Match token = Regex.Match(result, "ip6-public-[0-9a-f]{6}");
            Assert.True(token.Success, result);
            tokens.Add(token.Value);
        }

        Assert.Single(tokens);
    }

    [Fact]
    public void Link_local_ipv6_keeps_its_class()
    {
        string result = FakeSite.Redactor().HideText($"bound to {FakeSite.Ip6LinkLocal} for discovery");

        AssertGone(result, "fe80::");
        Assert.Matches("ip6-link-[0-9a-f]{6}", result);
    }

    [Fact]
    public void An_ipv4_mapped_address_is_hidden()
    {
        string result = FakeSite.Redactor().HideText($"peer {FakeSite.Ip4Mapped} closed");

        AssertGone(result, FakeSite.LanIp);
    }

    [Fact]
    public void User_names_in_paths_are_hidden()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        Assert.Equal("saving to /home/<user>/clips now", redactor.HideText($"saving to {FakeSite.LinuxPath} now"));
        Assert.Equal("saving to /Users/<user>/x now", redactor.HideText($"saving to {FakeSite.MacPath} now"));
        Assert.Equal(@"saving to C:\Users\<user>\x now", redactor.HideText($"saving to {FakeSite.WindowsPath} now"));
    }

    [Fact]
    public void An_rtsp_url_loses_login_and_token_and_its_host_becomes_a_token()
    {
        string result = FakeSite.Redactor().HideText($"opening {FakeSite.RtspUrl} failed");

        Assert.Contains("rtsp://", result, StringComparison.Ordinal);
        Assert.Contains("lan-ip-", result, StringComparison.Ordinal);
        Assert.Contains("/stream1", result, StringComparison.Ordinal);
        AssertGone(result, "admin");
        AssertGone(result, FakeSite.Password);
        AssertGone(result, FakeSite.Token);
        AssertGone(result, FakeSite.LanIp);
    }

    [Fact]
    public void Macs_in_every_spelling_are_hidden()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        foreach (string mac in new[] { FakeSite.MacColons, FakeSite.MacDashes, FakeSite.MacDots })
        {
            foreach (string spelling in new[] { mac.ToUpperInvariant(), mac.ToLowerInvariant() })
            {
                string result = redactor.HideText($"camera mac {spelling} seen");

                AssertGone(result, mac);
                AssertGone(result, "22:aa");
                AssertGone(result, "22-aa");
            }
        }
    }

    [Fact]
    public void Emails_are_hidden()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        string seeded = redactor.HideText($"mail to {FakeSite.Email} failed");
        string unseeded = redactor.HideText("mail to someone.else@example.test failed");

        AssertGone(seeded, FakeSite.Email);
        AssertGone(unseeded, "someone.else");
        AssertGone(unseeded, "@example.test");
    }

    [Fact]
    public void Address_tokens_keep_their_class()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        string lan = redactor.HideText($"camera at {FakeSite.LanIp} answered");
        string pub = redactor.HideText($"update from {FakeSite.PublicIp} answered");

        Assert.Matches("^camera at lan-ip-[0-9a-f]{6} answered$", lan);
        Assert.Matches("^update from public-ip-[0-9a-f]{6} answered$", pub);
        Assert.Equal("listening on 127.0.0.1 and :: now", redactor.HideText("listening on 127.0.0.1 and :: now"));
    }

    [Fact]
    public void Address_classes_follow_the_address()
    {
        Assert.Equal("lan-ip", AddressClass.Prefix(IPAddress.Parse(FakeSite.LanIp)));
        Assert.Equal("public-ip", AddressClass.Prefix(IPAddress.Parse(FakeSite.PublicIp)));
        Assert.Equal("ip6-link", AddressClass.Prefix(IPAddress.Parse("fe80::1")));
        Assert.Equal("ip6-public", AddressClass.Prefix(IPAddress.Parse(FakeSite.Ip6Short)));
        Assert.Null(AddressClass.Prefix(IPAddress.Loopback));
        Assert.Null(AddressClass.Prefix(IPAddress.IPv6Any));
    }

    [Fact]
    public void The_same_value_gets_the_same_token_with_the_same_key()
    {
        const string Line = "update from 203.0.113.26, serial SN-TEST-000111, mac 00:11:22:AA:BB:CC";

        string first = FakeSite.Redactor().HideText(Line);
        string second = FakeSite.Redactor().HideText(Line);

        Assert.Equal(first, second);
        AssertGone(first, FakeSite.PublicIp);
    }

    [Fact]
    public void Another_key_gives_other_tokens()
    {
        const string Line = "update from 203.0.113.26";
        var other = FakeSite.Begun(new DiagnosticsRedactor(FakeSite.Seed(), FakeSite.OtherKey(), hide: true, FakeSite.CommonWords()));

        string first = FakeSite.Redactor().HideText(Line);
        string second = other.HideText(Line);

        Assert.Matches("public-ip-[0-9a-f]{6}", first);
        Assert.Matches("public-ip-[0-9a-f]{6}", second);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void A_token_is_six_lower_hex_and_ignores_letter_case()
    {
        TokenKey key = FakeSite.Key();

        string hash = key.Hash6(SensitiveKind.Serial, FakeSite.Serial);

        Assert.Matches("^[0-9a-f]{6}$", hash);
        Assert.Equal(hash, key.Hash6(SensitiveKind.Serial, FakeSite.Serial.ToLowerInvariant()));
        Assert.NotEqual(hash, key.Hash6(SensitiveKind.Plate, FakeSite.Serial));
        Assert.NotEqual(hash, FakeSite.OtherKey().Hash6(SensitiveKind.Serial, FakeSite.Serial));
    }

    [Fact]
    public void Cameras_are_numbered_by_creation_order()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        Assert.Equal("Camera 1 went offline", redactor.HideText($"{FakeSite.BackGate} went offline"));
        Assert.Equal("Camera 3 went offline", redactor.HideText($"{FakeSite.AnnasPorch} went offline"));
        Assert.Equal("Camera 1", redactor.HideField("Camera", JsonValue.Create(FakeSite.BackGate))?.GetValue<string>());
        Assert.Equal("Camera 3", redactor.HideField("Camera", JsonValue.Create(FakeSite.AnnasPorch))?.GetValue<string>());
    }

    [Fact]
    public void An_unknown_string_property_is_hidden_and_numbers_pass()
    {
        var line = new JsonObject
        {
            ["t"] = "2026-12-08T10:00:00.000Z",
            ["l"] = "Information",
            ["c"] = "Bullseye.Control.Onvif",
            ["mt"] = "Device reported {DeviceName} with {Scope} after {Seconds} s on {Stream}",
            ["m"] = $"Device reported {FakeSite.DeviceName} with {FakeSite.Scope} after 12 s on main",
            ["p"] = new JsonObject
            {
                ["DeviceName"] = FakeSite.DeviceName,
                ["Scope"] = FakeSite.Scope,
                ["Seconds"] = 12,
                ["Stream"] = "main",
            },
        };

        JsonObject result = FakeSite.Redactor().HideLogLine(line);
        JsonObject p = result["p"]!.AsObject();

        string deviceName = p["DeviceName"]!.GetValue<string>();
        string scope = p["Scope"]!.GetValue<string>();
        AssertGone(deviceName, "Anna");
        AssertGone(deviceName, "Petrova");
        AssertGone(scope, "Krasnaya");

        // The message is rendered from the line's own properties, so what layer 1 hid there is hidden in it too.
        string message = result["m"]!.GetValue<string>();
        AssertGone(message, "Krasnaya");
        AssertGone(message, "Petrova");
        Assert.Equal(12, p["Seconds"]!.GetValue<int>());
        Assert.Equal("main", p["Stream"]!.GetValue<string>());
        Assert.Equal("2026-12-08T10:00:00.000Z", result["t"]!.GetValue<string>());
        Assert.Equal("Information", result["l"]!.GetValue<string>());
        Assert.Equal("Bullseye.Control.Onvif", result["c"]!.GetValue<string>());
        Assert.Equal(line["mt"]!.GetValue<string>(), result["mt"]!.GetValue<string>());
    }

    [Fact]
    public void A_camera_called_Error_keeps_the_log_readable()
    {
        var line = new JsonObject
        {
            ["t"] = "2026-12-08T10:00:00.000Z",
            ["l"] = "Warning",
            ["c"] = "Bullseye.Media.Session",
            ["mt"] = "Error while reading {Camera}",
            ["m"] = "Error while reading Error",
            ["p"] = new JsonObject { ["Camera"] = FakeSite.ErrorCamera },
        };

        JsonObject result = FakeSite.Redactor().HideLogLine(line);

        Assert.StartsWith("Error while reading", result["m"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("Error while reading {Camera}", result["mt"]!.GetValue<string>());
        Assert.Equal("Camera 2", result["p"]!["Camera"]!.GetValue<string>());
    }

    [Fact]
    public void With_hide_off_names_stay_but_secrets_go()
    {
        string result = FakeSite.Redactor(hide: false).HideText($"{FakeSite.BackGate}: opening {FakeSite.RtspUrl} failed");

        Assert.Contains(FakeSite.BackGate, result, StringComparison.Ordinal);
        Assert.Contains(FakeSite.LanIp, result, StringComparison.Ordinal);
        AssertGone(result, FakeSite.Password);
        AssertGone(result, FakeSite.Token);
    }

    [Fact]
    public void Counts_say_how_many_each_rule_replaced()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();

        redactor.BeginFile("logs/control.jsonl");
        redactor.HideText($"{FakeSite.BackGate} at {FakeSite.LanIp}, update from {FakeSite.PublicIp}");
        redactor.BeginFile("logs/media.jsonl");
        redactor.HideText($"plate {FakeSite.Plate}");

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> counts = redactor.Counts;
        Assert.Equal(3, counts["logs/control.jsonl"].Values.Sum());
        Assert.Equal(1, counts["logs/media.jsonl"].Values.Sum());

        IEnumerable<string> names = counts.Keys.Concat(counts.Values.SelectMany(rules => rules.Keys));
        string[] values = [.. FakeSite.FreeTextValues(), FakeSite.PublicIp];
        foreach (string name in names)
        {
            foreach (string value in values)
            {
                AssertGone(name, value);
            }
        }
    }

    [Fact]
    public void The_whole_fake_site_leaves_no_trace()
    {
        DiagnosticsRedactor redactor = FakeSite.Redactor();
        List<JsonObject> lines = WholeSiteLines();
        Assert.Equal(50, lines.Count);

        var output = new List<string>();
        var written = new List<string>();
        var fieldValues = new List<string>();
        foreach (JsonObject line in lines)
        {
            JsonObject result = redactor.HideLogLine(line);
            output.Add(result.ToJsonString(Unescaped));
            written.Add(result.ToJsonString());
            if (result["p"] is JsonObject p)
            {
                fieldValues.AddRange(p.Select(pair => pair.Value?.ToString() ?? string.Empty));
            }
        }

        string all = string.Join('\n', output);
        string[] traces =
        [
            .. FakeSite.FreeTextValues(),
            // "Petrova" and "Krasnaya" also come from DeviceName and Scope, which no seed holds: a line's own property values
            // hidden by field are hidden in its message and exception text too.
            "Anna", "Petrova", "Krasnaya", "kowalski", FakeSite.PathUser,
            FakeSite.Password, FakeSite.Token, "admin",
            FakeSite.LanIp, FakeSite.PublicIp, "192.168.", "2001:db8", "c0c:1234", "fe80::",
            FakeSite.MacColons, FakeSite.MacDashes, FakeSite.MacDots, "22:aa", "22-aa", "22aa",
            "Porch", "Side Path", "SN-TEST",
        ];
        foreach (string trace in traces)
        {
            AssertGone(all, trace);
        }

        // The scan finds nothing in the output, as read and as a plain JSON writer writes it, so no file is left out.
        var scan = new LeakScan(FakeSite.Seed(), FakeSite.CommonWords());
        Assert.Empty(scan.Find(all));
        Assert.Empty(scan.Find(string.Join('\n', written)));

        // A seeded value that is a common word ("Error") stays in the log's own words; it must still go from every field.
        foreach (string value in FakeSite.FieldOnlyValues())
        {
            Assert.DoesNotContain(fieldValues, field => field.Contains(value, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>50 log lines that carry every fake-site value in messages, properties and exception text.</summary>
    private static List<JsonObject> WholeSiteLines()
    {
        (string Template, string Key, string Value)[] facts =
        [
            ("Camera {Camera} connected from {Host}", "Camera", FakeSite.BackGate),
            ("Error while reading {Camera}", "Camera", FakeSite.ErrorCamera),
            ("Camera {Camera} connected from {Host}", "Camera", FakeSite.AnnasPorch),
            ("Motion in {Zone}", "Zone", FakeSite.Zone),
            ("Signed in as {User}", "User", FakeSite.User),
            ("Mail to {Email} failed", "Email", FakeSite.Email),
            ("Face matched {Person}", "Person", FakeSite.Person),
            ("Plate read {Plate}", "Plate", FakeSite.Plate),
            ("Adopted device {Serial}", "Serial", FakeSite.Serial),
            ("Device mac {Mac}", "Mac", FakeSite.MacColons),
            ("Device mac {Mac}", "Mac", FakeSite.MacDashes.ToUpperInvariant()),
            ("Device mac {Mac}", "Mac", FakeSite.MacDots),
            ("Peer {Host} closed", "Host", FakeSite.LanIp),
            ("Update from {Host}", "Host", FakeSite.PublicIp),
            ("Peer {Host} closed", "Host", FakeSite.Ip6Short),
            ("Peer {Host} closed", "Host", FakeSite.Ip6Long.ToUpperInvariant()),
            ("Bound to {Host}", "Host", FakeSite.Ip6LinkLocal),
            ("Peer {Host} closed", "Host", FakeSite.Ip6WithPort),
            ("Peer {Host} closed", "Host", FakeSite.Ip4Mapped),
            ("Recording to {Path} stopped", "Path", FakeSite.LinuxPath),
            ("Recording to {Path} stopped", "Path", FakeSite.MacPath),
            ("Recording to {Path} stopped", "Path", FakeSite.WindowsPath),
            ("Opening {Url} failed", "Url", FakeSite.RtspUrl),
            ("Device reported {DeviceName}", "DeviceName", FakeSite.DeviceName),
            ("Device scope {Scope}", "Scope", FakeSite.Scope),
        ];

        var lines = new List<JsonObject>();
        for (int i = 0; i < 50; i++)
        {
            (string template, string key, string value) = facts[i % facts.Length];
            string spelled = i % 2 == 0 ? value : value.ToLowerInvariant();
            string message = Regex.Replace(template, @"\{[^}]*\}", spelled);
            var line = new JsonObject
            {
                ["t"] = $"2026-12-08T10:00:{i:00}.000Z",
                ["l"] = "Warning",
                ["c"] = "Bullseye.Media.Session",
                ["e"] = 1000 + i,
                ["mt"] = template,
                ["m"] = message,
                ["p"] = new JsonObject { [key] = spelled, ["Stream"] = "main", ["Seconds"] = i },
            };
            if (i % 3 == 0)
            {
                line["x"] = new JsonObject
                {
                    ["type"] = "System.IO.IOException",
                    ["text"] = $"System.IO.IOException: {message} ({FakeSite.RtspUrl}, {FakeSite.DeviceName})\n   at {FakeSite.LinuxPath}/Session.cs:line 42",
                };
            }

            lines.Add(line);
        }

        return lines;
    }
}
