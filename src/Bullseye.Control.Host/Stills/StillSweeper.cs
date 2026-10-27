using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Stills;

/// <summary>
/// Every <see cref="StillCache.SweepEvery"/>, deletes the pictures made from footage that retention has removed since: a picture
/// older than its stream's oldest footage, and every picture of a camera that has no footage at all. A media core that does not
/// answer deletes nothing: not knowing is not a reason to throw away a picture. (What is served never depends on this sweep: a
/// picture is served only when the media core still holds its keyframe.)
/// </summary>
public sealed class StillSweeper(StillCache cache, IMediaCore media, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(StillCache.SweepEvery, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await SweepAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One sweep; returns how many pictures were deleted.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellation)
    {
        int deleted = 0;
        foreach (IGrouping<string, (string Camera, string Stream)> camera in cache.Streams().GroupBy(item => item.Camera, StringComparer.Ordinal))
        {
            Wire.ExtentReply extent;
            try
            {
                extent = await media.GetExtentAsync(new Wire.ExtentRequest { CameraId = camera.Key }, cancellation).ConfigureAwait(false);
            }
            catch (Exception error) when (error is MediaUnavailableException or MediaRefusedException)
            {
                continue;
            }

            foreach ((string _, string stream) in camera)
            {
                Wire.StreamRole role = stream == "main" ? Wire.StreamRole.Main : Wire.StreamRole.Sub;
                Wire.StreamExtent? footage = extent.Streams.FirstOrDefault(item => item.Role == role && item.Range is not null);
                long oldest = footage?.Range.StartUnixMs ?? long.MaxValue;
                deleted += cache.DeleteBefore(camera.Key, stream, oldest);
            }
        }

        if (deleted > 0)
        {
            ILogger logger = loggers.CreateLogger(ControlLog.HostCategory);
            ControlLog.StillsSwept(logger, deleted);
        }

        return deleted;
    }
}
