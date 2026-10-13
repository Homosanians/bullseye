using Bullseye.Media.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Host;

/// <summary>
/// Runs the media core for as long as the process lives: puts right what a crash left on the volume, starts it, writes the status lines at
/// the start and then once a minute, and stops it in order when the host is told to stop
/// (Ctrl+C or SIGTERM), so every open segment is completed before the process ends.
/// </summary>
internal sealed class MediaCoreService(MediaCore core, FileSegmentStore store, ILogger<MediaCoreService> logger, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        RecoverVolume();
        core.Start();
        core.LogStatus();
        try
        {
            using var timer = new PeriodicTimer(StatusInterval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                core.LogStatus();
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
        finally
        {
            await core.StopAsync().ConfigureAwait(false);
            core.LogStatus();
        }
    }

    /// <summary>Before anything records: what a crash or a power failure left half-named on the volume is put right.</summary>
    private void RecoverVolume()
    {
        PartialFileRecovery recovery = store.RecoverPartialFiles();
        if (recovery.Restored.Count + recovery.Removed.Count + recovery.Failed.Count > 0)
        {
            HostLog.VolumeRecovered(logger, recovery.Restored.Count, recovery.Removed.Count, recovery.Failed.Count);
        }

        foreach (string file in recovery.Failed)
        {
            HostLog.PartialFileLeft(logger, file);
        }
    }
}
