using System.Diagnostics;
using System.Security.Cryptography;
using Bullseye.Diagnostics;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;

// The media core process: the composition root. It records every configured stream to
// fragmented-MP4 segment files and keeps a GOP cache per stream. Two ways to start:
//   Bullseye.Media.Host --serve              the product: the configuration comes from the control plane and is saved
//   Bullseye.Media.Host <configuration.json> a recorder on its own, and what the component tests use
// and one way to ask: Bullseye.Media.Host --release-facts prints the segment index schema it writes as one JSON line
// (MediaReleaseFacts), for the release manifest, and exits 0.
// Exit codes: 0 = stopped in order, 1 = stopped, but a receiver or the writing thread did not finish in time,
// 2 = bad arguments or configuration, or the process could not start, 3 = the segment index of the volume cannot be
// used (nothing was recorded).
const string Usage = """
    usage: Bullseye.Media.Host --serve
           Bullseye.Media.Host <configuration.json>
           Bullseye.Media.Host --release-facts
    --serve listens for the control plane on BULLSEYE_MEDIA_LISTEN (127.0.0.1:7443), records to
    BULLSEYE_RECORDINGS (/recordings) and keeps what it is told, sealed, in BULLSEYE_DATA (/data),
    with its keys in BULLSEYE_KEY_DIR (<data>/keys); at the next start it records from that before
    the control plane has connected.
    A configuration file names the volume root, the segment length, the log rules and the cameras;
    see tools/CameraSim/recorder.example.json. Camera logins are read from environment variables,
    never from the file. Stop with Ctrl+C or SIGTERM: open segments are completed first.
    """;

if (args is ["--serve"])
{
    return await ServeAsync().ConfigureAwait(false);
}

if (args is ["--release-facts"])
{
    Console.Out.WriteLine(MediaReleaseFacts.Json());
    return 0;
}

if (args.Length != 1 || args[0].StartsWith('-'))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

HostConfiguration configuration;
try
{
    configuration = HostConfiguration.Load(args[0]);
}
catch (HostConfigurationException error)
{
    foreach (string problem in error.Problems)
    {
        Console.Error.WriteLine(problem);
    }

    return 2;
}

// Nothing is read from appsettings files, and the environment is read only for the camera logins the configuration names.
HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
using var console = new RuleConsoleLoggerProvider(new LogRuleSource(configuration.LogRules), Console.Out, TimeProvider.System);
builder.Logging.SetMinimumLevel(LogLevel.Trace);
builder.Logging.AddProvider(console);

builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(9));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(configuration);
builder.Services.AddSingleton(new FileSegmentStore(configuration.VolumeRoot));
builder.Services.AddSingleton<ISegmentStore>(services => services.GetRequiredService<FileSegmentStore>());

// The index at the root of the volume, opened before the core is made (the core owns it from then on and closes it in its stop).
builder.Services.AddSingleton(MediaComposition.Volume);
builder.Services.AddSingleton(MediaComposition.Index);
builder.Services.AddSingleton(services => new MediaCore(
    services.GetRequiredService<HostConfiguration>(),
    services.GetRequiredService<ISegmentStore>(),
    services.GetRequiredService<ILoggerFactory>(),
    services.GetRequiredService<TimeProvider>(),
    Environment.GetEnvironmentVariable,
    workingSet: null,
    options: new MediaCoreOptions { Index = services.GetRequiredService<SegmentIndex>() }));

// Retention: deletes what the planner plans, through the volume's writing thread, measured on the core's meter.
builder.Services.AddSingleton(MediaComposition.Retention);
builder.Services.AddHostedService<MediaCoreService>();

using IHost host = builder.Build();

// The index first, on its own: only what opening it throws means "the index cannot be used". Whatever making the core
// throws afterwards is not the index's and is not told as if it were.
try
{
    _ = host.Services.GetRequiredService<SegmentIndex>();
}
catch (Exception error) when (error is SegmentIndexException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"The segment index of {configuration.VolumeRoot} cannot be used: {error.Message}");
    return 3;
}

