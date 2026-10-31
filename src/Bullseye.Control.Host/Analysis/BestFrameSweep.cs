using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Every <see cref="Every"/>, deletes the best frames taken before each camera's oldest sub-stream footage (D15): the frame of an object
/// whose footage is gone goes too. Each camera's refs are cleared in one transaction, then the files are deleted, and the folder is held
/// under its cap. A camera the media core does not answer for, or whose sub stream has no footage (it may record the main stream only),
/// is left as it is.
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

            if (extent.Streams.FirstOrDefault(stream => stream.Role == Wire.StreamRole.Sub && stream.Range is not null) is not { } sub)
            {
                continue;
            }

            try
            {
                IReadOnlyList<string> taken = objects.TakeBestFramesBefore(camera, DateTimeOffset.FromUnixTimeMilliseconds(sub.Range.StartUnixMs));
                frames.Delete(taken);
                deleted += taken.Count;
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
