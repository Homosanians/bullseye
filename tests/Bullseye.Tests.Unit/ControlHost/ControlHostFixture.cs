using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Bullseye.Control.Host.Adoption;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Bullseye.Control.Onvif;
using Bullseye.Tests.Unit.CameraSim;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The whole control host in memory: its real composition root over a database in a temporary
/// directory, a clock the test moves, and whatever services a test swaps in. No socket is opened.
/// <para>
/// Three things differ from production, each so that no test waits on the wall clock or spends
/// seconds of processor: passwords are hashed at <see cref="CheapIterations"/>, a sign-in that finds
/// every password check busy is turned away at once instead of after half a second, and every log
/// line goes to <see cref="Logs"/> instead of the console. <see cref="ProductionRootTests"/> boots
/// the root without these changes.
/// </para>
/// <para>
/// A browser is an <see cref="HttpClient"/> with a cookie jar of its own and a client address of
/// its own (TestServer has no socket, so the address is handed over in a test-only header that a
/// startup filter of this fixture turns into the connection's remote address).
/// </para>
/// </summary>
internal sealed class ControlHostFixture : IAsyncDisposable
{
    public const string AdminUser = "admin";
    public const string AdminPassword = "sim-admin-password";

    /// <summary>The first-run setup code of a box started without an admin, preset as <c>BULLSEYE_SETUP_CODE</c> would.</summary>
    public const string SetupCode = "TEST-SETUP-CODE";
    public const int CheapIterations = 1_000;

    /// <summary>The address of <see cref="Client"/>.</summary>
    public static readonly IPAddress DefaultAddress = IPAddress.Parse("192.0.2.10");

    private const string AddressHeader = "X-Test-Remote-Address";

    private readonly TempDirectory _directory;
    private readonly WebApplication _app;
    private readonly List<HttpClient> _browsers = [];

    private ControlHostFixture(WebApplication app, ManualTimeProvider time, TempDirectory directory, CapturedLogs logs, Uri baseAddress)
    {
        _app = app;
        _directory = directory;
        Time = time;
        Logs = logs;
        BaseAddress = baseAddress;
        Client = NewBrowser(DefaultAddress, out CookieContainer cookies);
        Cookies = cookies;
    }

    /// <summary>A browser at <see cref="DefaultAddress"/>, with a cookie jar.</summary>
    public HttpClient Client { get; }

    /// <summary>The cookie jar of <see cref="Client"/>.</summary>
    public CookieContainer Cookies { get; }

    public Uri BaseAddress { get; }

    public IServiceProvider Services => _app.Services;

    public ManualTimeProvider Time { get; }

    public CapturedLogs Logs { get; }

    public TestServer Server => _app.GetTestServer();

    public string DataDirectory => _directory.Path;

    /// <summary>The media core the host talks to: a <see cref="FakeMediaCore"/> unless the test registered another.</summary>
    public FakeMediaCore Media => (FakeMediaCore)Services.GetRequiredService<IMediaCore>();

    /// <summary>The event log (<c>logs.sqlite</c>) the host writes to.</summary>
    public EventStore Events => Services.GetRequiredService<EventStore>();

    public MediaLink Link => Services.GetRequiredService<MediaLink>();

    /// <summary>Stops the host as a shutdown does (ApplicationStopping, then the server); <see cref="DisposeAsync"/> still follows.</summary>
    public Task StopAsync() => _app.StopAsync();

    /// <summary>One pass of the media link, so that what the API reads is what the media core says now.</summary>
    public Task SyncAsync() => Link.SyncOnceAsync(CancellationToken.None);

    public static Task<ControlHostFixture> StartAsync(Action<IServiceCollection>? services = null, bool withAdmin = true, Func<ControlOptions, ControlOptions>? options = null, bool keepRealChannels = false) =>
        StartAsync(services, withAdmin, https: false, options: options, keepRealChannels: keepRealChannels);

