using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Updates;

/// <summary>The version check's settings: <c>updates.check</c>, <c>updates.channel</c> and <c>updates.check_interval</c>.</summary>
public sealed record UpdateCheckSettings(bool Enabled, UpdateChannel Channel, TimeSpan Interval);

/// <summary>How the last check ended: an answer, no information (a private repository, no <c>release.json</c>), or a failure.</summary>
public enum CheckResult
{
    Ok,
    NoInfo,
    Failed,
}

/// <summary>What <see cref="UpdateCheck.CheckNowAsync"/> did: checked, nothing because the check is off, or nothing because it asked a minute ago.</summary>
public enum CheckNowOutcome
{
    Checked,
    Off,
    TooSoon,
}

/// <summary>A release newer than the running one, offered on the chosen channel: its tag and its <c>release.json</c>.</summary>
public sealed record AvailableRelease(string Tag, ReleaseSummary Facts);

/// <summary>What the check knows now: when it last asked, how that ended, and the release it found (kept through a failure).</summary>
public sealed record UpdateCheckSnapshot(DateTimeOffset? LastCheck, CheckResult? Result, AvailableRelease? Available);

/// <summary>
/// The version check. Once per <c>updates.check_interval</c> (a day by default), the
/// first a random 0 to 6 hours after the start so that installs do not all ask at one hour, it reads GitHub's list of releases and the
/// picked release's <c>release.json</c>. Each request is a plain GET with <c>User-Agent: Bullseye/X.Y.Z</c> and nothing about the server:
/// no site id, no cookie, no token. With <c>updates.check</c> off nothing is sent.
/// <list type="bullet">
/// <item>404 or 401 (a private repository, a release without <c>release.json</c>) is no information: quiet, the usual schedule.</item>
/// <item>403 or 429 (a rate limit) is a failure that keeps the usual schedule.</item>
/// <item>A network failure or a 5xx backs off: 1 hour, then doubling, up to the interval.</item>
/// </list>
/// A failure keeps the release the last good check found, and is logged once when checks start failing, as a warning, never an error.
/// Check now asks at most once a minute.
/// </summary>
public sealed partial class UpdateCheck : BackgroundService
{
    /// <summary>The named client: no cookie, no credentials, 15 s to connect, 30 s a request.</summary>
    public const string ClientName = "github";

    /// <summary>Check now is not sent again within this long of the last request.</summary>
    public static readonly TimeSpan CheckNowSpacing = TimeSpan.FromMinutes(1);

    /// <summary>The first check comes within this long of the start.</summary>
    public static readonly TimeSpan FirstWindow = TimeSpan.FromHours(6);

    /// <summary>The longest one request may take, its body included, on the host's clock.</summary>
    public static readonly TimeSpan RequestLimit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FirstBackOff = TimeSpan.FromHours(1);

    // Re-read the settings at least this often while waiting, so turning the check on, or a shorter interval, is not missed for a day.
    private static readonly TimeSpan Wake = TimeSpan.FromMinutes(10);

    private const int MaxListBytes = 4 * 1024 * 1024;
    private const int MaxManifestBytes = 64 * 1024;

    private readonly IHttpClientFactory _clients;
    private readonly Func<UpdateCheckSettings> _settings;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly ProductVersion _running;
    private readonly Func<double> _random;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly Lock _gate = new();
    private UpdateCheckSnapshot _snapshot = new(null, null, null);
    private DateTimeOffset? _lastAsked;
    private int _failures;

    public UpdateCheck(IHttpClientFactory clients, Func<UpdateCheckSettings> settings, TimeProvider time, ILogger logger, ProductVersion running, Func<double>? random = null)
    {
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _running = running;
        _random = random ?? Random.Shared.NextDouble;
        UserAgent = "Bullseye/" + (running with { Commit = null });
    }

    /// <summary>The version this server runs, which the check compares releases with.</summary>
    public ProductVersion Running => _running;

    /// <summary>
    /// A development build: <c>0.0.0-dev</c>, <c>-edge</c> or <c>-lan</c>, from a build with no release version. It is updated by its own
    /// deploy, never offered a release (owner, PR 468).
    /// </summary>
    public bool IsDevelopmentBuild => _running is { Major: 0, Minor: 0, Patch: 0, Prerelease: not null };

