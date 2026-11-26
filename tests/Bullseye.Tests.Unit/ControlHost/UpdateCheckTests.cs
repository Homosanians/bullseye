using System.Net;
using System.Text;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Updates;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The version check (release plumbing, Task 8): on by default, it reads GitHub's list of releases and the picked
/// release's <c>release.json</c>, and sends nothing about the server but a plain User-Agent with its version. Off sends nothing at all.
/// A failure is quiet and keeps what the last good check found; a private repository or a release with no <c>release.json</c> (404, 401)
/// is "no information", not an error; a rate limit keeps the usual schedule and a network failure backs off up to it.
/// </summary>
public sealed class UpdateCheckTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static ProductVersion V(string text) => ProductVersion.TryParse(text, out ProductVersion version) ? version : throw new ArgumentException(text);

    internal static string ListJson(params (string Tag, bool Prerelease)[] releases) =>
        "[" + string.Join(",", releases.Select(release => $$"""{"tag_name":"{{release.Tag}}","draft":false,"prerelease":{{(release.Prerelease ? "true" : "false")}}}""")) + "]";

    internal static string ManifestJson(string version, int compose = 1, bool breaking = false, string minUpgradeFrom = "0.1.0") => $$"""
        {"version":"{{version}}","channel":"stable","published":"2026-12-01T00:00:00Z","image":"ghcr.io/example/bullseye","digest":"sha256:aa",
         "updaterDigest":null,"minUpgradeFrom":"{{minUpgradeFrom}}","compose":{{compose}},"schemas":{"control":31,"index":1},
         "contracts":{"api":"v1","mediaControl":1,"aiHost":1},"breaking":{{(breaking ? "true" : "false")}},"notes":"https://elsewhere.example/n"}
        """;

    /// <summary>GitHub as the check sees it: the list and each release's release.json, or a status or a failure for every request.</summary>
    internal sealed class FakeGitHub : HttpMessageHandler, IHttpClientFactory
    {
        private readonly List<HttpRequestMessage> _requests = [];

        public string List { get; set; } = ListJson(("v0.2.0", false), ("v0.1.0", false));

        public Dictionary<string, string> Manifests { get; } = new(StringComparer.Ordinal) { ["v0.2.0"] = ManifestJson("0.2.0") };

        public HttpStatusCode? Status { get; set; }

        public bool Unreachable { get; set; }

        public IReadOnlyList<HttpRequestMessage> Requests
        {
            get
            {
                lock (_requests)
                {
                    return [.. _requests];
                }
            }
        }

        public HttpClient CreateClient(string name)
        {
            Assert.Equal(UpdateCheck.ClientName, name);
            return new HttpClient(this, disposeHandler: false);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_requests)
            {
                _requests.Add(request);
            }

            if (Unreachable)
            {
                throw new HttpRequestException("No route to host");
            }

            if (Status is { } status)
            {
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("""{"message":"no"}""") });
            }

            string url = request.RequestUri!.AbsoluteUri;
            string? body = url == ReleaseFeed.ReleasesUrl
                ? List
                : Manifests.Where(pair => ReleaseFeed.ManifestUrl(pair.Key) == url).Select(pair => pair.Value).FirstOrDefault();
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    internal sealed class KeptLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Text)> _lines = [];

        public IReadOnlyList<(LogLevel Level, string Text)> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class Rig
    {
        public FakeGitHub GitHub { get; } = new();

        public ManualTimeProvider Time { get; } = new(Start);

        public KeptLogger Logger { get; } = new();

        public UpdateCheckSettings Settings { get; set; } = new(true, UpdateChannel.Stable, TimeSpan.FromHours(24));

        public UpdateCheck Check { get; }

        public Rig(string running = "0.1.0+abc1234")
        {
            Check = new UpdateCheck(GitHub, () => Settings, Time, Logger, V(running));
        }
    }

    [Fact]
    public async Task DisabledSendsNoRequest()
    {
        Rig rig = new() { Settings = new UpdateCheckSettings(false, UpdateChannel.Beta, TimeSpan.FromHours(1)) };

        TimeSpan next = await rig.Check.RunOnceAsync(CancellationToken.None);
        CheckNowOutcome now = await rig.Check.CheckNowAsync(CancellationToken.None);

        Assert.Empty(rig.GitHub.Requests);
        Assert.Equal(CheckNowOutcome.Off, now);
        Assert.True(next > TimeSpan.Zero);
        Assert.Null(rig.Check.Snapshot.LastCheck);
        Assert.Null(rig.Check.Snapshot.Available);
    }

    [Fact]
    public async Task RequestCarriesNoIdentity()
    {
        Rig rig = new();

        await rig.Check.RunOnceAsync(CancellationToken.None);

        Assert.Equal([ReleaseFeed.ReleasesUrl, ReleaseFeed.ManifestUrl("v0.2.0")], rig.GitHub.Requests.Select(request => request.RequestUri!.AbsoluteUri));
        Assert.Equal("https://api.github.com/repos/Homosanians/bullseye/releases?per_page=30", ReleaseFeed.ReleasesUrl);
        foreach (HttpRequestMessage request in rig.GitHub.Requests)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);

            // A plain User-Agent with the version and nothing else: no commit, no site id, no cookie, no token.
            Assert.Equal("Bullseye/0.1.0", Assert.Single(request.Headers.GetValues("User-Agent")));
            Assert.Subset(
                new HashSet<string>(["User-Agent", "Accept", "X-GitHub-Api-Version"], StringComparer.OrdinalIgnoreCase),
                request.Headers.Select(header => header.Key).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }

        using SocketsHttpHandler handler = UpdateCheck.CreateHandler();
        Assert.False(handler.UseCookies);
        Assert.Null(handler.Credentials);
        Assert.Equal(ReleaseSummary.Parse(UpdateCheckTests.ManifestJson("0.2.0")).Version, rig.Check.Snapshot.Available?.Facts.Version);
        Assert.Equal("v0.2.0", rig.Check.Snapshot.Available?.Tag);
        Assert.Equal((Start, CheckResult.Ok), (rig.Check.Snapshot.LastCheck, rig.Check.Snapshot.Result));
    }

    [Fact]
    public async Task TheBetaChannelIsAskedOnlyWhenChosen()
    {
        Rig rig = new();
        rig.GitHub.List = ListJson(("v0.3.0-rc.1", true), ("v0.2.0", false));
        rig.GitHub.Manifests["v0.3.0-rc.1"] = ManifestJson("0.3.0-rc.1");

        await rig.Check.RunOnceAsync(CancellationToken.None);
        Assert.Equal("v0.2.0", rig.Check.Snapshot.Available?.Tag);

        rig.Settings = rig.Settings with { Channel = UpdateChannel.Beta };
        rig.Time.Advance(TimeSpan.FromHours(25));
        await rig.Check.RunOnceAsync(CancellationToken.None);
        Assert.Equal("v0.3.0-rc.1", rig.Check.Snapshot.Available?.Tag);
    }

    [Fact]
    public async Task FailureIsQuietAndKeepsLastGood()
    {
        Rig rig = new();
        await rig.Check.RunOnceAsync(CancellationToken.None);

        rig.GitHub.Unreachable = true;
        for (int i = 0; i < 3; i++)
        {
            rig.Time.Advance(TimeSpan.FromHours(1));
            await rig.Check.RunOnceAsync(CancellationToken.None);
        }

        UpdateCheckSnapshot snapshot = rig.Check.Snapshot;
        Assert.Equal("v0.2.0", snapshot.Available?.Tag);
        Assert.Equal(CheckResult.Failed, snapshot.Result);
        Assert.Equal(Start.AddHours(3), snapshot.LastCheck);

        // Said once when the check starts failing, never an error, and nothing for the failures after it.
        Assert.Single(rig.Logger.Lines, line => line.Level == LogLevel.Warning);
        Assert.DoesNotContain(rig.Logger.Lines, line => line.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task APrivateRepositoryOrAReleaseWithoutReleaseJsonIsNoInformation()
    {
        Rig rig = new();
        rig.GitHub.Status = HttpStatusCode.NotFound;

        TimeSpan next = await rig.Check.RunOnceAsync(CancellationToken.None);
        rig.GitHub.Status = HttpStatusCode.Unauthorized;
        await rig.Check.RunOnceAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.FromHours(24), next);
        Assert.Equal((CheckResult.NoInfo, (AvailableRelease?)null), (rig.Check.Snapshot.Result, rig.Check.Snapshot.Available));
        Assert.DoesNotContain(rig.Logger.Lines, line => line.Level >= LogLevel.Warning);

        rig.GitHub.Status = null;
        rig.GitHub.Manifests.Clear();
        await rig.Check.RunOnceAsync(CancellationToken.None);
        Assert.Equal((CheckResult.NoInfo, (AvailableRelease?)null), (rig.Check.Snapshot.Result, rig.Check.Snapshot.Available));
    }

    [Fact]
    public async Task ComposeContractChangeIsManualOnly()
    {
        AvailableRelease release = new("v0.2.0", ReleaseSummary.Parse(ManifestJson("0.2.0", compose: 2)));

        UpdateOfferModel other = UpdateOffer.Of(release, V("0.1.0"), installedCompose: 1, updaterPresent: true);
        UpdateOfferModel unknown = UpdateOffer.Of(release, V("0.1.0"), installedCompose: null, updaterPresent: true);
        UpdateOfferModel same = UpdateOffer.Of(release, V("0.1.0"), installedCompose: 2, updaterPresent: true);

        Assert.Equal((false, "compose"), (other.OneClick, other.ManualReason));
        Assert.Equal((false, "compose"), (unknown.OneClick, unknown.ManualReason));
        Assert.Equal((true, (string?)null), (same.OneClick, same.ManualReason));
        Assert.Equal(("0.2.0", "https://github.com/Homosanians/bullseye/releases/tag/v0.2.0"), (same.Version, same.Notes));
    }

    [Fact]
    public void ABreakingReleaseAMinimumAboveRunningAndNoUpdaterAreManualOnly()
    {
        UpdateOfferModel breaking = UpdateOffer.Of(new AvailableRelease("v0.2.0", ReleaseSummary.Parse(ManifestJson("0.2.0", breaking: true))), V("0.1.0"), 1, true);
        UpdateOfferModel minimum = UpdateOffer.Of(new AvailableRelease("v0.3.0", ReleaseSummary.Parse(ManifestJson("0.3.0", minUpgradeFrom: "0.2.0"))), V("0.1.0"), 1, true);
        UpdateOfferModel absent = UpdateOffer.Of(new AvailableRelease("v0.2.0", ReleaseSummary.Parse(ManifestJson("0.2.0"))), V("0.1.0"), 1, false);

        Assert.Equal((false, true, "breaking"), (breaking.OneClick, breaking.Breaking, breaking.ManualReason));
        Assert.Equal((false, "min-upgrade-from"), (minimum.OneClick, minimum.ManualReason));
        Assert.Equal((false, "updater-absent"), (absent.OneClick, absent.ManualReason));
    }

    [Fact]
    public async Task RateLimited403KeepsDailySchedule()
    {
        Rig rig = new();
        rig.GitHub.Status = HttpStatusCode.Forbidden;

        TimeSpan first = await rig.Check.RunOnceAsync(CancellationToken.None);
        rig.GitHub.Status = (HttpStatusCode)429;
        TimeSpan second = await rig.Check.RunOnceAsync(CancellationToken.None);

        Assert.Equal((TimeSpan.FromHours(24), TimeSpan.FromHours(24)), (first, second));
        Assert.Equal(CheckResult.Failed, rig.Check.Snapshot.Result);
        Assert.Equal(2, rig.GitHub.Requests.Count);
    }

    [Fact]
    public async Task ANetworkFailureBacksOffUpToTheInterval()
    {
        Rig rig = new() { Settings = new UpdateCheckSettings(true, UpdateChannel.Stable, TimeSpan.FromHours(6)) };
        rig.GitHub.Unreachable = true;

        List<TimeSpan> delays = [];
        for (int i = 0; i < 5; i++)
        {
            delays.Add(await rig.Check.RunOnceAsync(CancellationToken.None));
        }

        rig.GitHub.Unreachable = false;
        delays.Add(await rig.Check.RunOnceAsync(CancellationToken.None));

        Assert.Equal([1, 2, 4, 6, 6, 6], delays.Select(delay => delay.TotalHours));
    }

    [Fact]
    public async Task CheckNowAsksAtMostOnceAMinute()
    {
        Rig rig = new();

        CheckNowOutcome first = await rig.Check.CheckNowAsync(CancellationToken.None);
        rig.Time.Advance(TimeSpan.FromSeconds(30));
        CheckNowOutcome second = await rig.Check.CheckNowAsync(CancellationToken.None);
        rig.Time.Advance(TimeSpan.FromSeconds(31));
        CheckNowOutcome third = await rig.Check.CheckNowAsync(CancellationToken.None);

        Assert.Equal([CheckNowOutcome.Checked, CheckNowOutcome.TooSoon, CheckNowOutcome.Checked], [first, second, third]);
        Assert.Equal(2, rig.GitHub.Requests.Count(request => request.RequestUri!.AbsoluteUri == ReleaseFeed.ReleasesUrl));
    }

    [Fact]
    public void TheFirstCheckComesWithinSixHoursOfTheStart()
    {
        Assert.Equal(TimeSpan.Zero, UpdateCheck.FirstDelay(0.0, TimeSpan.FromHours(24)));
        Assert.True(UpdateCheck.FirstDelay(0.999, TimeSpan.FromHours(24)) < TimeSpan.FromHours(6));
        Assert.True(UpdateCheck.FirstDelay(0.999, TimeSpan.FromHours(2)) < TimeSpan.FromHours(2));
    }
}
