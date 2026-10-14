using Bullseye.Diagnostics;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// The media core process: the composition root. It records every configured stream to
// fragmented-MP4 segment files and keeps a GOP cache per stream.
// Exit codes: 0 = stopped in order, 1 = stopped, but a receiver or the writing thread did not finish in time,
// 2 = bad arguments or configuration, 3 = the segment index of the volume cannot be used (nothing was recorded).
const string Usage = """
    usage: Bullseye.Media.Host <configuration.json>
    The configuration names the volume root, the segment length, the log rules and the cameras;
    see tools/CameraSim/recorder.example.json. Camera logins are read from environment variables,
    never from the file. Stop with Ctrl+C or SIGTERM: open segments are completed first.
    """;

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
builder.Services.AddSingleton(services => MediaCoreService.OpenIndex(
    services.GetRequiredService<FileSegmentStore>(),
    services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"),
    services.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton(services => new MediaCore(
    services.GetRequiredService<HostConfiguration>(),
    services.GetRequiredService<ISegmentStore>(),
    services.GetRequiredService<ILoggerFactory>(),
    services.GetRequiredService<TimeProvider>(),
    Environment.GetEnvironmentVariable,
    workingSet: null,
    options: new MediaCoreOptions { Index = services.GetRequiredService<SegmentIndex>() }));

// Retention: deletes what the planner plans, through the volume's writing thread, measured on the core's meter.
builder.Services.AddSingleton(services =>
{
    MediaCore core = services.GetRequiredService<MediaCore>();
    FileSegmentStore store = services.GetRequiredService<FileSegmentStore>();
    return new RetentionExecutor(
        services.GetRequiredService<SegmentIndex>(),
        store,
        core.Writer.Post,
        () => core.Configuration,
        () => VolumeFigures.Read(store.Root),
        services.GetRequiredService<TimeProvider>(),
        services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Retention"),
        recordedBitsPerSecond: core.RecordedBitsPerSecond,
        meter: core.Meter);
});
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
