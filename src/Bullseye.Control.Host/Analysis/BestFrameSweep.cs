using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Every <see cref="Every"/>, deletes the best frames taken before each camera's oldest sub-stream footage (D15), or its main stream's when
/// the sub stream has none: the frame of an object whose footage is gone goes too. Each camera's refs are cleared in one transaction and
/// their files deleted; then its day folders before the day of that footage, which also takes the files no row refers to. A camera with
/// no footage at all, and one the media core does not answer for, are left as they are. The folder is then held under its cap.
/// </summary>
public sealed class BestFrameSweep(ObjectStore objects, BestFrameStore frames, IMediaCore media, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>How often the sweep runs (D15: 10 min), a constant of the plan, not a setting.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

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

    /// <summary>One sweep; returns how many best frames were deleted. No camera's failure ends it, nor the service.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken cancellation)
    {
        int deleted = 0;
        IReadOnlyList<string> cameras;
        try
        {
            cameras = frames.Cameras();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ControlLog.BestFramesNotSwept(_logger, "-", error.GetType().Name);
            return 0;
        }

        foreach (string camera in cameras)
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

            // The sub stream's footage, which the detector reads; the main stream's when the sub stream has none. A camera with no
            // footage at all (recording Never, Events only before its first event, just adopted) keeps its best frames: they are the
            // only evidence it has, and only the cap takes them.
            Wire.StreamExtent? footage = extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Sub && stream.Range is not null)
                ?? extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Main && stream.Range is not null);
            if (footage is null)
            {
                continue;
            }

            DateTimeOffset oldest = DateTimeOffset.FromUnixTimeMilliseconds(footage.Range.StartUnixMs);
            try
            {
                IReadOnlyList<string> taken = objects.TakeBestFramesBefore(camera, oldest);
                frames.Delete(taken);
                deleted += taken.Count;

                // The files no row refers to (a write to the log that failed, a row purged in a crash): by their day folders.
                deleted += frames.DeleteDaysBefore(camera, oldest);
            }
            catch (Exception error) when (error is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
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
