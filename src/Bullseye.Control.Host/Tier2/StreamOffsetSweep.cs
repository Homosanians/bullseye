using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// Queues the sub-to-main offset measurement (<see cref="Tier2Classes.Offset"/>, <see cref="StreamOffsets"/>): for each camera where a tier-2 module
/// is on, once it is due (<see cref="StreamOffsetRecorder.Due"/>: never measured, a day since, and past the back-off of attempts that measured nothing),
/// one job over the newest of its tracks that moved (<see cref="StreamOffsets.Around"/>), never a second while one waits. A camera with no such track
/// yet is looked at again on the next pass, nothing counted against it.
/// </summary>
public sealed class StreamOffsetSweep : BackgroundService
{
    /// <summary>How often a pass looks for cameras whose offset is due.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromMinutes(1);

    /// <summary>How long after its end a track is left alone: its recording is being written.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

    /// <summary>The most of a camera's newest tracks looked through for one that moved.</summary>
    public const int TracksLooked = 20;

    private readonly StreamOffsetRecorder _offsets;
    private readonly Tier2JobStore _queue;
    private readonly ObjectStore _objects;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public StreamOffsetSweep(StreamOffsetRecorder offsets, Tier2JobStore queue, ObjectStore objects, TimeProvider time, ILoggerFactory loggers)
    {
        _offsets = offsets ?? throw new ArgumentNullException(nameof(offsets));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = (loggers ?? throw new ArgumentNullException(nameof(loggers))).CreateLogger(ControlLog.AiCategory);
    }

    /// <summary>The cameras whose offset is measured: those where a tier-2 module is on. Without it, none.</summary>
    public Func<IReadOnlyList<string>>? Cameras { get; init; }

    /// <summary>The clock the passes are paced by.</summary>
    public TimeProvider Pace { get; init; } = TimeProvider.System;

    /// <summary>
    /// One look: a waiting job of a camera no module is on for any more goes, and each camera whose offset is due and that has none waiting gets one.
    /// Returns how many it queued.
    /// </summary>
    public int Pass()
    {
        IReadOnlyList<string> cameras = Cameras?.Invoke() ?? [];
        IReadOnlySet<string> waiting = _queue.CamerasWith(ModuleTableRules.Core, Tier2Classes.Offset);
        if (waiting.Any(camera => !cameras.Contains(camera, StringComparer.Ordinal)))
        {
            // Its modules went off: the AI host would refuse it, and the core's own job would be asked again for ever.
            _queue.DeleteOutside(Tier2Classes.Offset, cameras);
        }

        DateTimeOffset now = _time.GetUtcNow();
        var jobs = new List<Tier2NewJob>();
        foreach (string camera in cameras)
        {
            if (waiting.Contains(camera) || !_offsets.Due(camera) || Window(camera, now) is not { } window)
            {
                continue;
            }

            jobs.Add(new Tier2NewJob(null, camera, ModuleTableRules.Core, Tier2Classes.Offset, window.From, window.To, []) { Turn = jobs.Count });
        }

        return _queue.EnqueueAll(jobs).Count;
    }

    /// <summary>The window over the camera's newest track that moved, ended at least <see cref="Settle"/> ago and started within <see cref="StreamOffsets.Refresh"/>; null with none.</summary>
    private (DateTimeOffset From, DateTimeOffset To)? Window(string camera, DateTimeOffset now) =>
        _objects.DetectorEnded(camera, now - StreamOffsets.Refresh, now - Settle, TracksLooked)
            .Select(track => StreamOffsets.Around(track.Start, track.End!.Value, Tier2Moments.Boxes(track.BoxPath)))
            .FirstOrDefault(window => window is not null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    Pass();
                }
                catch (Exception error) when (error is SqliteException or IOException)
                {
                    ControlLog.Tier2PassFailed(_logger, error.GetType().Name);
                }

                await Task.Delay(PassEvery, Pace, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
