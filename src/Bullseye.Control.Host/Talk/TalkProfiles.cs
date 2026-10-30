using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bullseye.Control.Host.Talk;

/// <summary>
/// The read that says whether a camera of a talk profile has an audio output: an HTTP GET of <paramref name="Path"/> (with its query) on the
/// camera's own web address, whose answer holds the number of outputs in the first group of <paramref name="CountPattern"/>.
/// </summary>
public sealed record TalkOutputRead(string Path, string CountPattern);

/// <summary>Where a camera of a talk profile takes the voice: an HTTP POST of <paramref name="Path"/>, the body of type <paramref name="ContentType"/>.</summary>
public sealed record TalkEndpoint(string Path, string ContentType);

/// <summary>
/// A maker's HTTP audio API (Phase 1e, talk), one entry of <c>talk-profiles.json</c>. <paramref name="Api"/> is the name the facts carry
/// (<c>vendorApi</c>), <paramref name="Label"/> the words the camera panel shows ("Talk: supported (Dahua audio API)"),
/// <paramref name="Manufacturers"/> the names a camera's ONVIF manufacturer is matched against (ignoring case, as a part of it).
/// <paramref name="Codec"/> and <paramref name="SampleRate"/> (Hz) are what the camera takes. <paramref name="Simulator"/> names the
/// CameraSim camera that answers as such a camera does, which every profile must have (the build check).
/// </summary>
public sealed record TalkProfile(
    string Api,
    string Label,
    IReadOnlyList<string> Manufacturers,
    TalkOutputRead OutputRead,
    TalkEndpoint Talk,
    string Codec,
    int SampleRate,
    string Simulator)
{
    /// <summary>True when this profile is for a camera whose ONVIF manufacturer is <paramref name="manufacturer"/>.</summary>
    public bool Matches(string? manufacturer) =>
        !string.IsNullOrWhiteSpace(manufacturer)
        && Manufacturers.Any(name => manufacturer.Contains(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// How many audio outputs the answer to <see cref="OutputRead"/> says the camera has; null when the answer does not say (the pattern
    /// finds nothing, or no number). Only the first 4 KB of the answer is looked at.
    /// </summary>
    public int? OutputCount(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        string head = answer.Length > MaxAnswerChars ? answer[..MaxAnswerChars] : answer;
        Match found = new Regex(OutputRead.CountPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)).Match(head);
        return found.Success && found.Groups.Count > 1
            && int.TryParse(found.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int count)
            ? count
            : null;
    }

    /// <summary>The most of an answer to the output read that is looked at.</summary>
    public const int MaxAnswerChars = 4096;

    /// <summary>
    /// True for a plain absolute path, with its query, on the camera's own address: it starts with one '/', and holds no scheme, no
    /// authority (<c>//host</c>) and no backslash, so that put after the camera's address it can never name another host.
    /// </summary>
    public static bool IsPlainPath(string? path) =>
        !string.IsNullOrEmpty(path)
        && path[0] == '/'
        && !path.StartsWith("//", StringComparison.Ordinal)
        && !path.Contains('\\', StringComparison.Ordinal)
        && !path.Contains("://", StringComparison.Ordinal)
        && !path.Any(char.IsControl)
        && Uri.TryCreate(new Uri("http://192.0.2.1"), path, out Uri? joined)
        && joined.Host == "192.0.2.1";
}

/// <summary>
/// The talk profiles that ship with the box (<c>talk-profiles.json</c>, embedded in this assembly): the makers' HTTP audio APIs a camera
/// without an ONVIF backchannel may take the voice by. Data, so that a fix to an endpoint needs no change of code.
/// </summary>
public sealed class TalkProfiles(IReadOnlyList<TalkProfile> profiles)
{
    private const string ResourceName = "talk-profiles.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public IReadOnlyList<TalkProfile> Profiles { get; } = profiles ?? throw new ArgumentNullException(nameof(profiles));

    /// <summary>The profiles in the order the file lists them that match the camera's manufacturer.</summary>
    public IEnumerable<TalkProfile> For(string? manufacturer) => Profiles.Where(profile => profile.Matches(manufacturer));

    /// <summary>The profile of an API name, or null.</summary>
    public TalkProfile? Named(string? api) => Profiles.FirstOrDefault(profile => string.Equals(profile.Api, api, StringComparison.Ordinal));

    /// <summary>Reads the built-in profiles. The file is part of the build, so one that cannot be read is a defect and throws.</summary>
    public static TalkProfiles Builtin()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The talk profiles are not part of this build.");
        return Load(stream);
    }

    /// <summary>Reads profiles written as <c>talk-profiles.json</c> is.</summary>
    /// <exception cref="InvalidOperationException">The text is not a list of whole profiles.</exception>
    public static TalkProfiles Load(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        File file;
        try
        {
            file = JsonSerializer.Deserialize<File>(json, Json) ?? throw new InvalidOperationException("The talk profiles are empty.");
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException("The talk profiles cannot be read.", error);
        }

        return new TalkProfiles(file.Profiles ?? []);
    }

    /// <summary>
    /// The build check: what is wrong with these profiles, each in words; empty when nothing is. Every profile names its fields, a pattern
    /// that compiles, and a simulator variant from <paramref name="simulatorVariants"/> (the CameraSim cameras that answer as a camera of
    /// that API does), so that no API ships that the tests never ran against.
    /// </summary>
    public IReadOnlyList<string> Problems(IReadOnlyCollection<string> simulatorVariants)
    {
        ArgumentNullException.ThrowIfNull(simulatorVariants);
        var problems = new List<string>();
        foreach (TalkProfile profile in Profiles)
        {
            string name = string.IsNullOrWhiteSpace(profile.Api) ? "a profile with no api" : $"the {profile.Api} profile";
            if (string.IsNullOrWhiteSpace(profile.Api) || string.IsNullOrWhiteSpace(profile.Label) || profile.Manufacturers is not { Count: > 0 }
                || profile.OutputRead is null || profile.Talk is null || string.IsNullOrWhiteSpace(profile.Codec) || profile.SampleRate <= 0)
            {
                problems.Add($"{name} lacks one of api, label, manufacturers, outputRead, talk, codec and sampleRate.");
                continue;
            }

            if (!TalkProfile.IsPlainPath(profile.OutputRead.Path) || !TalkProfile.IsPlainPath(profile.Talk.Path))
            {
                problems.Add($"{name}: a path is not a plain path on the camera's own address (one '/' first, no scheme, no '//host').");
            }

            try
            {
                if (new Regex(profile.OutputRead.CountPattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)).GetGroupNumbers().Length < 2)
                {
                    problems.Add($"{name}: the count pattern has no group for the number.");
                }
            }
            catch (ArgumentException)
            {
                problems.Add($"{name}: the count pattern does not compile.");
            }

            if (string.IsNullOrWhiteSpace(profile.Simulator) || !simulatorVariants.Contains(profile.Simulator))
            {
                problems.Add($"{name} has no simulator variant: name a CameraSim talk camera that answers as such a camera does.");
            }
        }

        if (Profiles.GroupBy(profile => profile.Api, StringComparer.Ordinal).Any(group => group.Count() > 1))
        {
            problems.Add("Two profiles share an api name.");
        }

        return problems;
    }

    private sealed record File(IReadOnlyList<TalkProfile>? Profiles);
}
