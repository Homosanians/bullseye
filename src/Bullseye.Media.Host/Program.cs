using Bullseye.Diagnostics;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// The media core process: the composition root. It records every configured stream to
// fragmented-MP4 segment files and keeps a GOP cache per stream.
// Exit codes: 0 = stopped in order, 2 = bad arguments or configuration.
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

builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(configuration);
builder.Services.AddSingleton<ISegmentStore>(new FileSegmentStore(configuration.VolumeRoot));
builder.Services.AddSingleton(services => new MediaCore(
    services.GetRequiredService<HostConfiguration>(),
    services.GetRequiredService<ISegmentStore>(),
    services.GetRequiredService<ILoggerFactory>(),
    services.GetRequiredService<TimeProvider>(),
    Environment.GetEnvironmentVariable));
builder.Services.AddHostedService<MediaCoreService>();

using IHost host = builder.Build();
await host.RunAsync().ConfigureAwait(false);
return 0;
