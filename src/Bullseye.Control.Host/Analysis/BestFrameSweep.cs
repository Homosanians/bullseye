using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Every <see cref="Every"/>, deletes the best frames taken before each camera's oldest sub-stream footage (D15), or its main stream's when
/// the sub stream has none: the frame of an object whose footage is gone goes too. Each camera's refs are cleared in one transaction and
/// their files deleted; then its day folders before the day of that footage, which also takes the files no row refers to. A camera with
/// no footage at all loses every best frame. The folder is then held under its cap. A camera the media core does not answer for is left
/// as it is.
/// </summary>
public sealed class BestFrameSweep(ObjectStore objects, BestFrameStore frames, IMediaCore media, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>How often the sweep runs (D15: 10 min), a constant of the plan, not a setting.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    /// <summary>For a camera with no footage: past now by this, so that a best frame stamped by a clock a little ahead goes too.</summary>
    private static readonly TimeSpan NoFootageReach = TimeSpan.FromDays(1);

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.AiCategory);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One sweep; returns how many best frames were deleted.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken cancellation)
    {
        int deleted = 0;
        foreach (string camera in frames.Cameras())
        {
            Wire.ExtentReply extent;
            try
            {
                extent = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = camera }, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
            {
                continue;
            }

            // The sub stream's footage, which the detector reads; the main stream's when the sub stream has none; none at all when
            // neither has, and then every best frame of the camera is older than its footage.
            Wire.StreamExtent? footage = extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Sub && stream.Range is not null)
                ?? extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Main && stream.Range is not null);
            DateTimeOffset? oldest = footage is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(footage.Range.StartUnixMs);

            try
            {
                IReadOnlyList<string> taken = objects.TakeBestFramesBefore(camera, oldest ?? time.GetUtcNow() + NoFootageReach);
                frames.Delete(taken);
                deleted += taken.Count;

                // The files no row refers to (a write to the log that failed, a row purged in a crash): by their day folders.
                deleted += frames.DeleteDaysBefore(camera, oldest);
            }
            catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException)
            {
                ControlLog.BestFramesNotSwept(_logger, camera, error.GetType().Name);
            }
        }

        try
        {
            frames.KeepUnderCap();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.BestFrameNotDeleted(_logger, error.GetType().Name);
        }

        return deleted;
    }
}
