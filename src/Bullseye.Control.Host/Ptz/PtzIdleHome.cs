using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// Sends a camera home after it has been left alone for the time its setting names (<c>ptz.return_home_after</c>, per camera, in seconds;
/// zero is never). "Left alone" starts when the last lease on the camera ended. The setting and the camera are read when the time comes,
/// not when the lease ended, so a change in between counts. The move gives way to anyone who takes the camera meanwhile (it is tried again
/// on the next tick), is verified like any move home, and is attempted once: a camera that cannot go home is not asked every second. A camera with no way
/// home (<see cref="PtzCapabilities.NoWayHome"/>), or switched off away whose way home failed, is sent nothing: at the same time Bullseye counts it home.
/// </summary>
public sealed class PtzIdleHome(PtzLeases leases, PtzService service, PtzSessions sessions, SettingsStore settings, CameraStore cameras, PtzOptions options, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
    /// <summary>
    /// How long a camera Bullseye can only count home (no way home, or switched off away and its way home failed) waits when its
    /// <c>ptz.return_home_after</c> is 0. Its zones are paused while it is away and no person can say it is home, so 0 can't mean never for it: its zones
    /// would stay paused for good. Five minutes is longer than a camera's
    /// own return usually takes, and short enough that its zones are not off for long. No setting fits: <c>ptz.return_home_after</c> is the one, and 0 is
    /// its "never" for a camera that knows where it points.
    /// </summary>
    public static readonly TimeSpan CountedHomeFallback = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The idle time after which a camera is sent home, or counted home, from its resolved settings (<c>ptz.return_home_after</c>, <c>ptz.enabled</c>)
    /// and <paramref name="onlyCounted"/>: true when Bullseye can only count it home (<see cref="PtzService.OnlyCountedHome"/>). Null when nothing happens
    /// after idle: the time is 0 on a camera that can go home, or its PTZ controls are off and it is home or can go there. One only counted home is never
    /// left paused for good: at 0 it is counted home after <see cref="CountedHomeFallback"/>. Live's countdown (<see cref="PtzService"/>'s capabilities)
    /// reads the same rule.
    /// </summary>
    public static TimeSpan? ReturnHomeAfter(TimeSpan after, bool ptzEnabled, bool onlyCounted) =>
        !ptzEnabled && !onlyCounted ? null
        : after > TimeSpan.Zero ? after
        : onlyCounted ? CountedHomeFallback
        : null;

    private readonly ILogger _logger = loggers.CreateLogger(ControlLog.ApiCategory);

    /// <summary>
    /// One look at the idle cameras. The timer calls it every second; a test calls it after moving the clock. It never throws: whatever goes wrong with a camera
    /// is logged, and the next camera and the next tick go on.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            sessions.Sweep();
            service.ForgetDeletedCameras();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            string kind = error.GetType().Name;
            ControlLog.PtzReturnHomeFailed(_logger, "-", kind);
        }

        StopExpired();
        await ReturnHomeAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A lease of a person, a rule or autotrack that ran out: whoever held it may be gone with the camera still moving. Each camera's actor is told and does the rest.</summary>
    private void StopExpired()
    {
        foreach ((string camera, long epoch) in leases.TakeExpired())
        {
            try
            {
                service.StopExpired(camera, epoch);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                string kind = error.GetType().Name;
                ControlLog.PtzStopFailed(_logger, camera, kind);
            }
        }
    }

    private async Task ReturnHomeAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        foreach ((string camera, DateTimeOffset since) in leases.Idle())
        {
            try
            {
                if (cameras.Find(camera) is null)
                {
                    leases.ClearIdle(camera);
                    continue;
                }

                // PTZ controls switched off (ptz.enabled): a fixed camera has no home to go to. One only counted home is the exception (no way home,
                // or switched off away and its way home failed): it is counted home after the idle time all the same. Live's countdown reads the same time.
                EffectiveSettings resolved = settings.Resolve(camera).Settings;
                if (ReturnHomeAfter(resolved.PtzReturnHomeAfter, resolved.PtzEnabled, service.OnlyCountedHome(camera)) is not { } after)
                {
                    leases.ClearIdle(camera);
                    continue;
                }

                if (now - since < after)
                {
                    continue;
                }

                await service.ReturnHomeAsync(camera, cancellationToken).ConfigureAwait(false);
                leases.ClearIdle(camera);
            }
            catch (PtzProblemException failure) when (failure.Type == Problems.PtzBusy)
            {
                // Somebody has the camera, or something else is being done to it: later.
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                string kind = error.GetType().Name;
                ControlLog.PtzReturnHomeFailed(_logger, camera, kind);
                leases.ClearIdle(camera);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.IdleHomeTimer)
        {
            return;
        }

        // The tick is the wall clock's: it only decides when to look. What it looks at is read from the injected clock.
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), TimeProvider.System);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await RunOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // Nothing a tick does may end the loop.
                    string kind = error.GetType().Name;
                    ControlLog.PtzReturnHomeFailed(_logger, "-", kind);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
