using Microsoft.Extensions.Hosting;

namespace Bullseye.Media.Host;

/// <summary>
/// Runs the media core for as long as the process lives: starts it, writes the status lines at
/// the start and then once a minute, and stops it in order when the host is told to stop
/// (Ctrl+C or SIGTERM), so every open segment is completed before the process ends.
/// </summary>
internal sealed class MediaCoreService(MediaCore core, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan StatusInterval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
}