    /// <param name="services">Changes to the services after the fixture's own.</param>
    /// <param name="withAdmin">Make the admin from the environment options at start.</param>
    /// <param name="https">Send every request as HTTPS, as a browser on the LAN does.</param>
    /// <param name="routes">Routes to add to the built application before it starts.</param>
    /// <param name="options">Changes to the options the fixture starts with (<see cref="OptionsFor"/>).</param>
    /// <param name="keepRealChannels">True to keep the notification channels the app registers (push, e-mail) instead of starting with none; for a test of the real wiring.</param>
    public static async Task<ControlHostFixture> StartAsync(Action<IServiceCollection>? services, bool withAdmin, bool https, Action<WebApplication>? routes = null, Func<ControlOptions, ControlOptions>? options = null, bool keepRealChannels = false)
    {
        var directory = new TempDirectory();
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
        var logs = new CapturedLogs();
        var baseAddress = new Uri(https ? "https://bullseye.test/" : "http://bullseye.test/");
        ControlOptions started = OptionsFor(directory.Path, withAdmin);
        started = options?.Invoke(started) ?? started;
        WebApplication app;
        try
        {
            app = ControlApp.Build(started, builder => Configure(builder, time, logs, services, keepRealChannels: keepRealChannels));
        }
        catch
        {
            directory.Dispose();
            throw;
        }

        try
        {
            routes?.Invoke(app);
            await app.StartAsync();

            // The link's first pass runs on its own task; a test begins once it is over, so it cannot race the test.
            await app.Services.GetRequiredService<MediaLink>().FirstPass.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch
        {
            await app.DisposeAsync();
            directory.Dispose();
            throw;
        }

        return new ControlHostFixture(app, time, directory, logs, baseAddress);
    }

    /// <summary>
    /// For a test that builds the production root with nothing swapped but the server (and, so that no unit test reaches a network, the NTP
    /// query, which answers nothing). Every such start uses this.
    /// </summary>
    public static void UseTestServerWithoutNetwork(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.WebHost.UseTestServer();
        builder.Services.RemoveAll<NtpQuery>();
        builder.Services.AddSingleton<NtpQuery>(_ => (_, _) => Task.FromResult<NtpAnswer?>(null));
        NoGitHub(builder.Services);
    }

    /// <summary>The version check's client answers 404 (no information) without a network, so no unit test asks GitHub.</summary>
    public static void NoGitHub(IServiceCollection services) =>
        services.AddHttpClient(Bullseye.Control.Host.Updates.UpdateCheck.ClientName).ConfigurePrimaryHttpMessageHandler(() => new NotFoundHandler());

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    /// <summary>The options the fixture starts with, for a test that builds the host itself.</summary>
    public static ControlOptions OptionsFor(string directory, bool withAdmin) => new()
    {
        DataDirectory = directory,
        KeyDirectory = Path.Combine(directory, "keys"),
        WebRoot = Path.Combine(directory, "no-web"),
        AdminUser = withAdmin ? AdminUser : null,
        AdminPassword = withAdmin ? AdminPassword : null,
        SetupCode = withAdmin ? null : SetupCode,
        ExposeOpenApi = true,

        // The test server's name: listed, as an operator would list the name the box is reached by.
        Hostnames = ["bullseye.test"],

        // Nothing is bound and no certificate is made; tests that listen set it back (ListenSetupTests).
        Listen = false,
    };

    /// <summary>What the fixture does to the composition root, for a test that builds the host itself.</summary>
    /// <param name="testServer">False for a test that listens on a real socket (Kestrel).</param>
    public static void Configure(WebApplicationBuilder builder, ManualTimeProvider time, CapturedLogs logs, Action<IServiceCollection>? services = null, bool testServer = true, bool keepRealChannels = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (testServer)
        {
            builder.WebHost.UseTestServer();
        }

        builder.Services.RemoveAll<TimeProvider>();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.RemoveAll<ILoggerProvider>();
        builder.Services.AddSingleton<ILoggerProvider>(logs);
        builder.Services.RemoveAll<AccountStore>();
        builder.Services.AddSingleton(provider => new AccountStore(
            provider.GetRequiredService<ControlDatabase>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<Meter>(),
            CheapIterations,
            provider.GetRequiredService<ILoggerFactory>().CreateLogger(ControlLog.HostCategory),
            SessionLimitsSource.Follow(provider.GetRequiredService<SettingsStore>())));
        builder.Services.RemoveAll<SignInService>();
        builder.Services.AddSingleton(provider => new SignInService(
            provider.GetRequiredService<AccountStore>(),
            provider.GetRequiredService<SignInThrottle>(),
            provider.GetRequiredService<Meter>(),
            SignInService.MaxConcurrentChecks,
            TimeSpan.Zero));
        builder.Services.AddSingleton<IStartupFilter, TestAddressFilter>();

        // The real channels (push, e-mail) would answer for the matrix in tests that mean to use a fake; a test that wants one adds it.
        if (!keepRealChannels)
        {
            builder.Services.RemoveAll<INotificationChannel>();
        }

        // The background parts of the logs (the audit writer, the daily purges, the system event watch) keep timers on the test clock,
        // and tests that read what timers the code under test sets (the media link's) would read these too. Left out unless a test
        // puts them back: services.AddHostedService<LogServices>().
        foreach (ServiceDescriptor logServices in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationFactory is Func<IServiceProvider, NeedsLogs<LogServices>>).ToList())
        {
            builder.Services.Remove(logServices);
        }

        // Likewise the box's NTP status and the watch over the cameras' clocks (Task 34): left out unless a test puts them back with
        // services.AddHostedService<ClockServices>().
        foreach (ServiceDescriptor clockServices in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(ClockServices)).ToList())
        {
            builder.Services.Remove(clockServices);
        }

