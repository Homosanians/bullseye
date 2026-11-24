using Bullseye.Control.Host.Hosting;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ProductVersionTests
{
    [Fact]
    public void ParsesTagWithCommit()
    {
        Assert.True(ProductVersion.TryParse("v0.1.0+abc1234", out ProductVersion version));

        Assert.Equal(new ProductVersion(0, 1, 0, null, "abc1234"), version);
        Assert.Equal("0.1.0+abc1234", version.ToString());
    }

    [Fact]
    public void ParsesPrereleaseWithoutCommit()
    {
        Assert.True(ProductVersion.TryParse("0.1.0-rc.1", out ProductVersion version));

        Assert.Equal(new ProductVersion(0, 1, 0, "rc.1", null), version);
        Assert.Equal("0.1.0-rc.1", version.ToString());
    }

    // An image built without BULLSEYE_COMMIT: the Dockerfile's default commit is "unknown".
    [Fact]
    public void ParsesAnImageWithoutItsCommit()
    {
        Assert.True(ProductVersion.TryParse("0.0.0-dev+unknown", out ProductVersion version));

        Assert.Equal(new ProductVersion(0, 0, 0, "dev", "unknown"), version);
    }

    [Fact]
    public void PrereleaseSortsBelowRelease()
    {
        Assert.True(Parse("0.1.0-rc.1") < Parse("0.1.0"));
        Assert.True(Parse("0.1.0") > Parse("0.1.0-rc.1"));
        Assert.True(Parse("0.0.0-dev") < Parse("0.1.0-rc.1"));
    }

    [Fact]
    public void NumericPrereleasePartsCompareAsNumbers()
    {
        Assert.True(Parse("0.1.0-rc.2") < Parse("0.1.0-rc.10"));
        Assert.True(Parse("0.1.0-rc.1") < Parse("0.1.0-rc.beta"));
        Assert.True(Parse("0.1.0-rc") < Parse("0.1.0-rc.1"));
    }

    [Theory]
    [InlineData("1.2.3.4")]
    [InlineData("1.2")]
    [InlineData("01.2.3")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-rc..1")]
    [InlineData("1.2.3-01")]
    [InlineData("main")]
    [InlineData("")]
    public void RejectsFourPartsAndOtherNonSemVer(string text)
    {
        Assert.False(ProductVersion.TryParse(text, out _));
    }

    [Fact]
    public void CommitIgnoredInComparison()
    {
        ProductVersion one = Parse("0.1.0+abc1234");
        ProductVersion other = Parse("0.1.0+def5678");

        Assert.Equal(0, one.CompareTo(other));
        Assert.True(one <= other && one >= other);
    }

    // The test build passes no version, as a build without the Dockerfile's BULLSEYE_VERSION: it is the dev version, never 1.0.0.
    // The commit is git's (the SDK's SourceLink fills SourceRevisionId locally), so it is not asserted here.
    [Fact]
    public void A_build_without_a_version_reports_the_dev_version()
    {
        ProductVersion current = ProductVersion.Current;

        Assert.Equal((0, 0, 0, "dev"), (current.Major, current.Minor, current.Patch, current.Prerelease));
        Assert.StartsWith("0.0.0-dev", current.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(0, current.CompareTo(Parse("1.0.0")));
    }

    private static ProductVersion Parse(string text)
    {
        Assert.True(ProductVersion.TryParse(text, out ProductVersion version), text);
        return version;
    }
}
