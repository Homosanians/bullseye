using System.Globalization;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Updates;

/// <summary>
/// The release offered (<c>available</c> in <c>GET updates</c>): its version, its notes on GitHub, whether it is breaking, and whether
/// <b>Update now</b> may install it (<paramref name="OneClick"/>). When it may not, <paramref name="ManualReason"/> says why:
/// <c>breaking</c>, <c>compose</c> (another compose contract than the installed one, or none known), <c>min-upgrade-from</c> (an older
/// release must be installed first) or <c>updater-absent</c>.
/// </summary>
public sealed record UpdateOfferModel(string Version, string Notes, bool Breaking, bool OneClick, string? ManualReason, DateTimeOffset? Published = null);

/// <summary>Whether a release may be installed with one click, and the steps to install it by hand (spec D2-a, D2-b step 1, D6).</summary>
public static class UpdateOffer
{
    /// <summary>
    /// One click only when the updater is there, the release has the installed compose contract, is not breaking, and its
    /// <c>minUpgradeFrom</c> is at or below the running version. The reasons are checked in that order of weight: a breaking release first.
    /// </summary>
    public static UpdateOfferModel Of(AvailableRelease release, ProductVersion running, int? installedCompose, bool updaterPresent)
    {
        ArgumentNullException.ThrowIfNull(release);
        ReleaseSummary facts = release.Facts;
        string? reason =
            facts.Breaking ? "breaking"
            : installedCompose != facts.Compose ? "compose"
            : facts.MinUpgradeFrom > (running with { Commit = null }) ? "min-upgrade-from"
            : !updaterPresent ? "updater-absent"
            : null;
        return new UpdateOfferModel(VersionOf(facts), ReleaseFeed.NotesUrl(release.Tag), facts.Breaking, reason is null, reason, facts.Published);
    }

    /// <summary>
    /// What to do by hand: for a release with the installed compose contract, the line for <c>.env</c> and the two commands; for a breaking
    /// one or one with another contract, its Upgrade notes. No path of this server is named.
    /// </summary>
    public static string ManualSteps(AvailableRelease release, int? installedCompose)
    {
        ArgumentNullException.ThrowIfNull(release);
        string version = VersionOf(release.Facts);
        if (release.Facts.Breaking || installedCompose != release.Facts.Compose)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Bullseye {version} changes the compose file or .env. Follow the Upgrade notes in its release notes: {ReleaseFeed.NotesUrl(release.Tag)}");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"# In .env, beside docker-compose.yml:\nBULLSEYE_VERSION={version}\n# Then, in that folder:\ndocker compose pull\ndocker compose up --detach");
    }

    private static string VersionOf(ReleaseSummary facts) => facts.Version.ToString();
}
