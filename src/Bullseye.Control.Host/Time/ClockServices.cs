using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Time;

/// <summary>
/// Runs the box's time (its NTP status) and the watch over the cameras' clocks as one hosted service, so that a test that counts the
/// clock's timers (the media link's tests do) can leave the pair out of the host and put it back only where it wants the real thing.
/// </summary>
public sealed class ClockServices(BoxTimeService boxTime, CameraClockWatch cameraClocks, TimeProvider time) : IHostedService, IStopsInParts
{
    private readonly PartsInTurn _parts = new(time);

    IReadOnlyList<(string Name, TimeSpan Took)> IStopsInParts.Stopped => _parts.Stopped;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await boxTime.StartAsync(cancellationToken).ConfigureAwait(false);
        await cameraClocks.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task StopAsync(CancellationToken cancellationToken) => _parts.StopAsync([cameraClocks, boxTime], cancellationToken);
}
