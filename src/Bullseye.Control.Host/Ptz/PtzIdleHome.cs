using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// Sends a camera home after it has been left alone for the time its setting names (<c>ptz.return_home_after</c>, per camera, in seconds;
/// zero is never). "Left alone" starts when the last lease on the camera ended. The setting and the camera are read when the time comes,
/// not when the lease ended, so a change in between counts. The move gives way to anyone who takes the camera meanwhile (it is tried again
/// on the next tick), is verified like any move home, and is attempted once: a camera that cannot go home is not asked every second.
/// </summary>
public sealed class PtzIdleHome(PtzLeases leases, PtzService service, PtzSessions sessions, SettingsStore settings, CameraStore cameras, PtzOptions options, TimeProvider time, ILoggerFactory loggers) : BackgroundService
{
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

        await StopExpiredAsync(cancellationToken).ConfigureAwait(false);
        await ReturnHomeAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A lease of a person or a rule that ran out: whoever held it may be gone with the camera still moving. The stops go out four at a time, each with a limit
    /// of its own, so one hung camera does not hold the others back.
    /// </summary>
    private async Task StopExpiredAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Parallel.ForEachAsync(
                leases.TakeExpired(),
                new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
                async (expired, token) =>
                {
                    using var limit = new CancellationTokenSource(options.StopLimit, time);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, token);
                    try
                    {
                        await service.StopExpiredAsync(expired.Camera, expired.Epoch, linked.Token).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
                    {
                        string kind = error.GetType().Name;
                        ControlLog.PtzStopFailed(_logger, expired.Camera, kind);
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping.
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

                TimeSpan after = settings.Resolve(camera).Settings.PtzReturnHomeAfter;
                if (after <= TimeSpan.Zero)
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
