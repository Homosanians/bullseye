using System.Collections.Concurrent;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// The cameras whose PTZ controls were switched off (<c>ptz.enabled</c>) while away from home, and are not fixed yet: going home, or not known to be home
/// (the way home failed or there is none), until its idle time ran out and Bullseye counts it home (<see cref="PtzIdleHome.ReturnHomeAfter"/>). Until then the camera still counts as away, its zones paused, as a
/// PTZ camera's are. Kept in memory, as the home tracker's state is.
/// </summary>
public sealed class PtzParking
{
    /// <summary>True: on its way home; false: its position is unknown.</summary>
    private readonly ConcurrentDictionary<string, bool> _cameras = new(StringComparer.Ordinal);

    /// <summary>A camera went in or out, or from going home to unknown: the analysis and the home tracker read it again.</summary>
    public event Action? Changed;

    /// <summary>The camera's switch is off but it is not fixed yet: it is going home, or its position is unknown.</summary>
    public bool Holds(string cameraId) => _cameras.ContainsKey(cameraId);

    /// <summary>The camera's switch is off and it could not be taken home: it stays away until it is counted home.</summary>
    public bool Unknown(string cameraId) => _cameras.TryGetValue(cameraId, out bool going) && !going;

    internal void Going(string cameraId) => Set(cameraId, true);

    internal void Lost(string cameraId) => Set(cameraId, false);

    internal void Forget(string cameraId)
    {
        if (_cameras.TryRemove(cameraId, out _))
        {
            Changed?.Invoke();
        }
    }

    private void Set(string cameraId, bool going)
    {
        if (_cameras.TryGetValue(cameraId, out bool was) && was == going)
        {
            return;
        }

        _cameras[cameraId] = going;
        Changed?.Invoke();
    }
}

public sealed partial class PtzService
{
    /// <summary>How long the way home of a camera switched off waits for whoever holds it (a person's lease running out, a follow letting go).</summary>
    internal static readonly TimeSpan SwitchOffHoldWait = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Takes a camera whose PTZ controls were just switched off home, through the move home (its own home, or the home Bullseye keeps), as the box: its
    /// zones apply only once it is there. One that can't be taken home, or has no way home at all (<see cref="PtzCapabilities.NoWayHome"/>: it is sent
    /// nothing), stays "position unknown" until it is counted home once its idle time ran out
    /// (<see cref="PtzIdleHome"/>). True when it is home. Never throws for the camera's sake.
    /// </summary>
    public async Task<bool> ReturnSwitchedOffAsync(string cameraId, CancellationToken cancellationToken)
    {
        if (parking is null)
        {
            return false;
        }

        parking.Going(cameraId);
        PtzHolder holder = PtzHolder.System("ptz-off");
        bool home = false;
        try
        {
            if (!PositionUnknown(cameraId) && !NoWayHome(cameraId))
            {
                long begun = TimeProvider.System.GetTimestamp();
                while (true)
                {
                    try
                    {
                        PtzActionResult went = await GoHomeAsync(cameraId, holder, PtzLeases.SystemPriority, cancellationToken).ConfigureAwait(false);

                        // At home, or home taken by a camera that can't say where it points; not one seen elsewhere.
                        home = went.Ok && (went.Verified || went.Position is null);
                        ControlLog.PtzReturnedHome(_logger, cameraId, went.Ok, went.Verified);
                        break;
                    }
                    catch (PtzProblemException busy) when (busy.Type == Problems.PtzBusy && TimeProvider.System.GetElapsedTime(begun) < SwitchOffHoldWait)
                    {
                        // A person's lease runs out, or a follow lets go: then home.
                        await options.Pause(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (PtzProblemException failure)
        {
            ControlLog.PtzReturnHomeFailed(_logger, cameraId, failure.Type);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            ControlLog.PtzReturnHomeFailed(_logger, cameraId, "someone took the camera");
        }
        finally
        {
            leases.Release(cameraId, holder);
        }

        if (!SwitchedOff(cameraId) || home)
        {
            // Switched on again meanwhile, or home: nothing is held.
            parking.Forget(cameraId);
        }
        else
        {
            // Away and not put home: counted home once its idle time runs out from here, so its zones never stay paused for good.
            leases.LeftAway(cameraId, time.GetUtcNow());
            parking.Lost(cameraId);
        }

        return home;
    }
}

/// <summary>
/// Watches the PTZ controls switch: a camera switched off while away from home (the home tracker's view, or a position unknown) is taken home first,
/// and counts as fixed only then (<see cref="PtzService.ReturnSwitchedOffAsync"/>). One switched off at home is fixed at once. One switched on again is let go.
/// </summary>
public sealed class PtzSwitchWatch(SettingsStore settings, CameraStore cameras, PtzStore store, PtzService ptz, PtzParking parking, Analysis.PtzHomeTracker tracker) : IHostedService, IDisposable
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _off = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<string, Task> _returns = new(StringComparer.Ordinal);

    /// <summary>The way home under way for the camera, for a test to wait on; a done task when there is none.</summary>
    public Task Returning(string cameraId) => _returns.TryGetValue(cameraId, out Task? going) ? going : Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            // Switched off before the box started: fixed, as it was.
            foreach (CameraRecord camera in cameras.List())
            {
                if (ptz.SwitchedOff(camera.Id))
                {
                    _off.Add(camera.Id);
                }
            }
        }

        settings.Changed += Look;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        settings.Changed -= Look;
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        settings.Changed -= Look;
        _stopping.Dispose();
    }

    /// <summary>The settings changed: each camera switched off since is taken home if it is away, each switched on again is let go.</summary>
    public void Look()
    {
        var away = new List<string>();
        lock (_gate)
        {
            foreach (CameraRecord camera in cameras.List())
            {
                bool off = ptz.SwitchedOff(camera.Id);
                if (off && _off.Add(camera.Id))
                {
                    if (store.Capabilities(camera.Id)?.CanMove == true && (tracker.Away(camera.Id) || ptz.PositionUnknown(camera.Id)))
                    {
                        away.Add(camera.Id);
                    }
                }
                else if (!off && _off.Remove(camera.Id))
                {
                    parking.Forget(camera.Id);
                }
            }
        }

        foreach (string camera in away)
        {
            // Held at once, before the way home starts: the analysis keeps the camera away meanwhile.
            parking.Going(camera);
            _returns[camera] = Task.Run(() => ptz.ReturnSwitchedOffAsync(camera, _stopping.Token));
        }
    }
}
