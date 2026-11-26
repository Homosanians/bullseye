using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Updates;

/// <summary>One release in GitHub's list, as far as the version check reads it: its tag, and whether it is a draft or a prerelease.</summary>
public sealed record GitHubRelease(string Tag, bool Draft, bool Prerelease);

/// <summary>
/// Where the version check asks and which release it offers (release plumbing, Task 8; spec D2-a). Pure: the list is read and the release
/// picked here, the asking is <see cref="UpdateCheck"/>'s. It lives beside <see cref="ProductVersion"/> in the host, not in the domain.
/// </summary>
public static class ReleaseFeed
{
    /// <summary>The repository releases are published from (spec O1: one name, here and in <c>deploy/updater/updater.sh</c>).</summary>
    public const string Repository = "Homosanians/bullseye";

    /// <summary>The one list the check reads: the newest 30 releases, unauthenticated, well inside GitHub's 60 an hour.</summary>
    public const string ReleasesUrl = "https://api.github.com/repos/" + Repository + "/releases?per_page=30";

    /// <summary>
    /// The picked release's <c>release.json</c> asset. Made from the tag, never from a link in GitHub's answer, so the check only ever asks
    /// GitHub for this repository's own files.
    /// </summary>
    public static string ManifestUrl(string tag) => $"https://github.com/{Repository}/releases/download/{Uri.EscapeDataString(tag)}/release.json";

    /// <summary>The release's page on GitHub, its notes. Made from the tag, not read from <c>release.json</c>.</summary>
    public static string NotesUrl(string tag) => $"https://github.com/{Repository}/releases/tag/{Uri.EscapeDataString(tag)}";

    /// <summary>
    /// The releases in GitHub's answer, their tag and flags only; an entry without a string tag is left out. Anything that is not an array
    /// throws <see cref="FormatException"/>.
    /// </summary>
    public static IReadOnlyList<GitHubRelease> ParseReleases(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new FormatException("The list of releases is not a list.");
            }

            List<GitHubRelease> releases = [];
            foreach (JsonElement entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && entry.TryGetProperty("tag_name", out JsonElement tag) && tag.ValueKind == JsonValueKind.String)
                {
                    releases.Add(new GitHubRelease(tag.GetString()!, Flag(entry, "draft"), Flag(entry, "prerelease")));
                }
            }

            return releases;
        }
        catch (JsonException error)
        {
            throw new FormatException("The list of releases cannot be read.", error);
        }
    }

    /// <summary>
    /// The newest release above <paramref name="running"/> on <paramref name="channel"/>, or null. Only tags <c>vX.Y.Z[-pre]</c> count (a
    /// detector model's <c>models-&lt;date&gt;</c> does not); drafts never; <c>stable</c> leaves out prereleases, by GitHub's flag or by the
    /// tag's own <c>-pre</c>, and <c>beta</c> takes both.
    /// </summary>
    public static GitHubRelease? Pick(IReadOnlyList<GitHubRelease> releases, ProductVersion running, UpdateChannel channel)
    {
        ArgumentNullException.ThrowIfNull(releases);
        GitHubRelease? best = null;
        ProductVersion bestVersion = running;
        foreach (GitHubRelease release in releases)
        {
            if (release.Draft || !TryVersion(release.Tag, out ProductVersion version))
            {
                continue;
            }

            bool prerelease = release.Prerelease || version.Prerelease is not null;
            if ((channel == UpdateChannel.Stable && prerelease) || version <= bestVersion)
            {
                continue;
            }

            best = release;
            bestVersion = version;
        }

        return best;
    }

    /// <summary>A release tag's version: <c>v</c>, then <c>X.Y.Z[-pre]</c>, with no build metadata.</summary>
    public static bool TryVersion(string tag, out ProductVersion version)
    {
        version = default;
        return tag.StartsWith('v') && ProductVersion.TryParse(tag, out version) && version.Commit is null;
    }

    private static bool Flag(JsonElement entry, string name) => entry.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;
}

/// <summary>
/// What the check reads from a release's <c>release.json</c> (spec D2-d): its version, compose contract, whether it is breaking, and the
/// oldest version that may update to it. Every other key is left alone; <c>updaterDigest</c> may be null.
/// </summary>
public sealed record ReleaseSummary(ProductVersion Version, int Compose, bool Breaking, ProductVersion MinUpgradeFrom, DateTimeOffset? Published = null)
{
    /// <summary>Reads the facts; anything missing or of the wrong type throws <see cref="FormatException"/>.</summary>
    public static ReleaseSummary Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("release.json is not an object.");
            }

            bool breaking = root.TryGetProperty("breaking", out JsonElement flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? flag.GetBoolean()
                : throw new FormatException("release.json has no \"breaking\".");
            int compose = root.TryGetProperty("compose", out JsonElement contract) && contract.ValueKind == JsonValueKind.Number && contract.TryGetInt32(out int number)
                ? number
                : throw new FormatException("release.json has no \"compose\".");
            // When the release was made (Task 10: updates.min_age_days waits on it). Missing or not a time: unknown, never a failure.
            DateTimeOffset? published = root.TryGetProperty("published", out JsonElement date) && date.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(date.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTimeOffset at)
                ? at
                : null;
            return new ReleaseSummary(VersionAt(root, "version"), compose, breaking, VersionAt(root, "minUpgradeFrom"), published);
        }
        catch (JsonException error)
        {
            throw new FormatException("release.json cannot be read.", error);
        }
    }

    private static ProductVersion VersionAt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            && ProductVersion.TryParse(value.GetString(), out ProductVersion version) && version.Commit is null
            ? version
            : throw new FormatException($"release.json has no version \"{name}\".");
}
