using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// The way home of a camera that can't say where it points and whose own home does not work (undo the moves). The box keeps the moves it
/// sent since the camera was last home (<see cref="PtzMoveLedger"/>, fed by <see cref="ReportingPtz"/>) and goes home by sending them backwards. When it
/// can't (a move it could not undo, a send whose outcome is unknown), the camera stays away and Live says so, until a person says it is home.
/// </summary>
public sealed partial class PtzService
{
    /// <summary>The camera's ledger, made on its first move.</summary>
    private PtzMoveLedger Ledger(string cameraId) => _ledgers.GetOrAdd(cameraId, _ => new PtzMoveLedger());

    /// <summary>True when the camera goes home only by undoing moves and something it can't undo moved it: its position is unknown.</summary>
    private bool PositionUnknown(string cameraId, PtzCapabilities caps) =>
        caps.UndoesMoves && _ledgers.TryGetValue(cameraId, out PtzMoveLedger? ledger) && ledger.Broken;

    /// <summary>True when the camera's position is unknown (<see cref="PtzCapabilitiesView.PositionUnknown"/>).</summary>
    public bool PositionUnknown(string cameraId) =>
        cameras.Find(cameraId) is { } camera && store.Capabilities(cameraId) is { } stored && PositionUnknown(cameraId, Effective(camera, stored));

    /// <summary>
    /// A person with the PTZ permission says the camera is home (Live's "Camera is home"): the box counts it home again, its zones apply, and the moves
    /// from here are undone from here. Nothing is sent to the camera.
    /// </summary>
    public PtzActionResult ConfirmHome(string cameraId)
    {
        _ = Camera(cameraId);
        Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.SetHome, true);
        return new PtzActionResult(true, true, "Bullseye counts the camera as home again. Its zones apply.");
    }

    /// <summary>
    /// One move of the way back, as the click's steps send theirs (<see cref="StartSend"/>): its answer is waited for no longer than the send timeout, and one
    /// not answered by then counts as sent, as the ledger counts it. Returns the send still under way then; null when it was answered. A refusal is thrown.
    /// </summary>
    private async Task<Task?> SendBackAsync(string cameraId, Func<CancellationToken, Task> send, CancellationToken cancellationToken)
    {
        SentMove sent = StartSend(cameraId, send);
        return await AnsweredInTimeAsync(cameraId, "undo", sent.Sending, cancellationToken).ConfigureAwait(false) ? null : sent.Sending;
    }

    /// <summary>
    /// Sends the moves since home backwards, last first, through the camera's session (the values as the camera got them, so the axis corrections and the
    /// scaling are not applied twice), each relative step given the camera's step time and each continuous one timed here and stopped. Once all ran and the
    /// camera settled, it is home. The way back is itself noted like any move: a person who takes the camera half way leaves a ledger that still adds up.
    /// </summary>
    private async Task<PtzActionResult> UndoMovesAsync(string cameraId, IPtz ptz, PtzScriptHandle script, PtzCapabilities caps, CancellationToken cancellationToken)
    {
        PtzMoveLedger ledger = Ledger(cameraId);
        if (ledger.Moving(time.GetUtcNow()))
        {
            // A continuous move still running ends first, so that what is undone is what it ran.
            await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(true, true, call), cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<PtzUndoMove>? back = ledger.Undo(time.GetUtcNow(), Spaces(ptz.Node));
        if (back is null)
        {
            throw PtzProblemException.Unsupported(
                "Position unknown, zones paused",
                "This camera can't say where it points, and it was moved in a way Bullseye can't undo. Turn it home yourself, then choose Camera is home on Live.");
        }

        IEnumerable<PtzUndoMove> steps = caps.CanMoveDiagonally ? back : back.SelectMany(step => step.PerAxis());
        foreach (PtzUndoMove step in steps)
        {
            if (step.Kind == PtzUndoKind.Relative)
            {
                Task? late = await SendBackAsync(cameraId, call => ptz.RelativeMoveAsync(new PtzRelativeMove(step.Pan, step.Tilt, step.Zoom, step.Fov), call), cancellationToken).ConfigureAwait(false);
                script.Moved();

                // A step given up on still lands (the fence camera's come seconds late): the next one goes after it, as the click's steps do.
                await LandedAsync(late, cancellationToken).ConfigureAwait(false);
                await options.Pause(StepWait(caps), cancellationToken).ConfigureAwait(false);
                continue;
            }

            _ = await SendBackAsync(cameraId, call => ptz.ContinuousMoveAsync(step.Pan, step.Tilt, step.Zoom ?? 0, step.Length, call), cancellationToken).ConfigureAwait(false);
            script.Moved();
            try
            {
                await options.Pause(step.Length, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                using var bound = new CancellationTokenSource(options.StopSendTimeout, time);
                try
                {
                    await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(true, true, call), bound.Token).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is PtzProblemException or OperationCanceledException)
                {
                    // The camera's own timeout, the step's length, ends it: the ledger counts with that.
                    ControlLog.PtzStopFailed(_logger, cameraId, failure is PtzProblemException problem ? problem.Type : "no answer in time");
                }
            }
        }

        if (back.Count > 0)
        {
            await options.Pause(PtzHomeState.SettleAfter, cancellationToken).ConfigureAwait(false);
        }

        Report(cameraId, PtzCommandKind.HomeReached, PtzOperation.GoHome, true);
        return new PtzActionResult(
            true,
            false,
            back.Count == 0
                ? "The camera has not moved since it was home."
                : "Bullseye undid its own moves to bring the camera home. The camera can't say where it points, so arrival can't be confirmed.");
    }
}