        // Likewise the version check's schedule (release plumbing, Task 8), and its client never reaches GitHub: a test asks with
        // POST updates/check, or puts the schedule back with services.AddHostedService<UpdateCheckSchedule>().
        foreach (ServiceDescriptor schedule in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(Bullseye.Control.Host.Updates.UpdateCheckSchedule)).ToList())
        {
            builder.Services.Remove(schedule);
        }

        NoGitHub(builder.Services);

        // Likewise the sweep of the stills cache (every ten minutes): left out unless a test puts it back with
        // services.AddHostedService<StillSweeper>().
        foreach (ServiceDescriptor sweeper in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationType == typeof(Bullseye.Control.Host.Stills.StillSweeper)).ToList())
        {
            builder.Services.Remove(sweeper);
        }

        // Likewise the system figures sampler (every five seconds): it would ask the media core for its status and start a timer
        // of its own, which tests that count status calls or wait for the next delay would see.
        foreach (ServiceDescriptor sampler in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationFactory is Func<IServiceProvider, Bullseye.Control.Host.SystemHealth.SystemSampler>).ToList())
        {
            builder.Services.Remove(sampler);
        }

        // Likewise the AI load's sampler (every ten seconds): its timer would be a delay those tests see. Tests call SampleOnce.
        foreach (ServiceDescriptor aiLoad in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationFactory is Func<IServiceProvider, Bullseye.Control.Host.AiLoad.AiLoadSampler>).ToList())
        {
            builder.Services.Remove(aiLoad);
        }

        // Likewise the sweep of old best frames (every ten minutes): its timer on the test clock would be the first delay that the
        // media link's tests read. Its tests build one of their own.
        foreach (ServiceDescriptor bestFrames in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationFactory is Func<IServiceProvider, NeedsLogs<Bullseye.Control.Host.Analysis.BestFrameSweep>>).ToList())
        {
            builder.Services.Remove(bestFrames);
        }

        // Likewise the stays rules' clock (every second, 1d Task 15c): the tests of the stays rules run its pass themselves.
        foreach (ServiceDescriptor stays in builder.Services.Where(descriptor => descriptor.ServiceType == typeof(IHostedService) && descriptor.ImplementationFactory is Func<IServiceProvider, NeedsLogs<Bullseye.Control.Host.Alerts.StaysSweep>>).ToList())
        {
            builder.Services.Remove(stays);
        }

        // The fake media core, before the caller's services, so a test can swap in another.
        builder.Services.RemoveAll<IMediaCore>();
        builder.Services.AddSingleton<IMediaCore>(new FakeMediaCore());

        // Nor an AI host (1d Task 12b): one in memory, which a test may set a status on or swap.
        builder.Services.RemoveAll<Bullseye.Control.Host.Analysis.IAiHost>();
        builder.Services.AddSingleton<Bullseye.Control.Host.Analysis.IAiHost>(new FakeAiHost());

        // Nor does the model library download (1d Task 18b): its address answers nothing, unless a test registers its own handler.
        builder.Services.RemoveAll<Bullseye.Control.Host.Library.ModelDownloads>();
        builder.Services.AddSingleton(provider => new Bullseye.Control.Host.Library.ModelDownloads(
            provider.GetRequiredService<Bullseye.Control.Host.Library.ModelLibrary>(),
            new ModelSourceStub(),
            provider.GetService<Bullseye.Control.Host.Audit.IAuditLog>(),
            provider.GetRequiredService<ILoggerFactory>().CreateLogger("test")));

        // The wizard reaches no network in a test: discovery finds nothing and every camera is
        // unreachable, unless the test registers its own simulated cameras (Task 26).
        builder.Services.RemoveAll<CameraDiscovery>();
        builder.Services.AddSingleton<CameraDiscovery>(_ => (_, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([]));
        builder.Services.RemoveAll<HostResolver>();
        builder.Services.AddSingleton<HostResolver>(_ => (_, _) => Task.FromResult<IPAddress[]>([]));
        builder.Services.RemoveAll<OnvifConnector>();
        builder.Services.AddSingleton<OnvifConnector>(_ => _ => new SimulatedCameraHandler(new OnvifResponder(SimulatedCamera.Cam1, TimeProvider.System)) { Unreachable = true });

        // Nor does the box ask an NTP server (Task 34): none answers, unless the test registers its own.
        builder.Services.RemoveAll<NtpQuery>();
        builder.Services.AddSingleton<NtpQuery>(_ => (_, _) => Task.FromResult<NtpAnswer?>(null));

        // Nor does a scan (Task 47): every port is closed, no unicast probe is answered, and the
        // box's own network is a documentation one.
        builder.Services.RemoveAll<PortOpener>();
        builder.Services.AddSingleton<PortOpener>(_ => (_, _, _) => Task.FromResult(false));
        builder.Services.RemoveAll<UnicastDiscovery>();
        builder.Services.AddSingleton<UnicastDiscovery>(_ => (_, _, _) => Task.FromResult<IReadOnlyList<DiscoveredDevice>>([]));
        builder.Services.RemoveAll<Bullseye.Control.Host.Api.ScanNetworkFacts>();
        builder.Services.AddSingleton(new Bullseye.Control.Host.Api.ScanNetworkFacts(() => [IPAddress.Parse("198.51.100.7")], InContainer: false));
        services?.Invoke(builder.Services);
    }

    /// <summary>A browser of its own: an empty cookie jar, and the given client address (null: <see cref="DefaultAddress"/>).</summary>
    public HttpClient NewBrowser(IPAddress? address = null) => NewBrowser(address ?? DefaultAddress, out _);

    public HttpClient NewBrowser(IPAddress? address, out CookieContainer cookies)
    {
        cookies = new CookieContainer();
        var client = new HttpClient(new FromAddress(address) { InnerHandler = new CookieContainerHandler(cookies) { InnerHandler = Server.CreateHandler() } })
        {
            BaseAddress = BaseAddress,
        };
        _browsers.Add(client);
        return client;
    }

    /// <summary>Signs <see cref="Client"/> in as the admin; its cookie jar keeps the cookies.</summary>
    public async Task SignInAsync()
    {
        using HttpResponseMessage response = await Client.PostAsJsonAsync("api/v1/session", new { username = AdminUser, password = AdminPassword });
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The value of a cookie in a jar as it would be sent to <paramref name="path"/>, or null.</summary>
    public string? CookieValue(CookieContainer jar, string name, string path = "api/v1/session")
    {
        ArgumentNullException.ThrowIfNull(jar);
        return jar.GetCookies(new Uri(BaseAddress, path)).FirstOrDefault(cookie => cookie.Name == name)?.Value;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (HttpClient browser in _browsers)
        {
            browser.Dispose();
        }

        await _app.DisposeAsync();
        _directory.Dispose();
    }

    /// <summary>Marks a request to go out as written: no <c>Origin</c> is added, as from a script or an old browser.</summary>
    public static HttpRequestMessage Bare(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Options.Set(BareKey, true);
        return request;
    }

    private static readonly HttpRequestOptionsKey<bool> BareKey = new("bullseye.test.bare");

    /// <summary>
    /// Hands the client address to the request in a header only the tests send, and does what a
    /// browser does: a request that changes something carries the page's <c>Origin</c>, unless
    /// the test set <c>Origin</c> or <c>Sec-Fetch-Site</c> itself or marked it <see cref="Bare"/>.
    /// </summary>
    private sealed class FromAddress(IPAddress? address) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (address is not null)
            {
                request.Headers.Remove(AddressHeader);
                request.Headers.Add(AddressHeader, address.ToString());
            }

            bool changes = request.Method != HttpMethod.Get && request.Method != HttpMethod.Head && request.Method != HttpMethod.Options;
            bool bare = request.Options.TryGetValue(BareKey, out bool marked) && marked;
            if (changes && !bare && !request.Headers.Contains("Origin") && !request.Headers.Contains("Sec-Fetch-Site"))
            {
                request.Headers.Add("Origin", request.RequestUri!.GetLeftPart(UriPartial.Authority));
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>Puts the test's client address on the connection, in front of the whole pipeline.</summary>
    private sealed class TestAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, following) =>
            {
                if (context.Request.Headers.TryGetValue(AddressHeader, out Microsoft.Extensions.Primitives.StringValues value))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(value.ToString());
                    context.Request.Headers.Remove(AddressHeader);
                }

                await following(context);
            });
            next(app);
        };
    }
}