// Taken now: running the host to its end disposes its services.
MediaCore core = host.Services.GetRequiredService<MediaCore>();

try
{
    await host.RunAsync().ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    // The host gave up waiting for the stop; the exit code below says it was not clean.
}

// Anything but an orderly stop is a failure to whoever supervises the process: footage may be missing at the end.
return core.StoppedCleanly == true ? 0 : 1;

// Serve mode: the same core, configured by the control plane over gRPC (ServeHost), and its exit codes.
static async Task<int> ServeAsync()
{
    // Each step of the start is said with its time, so a start that keeps the recording waiting shows where (the 2026-11
    // box waited 108 s in silence for a listing of the whole volume). The runtime's own start is told apart from the program's.
    long began = Stopwatch.GetTimestamp();
    long runtimeMilliseconds = RuntimeStart();
    ServeOptions options;
    try
    {
        options = ServeOptions.FromEnvironment(Environment.GetEnvironmentVariable);
    }
    catch (ServeOptionsException error)
    {
        foreach (string problem in error.Problems)
        {
            Console.Error.WriteLine(problem);
        }

        return 2;
    }

    WebApplication app;
    try
    {
        app = ServeHost.Build(options);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException)
    {
        // The shared identity could not be loaded or made.
        Console.Error.WriteLine($"The media core cannot start: {error.Message}");
        return 2;
    }

    ILogger startLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host");
    long took = Milliseconds(began);
    HostLog.StartPhase(startLog, "the host built (identity, endpoints, keys)", took);
    await using (app.ConfigureAwait(false))
    {
        // The index first, on its own, as in file mode: only what opening it throws means "the index cannot be used".
        long step = Stopwatch.GetTimestamp();
        try
        {
            _ = app.Services.GetRequiredService<SegmentIndex>();
        }
        catch (Exception error) when (error is SegmentIndexException or Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The segment index of {options.RecordingsRoot} cannot be used: {error.Message}");
            return 3;
        }

        took = Milliseconds(step);
        HostLog.StartPhase(startLog, "the segment index opened", took);
        step = Stopwatch.GetTimestamp();

        MediaCore served;
        try
        {
            served = app.Services.GetRequiredService<MediaCore>();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or InvalidDataException)
        {
            // The media core's key could not be loaded or made.
            Console.Error.WriteLine($"The media core cannot start: {error.Message}");
            return 2;
        }

        took = Milliseconds(step);
        HostLog.StartPhase(startLog, "the media core made from the saved configuration", took);
        app.Lifetime.ApplicationStarted.Register(() =>
        {
            long total = runtimeMilliseconds + Milliseconds(began);
            HostLog.StartDone(startLog, total, runtimeMilliseconds);
        });
        try
        {
            await app.RunAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The host gave up waiting for the stop, but the core may still be completing its segments, within its own budget:
            // wait for it, and leave the stop mark, or the next start calls this stop unexpected.
            await served.StopAsync().ConfigureAwait(false);
            app.Services.GetRequiredService<RunJournalService>().MarkStopped();
        }
        catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException)
        {
            // A listener could not be bound: another process has the port, or (rarely, since its place was tried before the
            // start and it is skipped when that failed) the analysis feed's socket was taken between that try and now.
            string where = options.FeedSocket is { } feed ? $"{options.ListenAddress}, or on the analysis feed's socket {feed}" : options.ListenAddress.ToString();
            Console.Error.WriteLine($"The media core cannot listen on {where}: {error.Message}");
            return 2;
        }

        return served.StoppedCleanly == true ? 0 : 1;
    }
}

// How long the process ran before the program's first line: the runtime's start and the first compilation. Zero when it cannot be read.
static long RuntimeStart()
{
    try
    {
        using var self = Process.GetCurrentProcess();
        return Math.Max(0, (long)(DateTime.Now - self.StartTime).TotalMilliseconds);
    }
    catch (Exception error) when (error is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
    {
        return 0;
    }
}

static long Milliseconds(long since) => (long)Stopwatch.GetElapsedTime(since).TotalMilliseconds;
