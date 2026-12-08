using System.Text.RegularExpressions;
using Bullseye.Diagnostics.Redaction;

namespace Bullseye.Tests.Unit.Diagnostics.Redaction;

/// <summary>
/// A made-up site for the redaction tests: every value here is invented and used nowhere else. Data only; the seed,
/// key and redactor are built inside each test so that a missing implementation fails the test, not its discovery.
/// </summary>
internal static class FakeSite
{
    public const string BackGate = "Back Gate";
    public const string ErrorCamera = "Error";
    public const string AnnasPorch = "Anna's Porch";
    public const string Zone = "Side Path Left";
    public const string User = "tester.kowalski";
    public const string Email = "tester@example.test";
    public const string Person = "Anna Petrova";
    public const string Plate = "A123BC77";
    public const string Serial = "SN-TEST-000111";

    public const string MacColons = "00:11:22:AA:BB:CC";
    public const string MacDashes = "00-11-22-aa-bb-cd";
    public const string MacDots = "0011.22aa.bbce";

    public const string LanIp = "192.168.77.21";
    public const string PublicIp = "203.0.113.26";

    public const string Ip6Short = "2001:db8:c0c:1234::1";
    public const string Ip6Long = "2001:db8:c0c:1234:0:0:0:1";
    public const string Ip6LinkLocal = "fe80::1%eth0";
    public const string Ip6WithPort = "[2001:db8:c0c:1234::1]:554";
    public const string Ip4Mapped = "::ffff:192.168.77.21";

    /// <summary>The user name in the paths below.</summary>
    public const string PathUser = "tester";
    public const string LinuxPath = "/home/tester/clips";
    public const string MacPath = "/Users/tester/x";
    public const string WindowsPath = @"C:\Users\tester\x";

    public const string Password = "Yw8jx2m";
    public const string Token = "Q9zzK1";
    public const string RtspUrl = "rtsp://admin:Yw8jx2m@192.168.77.21:554/stream1?token=Q9zzK1&user=admin";

    /// <summary>What a camera reports about itself; it never reaches the database.</summary>
    public const string DeviceName = "Anna Petrova's Cam";
    public const string Scope = "onvif://www.onvif.org/location/Krasnaya_7";

    /// <summary>A few real log templates.</summary>
    public static readonly string[] Templates =
    [
        "Session ended: {Reason}",
        "Error while reading {Camera}",
        "Camera {Camera} connected from {Host}",
        "Recording to {Path} stopped",
    ];

    /// <summary>The common words: here only the words of <see cref="Templates"/>, without the holes.</summary>
    public static string[] CommonWords() =>
        Templates
            .SelectMany(t => Regex.Replace(t, @"\{[^}]*\}", " ").Split([' ', ':'], StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The values the database holds, in creation order.</summary>
    public static RedactionSeed Seed()
    {
        var seed = new RedactionSeed();
        seed.Add(SensitiveKind.Camera, BackGate, 1);
        seed.Add(SensitiveKind.Camera, ErrorCamera, 2);
        seed.Add(SensitiveKind.Camera, AnnasPorch, 3);
        seed.Add(SensitiveKind.Zone, Zone, 1);
        seed.Add(SensitiveKind.User, User, 1);
        seed.Add(SensitiveKind.Email, Email, 1);
        seed.Add(SensitiveKind.Person, Person, 1);
        seed.Add(SensitiveKind.Plate, Plate, 1);
        seed.Add(SensitiveKind.Serial, Serial, 1);
        seed.Add(SensitiveKind.Mac, MacColons, 1);
        seed.Add(SensitiveKind.Address, LanIp, 1);
        return seed;
    }

    /// <summary>The seeded values that are not common words, so free text can be checked for them.</summary>
    public static string[] FreeTextValues() =>
        [BackGate, AnnasPorch, Zone, User, Email, Person, Plate, Serial, MacColons, LanIp];

    /// <summary>The seeded values that are common words, checked in fields only.</summary>
    public static string[] FieldOnlyValues() => [ErrorCamera];

    public static TokenKey Key() => new(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray());

    public static TokenKey OtherKey() => new(Enumerable.Range(0, 32).Select(i => (byte)(200 - i)).ToArray());

    /// <summary>A redactor over the fake site, counting under a test file.</summary>
    public static DiagnosticsRedactor Redactor(bool hide = true) => Begun(new DiagnosticsRedactor(Seed(), Key(), hide, CommonWords()));

    /// <summary>Begins a test file on <paramref name="redactor"/>, as a bundle does before it hides anything.</summary>
    public static DiagnosticsRedactor Begun(DiagnosticsRedactor redactor)
    {
        redactor.BeginFile("test.jsonl");
        return redactor;
    }
}
