using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// Queues the sub-to-main offset measurement (<see cref="Tier2Classes.Offset"/>, <see cref="StreamOffsets"/>).
/// </summary>
public sealed class StreamOffsetSweep : BackgroundService
{
    /// <summary>How often a pass looks for cameras whose offset is due.</summary>
    public static readonly TimeSpan PassEvery = TimeSpan.FromMinutes(1);

    /// <summary>How long after its end a track is left alone: its recording is being written.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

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

    /// <summary>One look; returns how many jobs it queued.</summary>
    public int Pass() => 0;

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