    /// <summary>The check as the host makes it: the named client, the global settings, the host's clock and log.</summary>
    public static UpdateCheck Create(IServiceProvider services, ProductVersion running)
    {
        ArgumentNullException.ThrowIfNull(services);
        Store.SettingsStore settings = services.GetRequiredService<Store.SettingsStore>();
        return new UpdateCheck(
            services.GetRequiredService<IHttpClientFactory>(),
            () =>
            {
                var resolved = settings.ResolveGlobal().Settings;
                return new UpdateCheckSettings(resolved.UpdatesCheck, resolved.UpdatesChannel, resolved.UpdatesCheckInterval);
            },
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            running);
    }

    /// <summary><c>Bullseye/X.Y.Z[-pre]</c>: the running version without its commit, and nothing else.</summary>
    public string UserAgent { get; }

    public UpdateCheckSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    /// <summary>The named client's handler: no cookie, no credentials, a few redirects (a release asset moves to GitHub's file host).</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        UseCookies = false,
        Credentials = null,
        PreAuthenticate = false,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        ConnectTimeout = TimeSpan.FromSeconds(15),

        // No trace context (traceparent, tracestate, baggage) from whatever request or job is running: GitHub gets none of it.
        ActivityHeadersPropagator = null,
    };

    /// <summary>When the first check runs: a random share of 6 hours, or of the interval when it is shorter.</summary>
    public static TimeSpan FirstDelay(double random, TimeSpan interval) =>
        TimeSpan.FromTicks((long)(Math.Clamp(random, 0, 0.999_999) * Math.Min(FirstWindow.Ticks, interval.Ticks)));

    /// <summary>
    /// Check now: asks at once, unless the check is off (nothing is sent) or it asked under a minute ago (the answer it has stands).
    /// </summary>
    public async Task<CheckNowOutcome> CheckNowAsync(CancellationToken cancellation)
    {
        UpdateCheckSettings settings = _settings();
        if (!settings.Enabled)
        {
            return CheckNowOutcome.Off;
        }

        await _one.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_lastAsked is { } last && _time.GetUtcNow() - last < CheckNowSpacing)
            {
                return CheckNowOutcome.TooSoon;
            }

            await AskAsync(settings, cancellation).ConfigureAwait(false);
            return CheckNowOutcome.Checked;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>One scheduled check, when the check is on; returns how long until the next.</summary>
    public async Task<TimeSpan> RunOnceAsync(CancellationToken cancellation)
    {
        UpdateCheckSettings settings = _settings();
        if (!settings.Enabled)
        {
            return Wake;
        }

        await _one.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await AskAsync(settings, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _one.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset due = _time.GetUtcNow() + FirstDelay(_random(), Interval(_settings()));
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset now = _time.GetUtcNow();
            if (now >= due)
            {
                TimeSpan next;
                try
                {
                    next = await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }

                due = (_lastAsked ?? now) + next;
                if (due <= now)
                {
                    due = now + next;
                }

                continue;
            }

            // Up to a whole millisecond: Task.Delay counts whole ones, and a wait of less would end at once and loop without waiting.
            TimeSpan wait = due - now < Wake ? WholeMilliseconds(due - now) : Wake;
            try
            {
                await Task.Delay(wait, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public override void Dispose()
    {
        _one.Dispose();
        base.Dispose();
    }

    private static TimeSpan WholeMilliseconds(TimeSpan span) =>
        TimeSpan.FromTicks((span.Ticks + TimeSpan.TicksPerMillisecond - 1) / TimeSpan.TicksPerMillisecond * TimeSpan.TicksPerMillisecond);

    private static TimeSpan Interval(UpdateCheckSettings settings) =>
        settings.Interval > TimeSpan.Zero ? settings.Interval : TimeSpan.FromHours(24);

    // Holds _one. Returns the delay until the next scheduled check.
    private async Task<TimeSpan> AskAsync(UpdateCheckSettings settings, CancellationToken cancellation)
    {
        TimeSpan interval = Interval(settings);
        DateTimeOffset at = _time.GetUtcNow();
        _lastAsked = at;
        (CheckResult result, AvailableRelease? found, bool backOff) = await FetchAsync(settings.Channel, cancellation).ConfigureAwait(false);
        bool wasFailing;
        lock (_gate)
        {
            wasFailing = _snapshot.Result == CheckResult.Failed;
            _snapshot = result == CheckResult.Failed
                ? _snapshot with { LastCheck = at, Result = result }
                : new UpdateCheckSnapshot(at, result, found);
        }

        if (result != CheckResult.Failed)
        {
            _failures = 0;
            if (wasFailing)
            {
                Recovered(_logger);
            }

            return interval;
        }

        _failures++;
        if (!wasFailing)
        {
            Failing(_logger);
        }

        if (!backOff)
        {
            return interval;
        }

        TimeSpan delay = TimeSpan.FromTicks(FirstBackOff.Ticks << Math.Min(_failures - 1, 16));
        return delay < interval ? delay : interval;
    }

    private async Task<(CheckResult Result, AvailableRelease? Found, bool BackOff)> FetchAsync(UpdateChannel channel, CancellationToken cancellation)
    {
        try
        {
            (HttpStatusCode listStatus, string? list) = await GetAsync(ReleaseFeed.ReleasesUrl, MaxListBytes, cancellation).ConfigureAwait(false);
            if (Failure(listStatus) is { } listFailure)
            {
                return listFailure;
            }

            GitHubRelease? picked = ReleaseFeed.Pick(ReleaseFeed.ParseReleases(list!), _running, channel);
            if (picked is null)
            {
                return (CheckResult.Ok, null, false);
            }

            (HttpStatusCode manifestStatus, string? manifest) = await GetAsync(ReleaseFeed.ManifestUrl(picked.Tag), MaxManifestBytes, cancellation).ConfigureAwait(false);
            if (Failure(manifestStatus) is { } manifestFailure)
            {
                return manifestFailure;
            }

            ReleaseSummary facts = ReleaseSummary.Parse(manifest!);
            ReleaseFeed.TryVersion(picked.Tag, out ProductVersion tagged);
            if (facts.Version.CompareTo(tagged) != 0)
            {
                NotTheTagged(_logger, picked.Tag);
                return (CheckResult.NoInfo, null, false);
            }

            return (CheckResult.Ok, new AvailableRelease(picked.Tag, facts), false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (FormatException error)
        {
            Unreadable(_logger, error.Message);
            return (CheckResult.NoInfo, null, false);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            // A network failure or a timeout: the server may be offline. Backed off; said once by the caller.
            return (CheckResult.Failed, null, true);
        }
    }

    private static (CheckResult, AvailableRelease?, bool)? Failure(HttpStatusCode status) => status switch
    {
        HttpStatusCode.OK => null,

        // A private repository answers an anonymous request 404; a release made before release.json existed has none.
        HttpStatusCode.NotFound or HttpStatusCode.Unauthorized => (CheckResult.NoInfo, null, false),

        // GitHub's anonymous rate limit: asking again sooner would not help.
        HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => (CheckResult.Failed, null, false),
        _ => (CheckResult.Failed, null, (int)status >= 500),
    };

    // The whole request, its body included, ends at RequestLimit: a body that trickles or stalls cannot hold the check.
    private async Task<(HttpStatusCode Status, string? Body)> GetAsync(string url, int maxBytes, CancellationToken outer)
    {
        using var limit = new CancellationTokenSource(RequestLimit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(outer, limit.Token);
        CancellationToken cancellation = linked.Token;
        using HttpClient client = _clients.CreateClient(ClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (response.StatusCode, null);
        }

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The answer is larger than {maxBytes} bytes."));
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellation).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new FormatException(string.Create(CultureInfo.InvariantCulture, $"The answer is larger than {maxBytes} bytes."));
            }

            buffer.Write(chunk, 0, read);
        }

        return (HttpStatusCode.OK, System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't check for updates: GitHub did not answer or refused the request. Checks go on quietly; Settings, Updates says when one works again")]
    private static partial void Failing(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "The update check works again")]
    private static partial void Recovered(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The update check could not read GitHub's answer: {Reason}")]
    private static partial void Unreadable(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "The release.json of {Tag} names another version; it is not offered")]
    private static partial void NotTheTagged(ILogger logger, string tag);
}

/// <summary>Runs <see cref="UpdateCheck"/>'s schedule with the host: its own type, so that a test host can leave the schedule out.</summary>
public sealed class UpdateCheckSchedule(UpdateCheck check) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => check.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => check.StopAsync(cancellationToken);
}
