using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Updates;
using Bullseye.Tests.Unit.Media;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The version check: on by default, it reads GitHub's list of releases and the picked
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

    // The release's date, from its release.json, is what updates.min_age_days waits on; a release.json without
    // one, or with one that is not a time, has none (and the schedule then waits), never a failure of the check.
    [Fact]
    public void TheReleaseDateIsReadFromReleaseJson()
    {
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), ReleaseSummary.Parse(ManifestJson("0.2.0")).Published);
        Assert.Null(ReleaseSummary.Parse(ManifestJson("0.2.0").Replace("\"published\":\"2026-12-01T00:00:00Z\",", string.Empty, StringComparison.Ordinal)).Published);
        Assert.Null(ReleaseSummary.Parse(ManifestJson("0.2.0").Replace("2026-12-01T00:00:00Z", "soon", StringComparison.Ordinal)).Published);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            UpdateOffer.Of(new AvailableRelease("v0.2.0", ReleaseSummary.Parse(ManifestJson("0.2.0"))), V("0.1.0"), 1, true).Published);
    }

    [Fact]
    public async Task DisabledSendsNoRequest()
    {
        Rig rig = new() { Settings = new UpdateCheckSettings(false, UpdateChannel.Staging, TimeSpan.FromHours(1)) };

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

        // No trace context either (traceparent, tracestate, baggage): .NET adds it from the current activity unless told not to.
        Assert.Null(handler.ActivityHeadersPropagator);
        Assert.Equal(ReleaseSummary.Parse(UpdateCheckTests.ManifestJson("0.2.0")).Version, rig.Check.Snapshot.Available?.Facts.Version);
        Assert.Equal("v0.2.0", rig.Check.Snapshot.Available?.Tag);
        Assert.Equal((Start, CheckResult.Ok), (rig.Check.Snapshot.LastCheck, rig.Check.Snapshot.Result));
    }

    [Fact]
    public async Task TheStagingChannelIsAskedOnlyWhenChosen()
    {
        Rig rig = new();
        rig.GitHub.List = ListJson(("v0.2.1-staging.7", true), ("v0.2.0", false));
        rig.GitHub.Manifests["v0.2.1-staging.7"] = ManifestJson("0.2.1-staging.7");

        await rig.Check.RunOnceAsync(CancellationToken.None);
        Assert.Equal("v0.2.0", rig.Check.Snapshot.Available?.Tag);

        rig.Settings = rig.Settings with { Channel = UpdateChannel.Staging };
        rig.Time.Advance(TimeSpan.FromHours(25));
        await rig.Check.RunOnceAsync(CancellationToken.None);
        Assert.Equal("v0.2.1-staging.7", rig.Check.Snapshot.Available?.Tag);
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

    /// <summary>The real handler, sent to a listener on the loopback instead of GitHub: what it puts on the wire.</summary>
    private sealed class Loopback(int port) : DelegatingHandler(UpdateCheck.CreateHandler()), IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri($"http://127.0.0.1:{port}{request.RequestUri!.PathAndQuery}");
            return base.SendAsync(request, cancellationToken);
        }
    }

    [Fact]
    public async Task OnTheWireARequestCarriesExactlyTheAllowedHeaders()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task<string> received = Task.Run(async () =>
        {
            using TcpClient client = await listener.AcceptTcpClientAsync();
            NetworkStream stream = client.GetStream();
            var head = new StringBuilder();
            byte[] buffer = new byte[4096];
            while (!head.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                int read = await stream.ReadAsync(buffer);
                if (read == 0)
                {
                    break;
                }

                head.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            return head.ToString();
        });

        // A trace in progress, as a request to the API would have: none of it may reach GitHub.
        using var activity = new Activity("an admin's request").SetIdFormat(ActivityIdFormat.W3C).Start();
        activity.AddBaggage("user", "admin");
        using var loopback = new Loopback(port);
        var check = new UpdateCheck(loopback, () => new UpdateCheckSettings(true, UpdateChannel.Stable, TimeSpan.FromHours(24)), new ManualTimeProvider(Start), new KeptLogger(), V("0.1.0+abc1234"));

        await check.RunOnceAsync(CancellationToken.None);
        string[] lines = (await received.WaitAsync(TimeSpan.FromSeconds(30))).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("GET /repos/Homosanians/bullseye/releases?per_page=30 HTTP/1.1", lines[0]);
        Dictionary<string, string> headers = lines.Skip(1).Select(line => line.Split(':', 2)).ToDictionary(part => part[0].ToLowerInvariant(), part => part[1].Trim(), StringComparer.Ordinal);
        Assert.Equal(["accept", "host", "user-agent", "x-github-api-version"], headers.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Bullseye/0.1.0", headers["user-agent"]);
    }

    /// <summary>An answer whose headers come at once and whose body never does.</summary>
    private sealed class StalledBody : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) });

        private sealed class Endless : Stream
        {
            public override bool CanRead => true;

            public override bool CanSeek => false;

            public override bool CanWrite => false;

            public override long Length => throw new NotSupportedException();

            public override long Position { get => 0; set => throw new NotSupportedException(); }

            public override void Flush()
            {
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    [Fact]
    public async Task ASlowBodyEndsAtTheRequestLimitAndFreesTheCheck()
    {
        var time = new ManualTimeProvider(Start);
        var check = new UpdateCheck(new StalledBody(), () => new UpdateCheckSettings(true, UpdateChannel.Stable, TimeSpan.FromHours(24)), time, new KeptLogger(), V("0.1.0"));

        Task<TimeSpan> running = check.RunOnceAsync(CancellationToken.None);
        await time.UntilAsync(clock => clock.ActiveTimers > 0).WaitAsync(TimeSpan.FromSeconds(30));
        time.Advance(UpdateCheck.RequestLimit + TimeSpan.FromSeconds(1));

        await running.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(CheckResult.Failed, check.Snapshot.Result);

        // The check is free again: Check now runs once the minute is over, not behind the stalled read.
        time.Advance(TimeSpan.FromMinutes(1));
        Task<CheckNowOutcome> again = check.CheckNowAsync(CancellationToken.None);
        await time.UntilAsync(clock => clock.ActiveTimers > 0).WaitAsync(TimeSpan.FromSeconds(30));
        time.Advance(UpdateCheck.RequestLimit + TimeSpan.FromSeconds(1));
        Assert.Equal(CheckNowOutcome.Checked, await again.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void TheFirstCheckComesWithinSixHoursOfTheStart()
    {
        Assert.Equal(TimeSpan.Zero, UpdateCheck.FirstDelay(0.0, TimeSpan.FromHours(24)));
        Assert.True(UpdateCheck.FirstDelay(0.999, TimeSpan.FromHours(24)) < TimeSpan.FromHours(6));
        Assert.True(UpdateCheck.FirstDelay(0.999, TimeSpan.FromHours(2)) < TimeSpan.FromHours(2));
    }

    // PR 571: the first check fell due half a millisecond past a ten-minute wake. Task.Delay counts whole milliseconds, so the last
    // wait of 0.5 ms ended at once and the loop asked the clock again without waiting: a busy loop until the clock passed the due
    // time, which on a clock that only moves when told (or a paused one) is for ever. Each wait must be on the clock.
    [Fact]
    public async Task TheScheduleWaitsOnTheClockWhenTheCheckIsDueWithinAMillisecond()
    {
        var manual = new ManualTimeProvider(Start);
        TimeSpan first = TimeSpan.FromMinutes(10) + TimeSpan.FromTicks(5_000);
        var github = new FakeGitHub();
        UpdateCheck? check = null;
        var time = new ReadsCounted(manual, onTooMany: () => _ = check!.StopAsync(CancellationToken.None));
        check = new UpdateCheck(
            github,
            () => new UpdateCheckSettings(true, UpdateChannel.Stable, TimeSpan.FromHours(24)),
            time,
            new KeptLogger(),
            V("0.1.0"),
            random: () => (first.Ticks + 0.5) / UpdateCheck.FirstWindow.Ticks);
        Assert.Equal(first, UpdateCheck.FirstDelay((first.Ticks + 0.5) / UpdateCheck.FirstWindow.Ticks, TimeSpan.FromHours(24)));

        await check.StartAsync(CancellationToken.None);
        try
        {
            await manual.UntilAsync(clock => clock.ActiveTimers > 0).WaitAsync(TimeSpan.FromSeconds(30));
            await Task.Run(() => manual.Advance(TimeSpan.FromMinutes(10))).WaitAsync(TimeSpan.FromSeconds(30));
            await Task.Run(() => manual.Advance(TimeSpan.FromMilliseconds(1))).WaitAsync(TimeSpan.FromSeconds(30));

            Assert.False(time.TooMany, $"The schedule read the clock {time.Reads} times in ten minutes: it did not wait.");
            Assert.Equal([ReleaseFeed.ReleasesUrl, ReleaseFeed.ManifestUrl("v0.2.0")], github.Requests.Select(request => request.RequestUri!.AbsoluteUri));
        }
        finally
        {
            await check.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
            check.Dispose();
        }
    }

    /// <summary>The test clock, counting reads of the time; past a bound it calls <c>onTooMany</c> once, so a busy loop ends instead of hanging the run.</summary>
    private sealed class ReadsCounted(ManualTimeProvider inner, Action onTooMany) : TimeProvider
    {
        private const int Bound = 10_000;
        private int _reads;

        public int Reads => Volatile.Read(ref _reads);

        public bool TooMany => Reads > Bound;

        public override DateTimeOffset GetUtcNow()
        {
            if (Interlocked.Increment(ref _reads) == Bound + 1)
            {
                onTooMany();
            }

            return inner.GetUtcNow();
        }

        public override long GetTimestamp() => inner.GetTimestamp();

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            inner.CreateTimer(callback, state, dueTime, period);
    }
}
