namespace Bullseye.Control.Host.Time;

/// <summary>
/// Runs the box's time (its NTP status) and the watch over the cameras' clocks as one hosted service, so that a test that counts the
/// clock's timers (the media link's tests do) can leave the pair out of the host and put it back only where it wants the real thing.
/// </summary>
public sealed class ClockServices(BoxTimeService boxTime, CameraClockWatch cameraClocks) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await boxTime.StartAsync(cancellationToken).ConfigureAwait(false);
        await cameraClocks.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await cameraClocks.StopAsync(cancellationToken).ConfigureAwait(false);
        await boxTime.StopAsync(cancellationToken).ConfigureAwait(false);
    }
}
