using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Updates;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Which release the version check offers: the newest above the running version on the chosen channel, from
/// GitHub's list of releases. Drafts, tags that are not versions (the detector model's <c>models-&lt;date&gt;</c>) and, on stable,
/// prereleases are never offered.
/// </summary>
public sealed class ReleaseFeedTests
{
    private static ProductVersion V(string text) => ProductVersion.TryParse(text, out ProductVersion version) ? version : throw new ArgumentException(text);

    private static GitHubRelease R(string tag, bool prerelease = false, bool draft = false) => new(tag, draft, prerelease);

    // Staging builds count up on the patch after the newest release, so the numbers order them, and the next release is above them all.
    [Fact]
    public void StagingTakesTheNewestBuildThenTheReleaseThatFollowsIt()
    {
        GitHubRelease[] builds = [R("v0.1.1-staging.9", prerelease: true), R("v0.1.1-staging.10", prerelease: true), R("v0.1.0")];

        Assert.Equal("v0.1.1-staging.10", ReleaseFeed.Pick(builds, V("0.1.0"), UpdateChannel.Staging)?.Tag);
        Assert.Null(ReleaseFeed.Pick(builds, V("0.1.0"), UpdateChannel.Stable));
        Assert.Equal("v0.1.1", ReleaseFeed.Pick([.. builds, R("v0.1.1")], V("0.1.1-staging.10"), UpdateChannel.Staging)?.Tag);
    }

    // Back on stable, a server on a staging build waits for the release above it: it is never offered the older one.
    [Fact]
    public void StableNeverOffersAStagingServerAnOlderRelease()
    {
        Assert.Null(ReleaseFeed.Pick([R("v0.1.0")], V("0.1.1-staging.10"), UpdateChannel.Stable));
        Assert.Equal("v0.2.0", ReleaseFeed.Pick([R("v0.1.0"), R("v0.2.0")], V("0.1.1-staging.10"), UpdateChannel.Stable)?.Tag);
    }

    [Fact]
    public void StableSkipsPrerelease()
    {
        GitHubRelease? picked = ReleaseFeed.Pick([R("v0.3.0-rc.1", prerelease: true), R("v0.2.0"), R("v0.1.0")], V("0.1.0+abc"), UpdateChannel.Stable);

        Assert.Equal("v0.2.0", picked?.Tag);
    }

    [Fact]
    public void StableSkipsAPrereleaseTagEvenWhenGitHubDoesNotMarkIt()
    {
        GitHubRelease? picked = ReleaseFeed.Pick([R("v0.3.0-beta.2"), R("v0.2.0")], V("0.1.0"), UpdateChannel.Stable);

        Assert.Equal("v0.2.0", picked?.Tag);
    }

    [Fact]
    public void BetaTakesNewestIncludingRc()
    {
        GitHubRelease? picked = ReleaseFeed.Pick([R("v0.2.0"), R("v0.3.0-rc.2", prerelease: true), R("v0.3.0-rc.10", prerelease: true)], V("0.2.0"), UpdateChannel.Staging);

        Assert.Equal("v0.3.0-rc.10", picked?.Tag);
    }

    [Fact]
    public void BetaTakesAReleaseAboveItsPrereleases()
    {
        GitHubRelease? picked = ReleaseFeed.Pick([R("v0.3.0-rc.2", prerelease: true), R("v0.3.0")], V("0.3.0-rc.1"), UpdateChannel.Staging);

        Assert.Equal("v0.3.0", picked?.Tag);
    }

    [Fact]
    public void NothingAboveRunningReturnsNull()
    {
        Assert.Null(ReleaseFeed.Pick([R("v0.2.0"), R("v0.1.0")], V("0.2.0+deadbeef"), UpdateChannel.Stable));
        Assert.Null(ReleaseFeed.Pick([R("v0.2.0-rc.1", prerelease: true)], V("0.2.0"), UpdateChannel.Staging));
        Assert.Null(ReleaseFeed.Pick([], V("0.1.0"), UpdateChannel.Staging));
    }

    [Fact]
    public void DraftsIgnored()
    {
        GitHubRelease? picked = ReleaseFeed.Pick([R("v0.5.0", draft: true), R("v0.2.0")], V("0.1.0"), UpdateChannel.Staging);

        Assert.Equal("v0.2.0", picked?.Tag);
    }

    [Fact]
    public void MalformedTagIgnored()
    {
        GitHubRelease? picked = ReleaseFeed.Pick(
            [R("models-2026-11-01"), R("v9"), R("v1.0.0.0"), R("0.9.0"), R("v01.0.0"), R("v2.0.0+build"), R("v0.2.0")], V("0.1.0"), UpdateChannel.Staging);

        Assert.Equal("v0.2.0", picked?.Tag);
    }

    [Fact]
    public void TheListIsReadForTagsDraftsAndPrereleasesOnly()
    {
        const string Json = """
            [
              {"tag_name": "v0.2.0", "draft": false, "prerelease": false, "body": "notes", "assets": [{"browser_download_url": "https://elsewhere.example/x"}]},
              {"tag_name": "v0.3.0-rc.1", "draft": false, "prerelease": true},
              {"tag_name": 7, "draft": false, "prerelease": false},
              {"draft": true},
              "not a release"
            ]
            """;

        Assert.Equal([R("v0.2.0"), R("v0.3.0-rc.1", prerelease: true)], ReleaseFeed.ParseReleases(Json));
    }

    [Fact]
    public void ReleaseJsonIsReadAndUpdaterDigestMayBeNull()
    {
        const string Json = """
            {"version": "0.2.0", "channel": "stable", "published": "2026-12-01T00:00:00Z", "image": "ghcr.io/example/bullseye",
             "digest": "sha256:aa", "updaterDigest": null, "minUpgradeFrom": "0.1.0", "compose": 1, "schemas": {"control": 31, "index": 1},
             "contracts": {"api": "v1", "mediaControl": 1, "aiHost": 1}, "breaking": false, "notes": "https://elsewhere.example/notes"}
            """;

        ReleaseSummary facts = ReleaseSummary.Parse(Json);

        Assert.Equal((V("0.2.0"), 1, false, V("0.1.0")), (facts.Version, facts.Compose, facts.Breaking, facts.MinUpgradeFrom));
    }

    [Fact]
    public void ReleaseJsonWithoutItsFactsIsRefused()
    {
        Assert.Throws<FormatException>(() => ReleaseSummary.Parse("""{"version": "0.2.0", "compose": 1, "breaking": false}"""));
        Assert.Throws<FormatException>(() => ReleaseSummary.Parse("""{"version": "two", "compose": 1, "breaking": false, "minUpgradeFrom": "0.1.0"}"""));
        Assert.Throws<FormatException>(() => ReleaseSummary.Parse("not json"));
    }

    [Fact]
    public void TheNotesLinkIsOursAndTheManifestIsTheReleaseAsset()
    {
        Assert.Equal("https://github.com/Homosanians/bullseye/releases/tag/v0.2.0", ReleaseFeed.NotesUrl("v0.2.0"));
        Assert.Equal("https://github.com/Homosanians/bullseye/releases/download/v0.2.0/release.json", ReleaseFeed.ManifestUrl("v0.2.0"));
    }
}
