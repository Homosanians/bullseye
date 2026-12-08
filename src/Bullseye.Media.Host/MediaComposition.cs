using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>The index of the volume as it was opened at the start: <paramref name="SetAside"/> is where one that could not be used went.</summary>
internal sealed record OpenedVolume(SegmentIndex Index, string? SetAside);

/// <summary>The registrations that file mode (<c>Program.cs</c>) and serve mode (<see cref="ServeHost"/>) share.</summary>
internal static class MediaComposition
{
    /// <summary>
    /// The index at the root of the volume, opened before the core is made (the core owns it from then on and closes it
    /// in its stop): <see cref="MediaCoreService.OpenIndex(FileSegmentStore, ILogger, TimeProvider, out string?)"/>, which lists no file.
    /// </summary>
    internal static OpenedVolume Volume(IServiceProvider services)
    {
        SegmentIndex index = MediaCoreService.OpenIndex(
            services.GetRequiredService<FileSegmentStore>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Host"),
            services.GetRequiredService<TimeProvider>(),
            out string? setAside);
        return new OpenedVolume(index, setAside);
    }

    /// <summary>The index of <see cref="Volume"/>; registered by its own factory, so the container disposes it as it did before.</summary>
    internal static SegmentIndex Index(IServiceProvider services) => services.GetRequiredService<OpenedVolume>().Index;

    /// <summary>Retention: deletes what the planner plans, through the volume's writing thread, measured on the core's meter.</summary>
    /// <remarks>A <c>Func&lt;string, VolumeFigures?&gt;</c> in the container stands in for the filesystem's own answer, so a test does not depend on the disk it runs on.</remarks>
    internal static RetentionExecutor Retention(IServiceProvider services)
    {
        MediaCore core = services.GetRequiredService<MediaCore>();
        FileSegmentStore store = services.GetRequiredService<FileSegmentStore>();
        return new RetentionExecutor(
            services.GetRequiredService<SegmentIndex>(),
            store,
            core.Writer.Post,
            () => core.Configuration,
            () => (services.GetService<Func<string, VolumeFigures?>>() ?? VolumeFigures.Read)(store.Root),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Bullseye.Media.Retention"),
            services.GetService<RetentionExecutorOptions>(),
            recordedBitsPerSecond: core.RecordedBitsPerSecond,

            // Read at each pass, never captured: a lock or an event footage set the control plane sends applies to the next pass.
            marks: () => new RetentionMarks(core.RetainedEvents(), core.Configuration.Locked) { EventsKnown = core.EventFootageKnown },
            meter: core.Meter,
            streamBitsPerSecond: core.StreamBitsPerSecond);
    }
}
