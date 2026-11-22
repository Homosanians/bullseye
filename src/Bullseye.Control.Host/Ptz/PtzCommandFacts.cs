using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Onvif;

namespace Bullseye.Control.Host.Ptz;

/// <summary>What a fact about a camera's PTZ says (1d D26).</summary>
public enum PtzCommandKind
{
    /// <summary>The box sent the camera a command that moves it.</summary>
    Move,

    /// <summary>A go-home (or a new home set where the camera points) that the camera took, with what its read-back came to.</summary>
    HomeReached,

    /// <summary>The box sent the camera a stop.</summary>
    Stop,
}

/// <summary>
/// One command the box sent a camera, as <see cref="PtzService.CommandSent"/> reports it. <paramref name="Operation"/> and <paramref name="Holder"/> are its origin: the
/// lease holder (an operator's session, the idle return home, a rule) and what was asked for. Server-driven autotrack (block 1k) will mark its own moves by them.
/// </summary>
/// <param name="HomeMatches">For <see cref="PtzCommandKind.HomeReached"/>: false only when a read-back saw the camera somewhere other than its home.</param>
/// <param name="Holds">For a continuous <see cref="PtzCommandKind.Move"/>: how long the camera keeps moving on it unless stopped (its own timeout); null for a move that ends by itself.</param>
public sealed record PtzCommandFact(string CameraId, PtzCommandKind Kind, PtzOperation Operation, PtzHolder? Holder, DateTimeOffset At, bool HomeMatches = false, TimeSpan? Holds = null);

/// <summary>Which of a camera's PTZ commands move it. Every method of <see cref="IPtz"/> is in exactly one set; a test fails for one that is in neither.</summary>
public static class PtzCommandKinds
{
    /// <summary>Continuous (except all zeros, which is a stop), relative and absolute moves, going to a preset and going home.</summary>
    public static IReadOnlySet<string> Moves { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IPtz.ContinuousMoveAsync),
        nameof(IPtz.RelativeMoveAsync),
        nameof(IPtz.AbsoluteMoveAsync),
        nameof(IPtz.GotoPresetAsync),
        nameof(IPtz.GotoHomeAsync),
    };

    /// <summary>A stop ends a move (a continuous move of all zeros is one too): the settle starts from it.</summary>
    public static IReadOnlySet<string> Stops { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IPtz.StopAsync),
    };

    /// <summary>Reads, and writes to the camera's preset list and home, which leave it where it points.</summary>
    public static IReadOnlySet<string> NotMoves { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(IPtz.GetStatusAsync),
        nameof(IPtz.GetPresetsAsync),
        nameof(IPtz.SetPresetAsync),
        nameof(IPtz.RemovePresetAsync),
        nameof(IPtz.SetHomeAsync),
    };
}

/// <summary>
/// The camera's session as <see cref="PtzService"/> hands it out: each moving command is reported before it goes, whoever sends it (the actor's joystick moves,
/// click-to-move, presets, home, calibration, the self-test). Before, because a send that times out may still have moved the camera, and away is the safe side.
/// A continuous move carries the camera's own timeout, so that a held joystick reads as one move. A stop ends one, so it is reported only once the camera took it:
/// a stop that fails leaves the camera moving until its own timeout, and the AI host must not hear "stopped" before that.
/// </summary>
internal sealed class ReportingPtz(
    IPtz inner,
    Action<PtzCommandKind, TimeSpan?> report,
    Action? beforeMove = null,
    PtzMoveLedger? ledger = null,
    Func<DateTimeOffset>? now = null,
    Func<bool>? stepsIgnored = null) : IPtz
{
    /// <summary>Reports a move after the gate (a camera with a privacy mask does not turn: it throws) has let it through.</summary>
    private void Moving(TimeSpan? holds)
    {
        beforeMove?.Invoke();
        report(PtzCommandKind.Move, holds);
    }

    private DateTimeOffset Now => now?.Invoke() ?? DateTimeOffset.UtcNow;

    /// <summary>
    /// Sends a move and notes it in the camera's ledger once the camera took it (<see cref="PtzMoveLedger"/>). What a send that did not answer well means
    /// follows the box's rules for every move: a camera that refused it with a fault did not move; one given up on (no answer in time) counts as sent, as
    /// the camera loop's moves and the click's steps count it (the fence camera lands its steps seconds late); anything else (an answer that can't be read)
    /// leaves the position unknown. A move that leads somewhere the ledger can't follow (<paramref name="breaks"/>) breaks it whenever it may have gone.
    /// </summary>
    private async Task Sent(Func<Task> send, Action<DateTimeOffset>? taken, string? breaks = null)
    {
        try
        {
            await send().ConfigureAwait(false);
        }
        catch (Exception error) when (ledger is not null)
        {
            bool refused = error is OnvifException { Failure: OnvifFailure.Fault or OnvifFailure.LoginRejected or OnvifFailure.HttpStatus };
            bool givenUp = error is OperationCanceledException or TimeoutException or OnvifException { Failure: OnvifFailure.Unreachable };
            if (!refused)
            {
                Took(givenUp ? taken : null, breaks ?? (givenUp ? null : "a move whose answer could not be read"));
            }

            throw;
        }

        Took(taken, breaks);
    }

    private void Took(Action<DateTimeOffset>? taken, string? breaks)
    {
        if (ledger is null)
        {
            return;
        }

        if (breaks is not null)
        {
            ledger.Break(breaks);
        }
        else
        {
            taken?.Invoke(Now);
        }
    }

    public PtzNode Node => inner.Node;

    public async Task ContinuousMoveAsync(double pan, double tilt, double zoom, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (pan == 0 && tilt == 0 && zoom == 0)
        {
            // A stop: reported once the camera took it.
            await inner.ContinuousMoveAsync(pan, tilt, zoom, timeout, cancellationToken).ConfigureAwait(false);
            ledger?.Stopped(Now);
            report(PtzCommandKind.Stop, null);
            return;
        }

        TimeSpan holds = PtzMessages.CameraTimeout(timeout);
        Moving(holds);
        await Sent(() => inner.ContinuousMoveAsync(pan, tilt, zoom, timeout, cancellationToken), at => ledger!.Continuous(at, pan, tilt, zoom, holds)).ConfigureAwait(false);
    }

    public async Task StopAsync(bool panTilt, bool zoom, CancellationToken cancellationToken)
    {
        // A stop that fails leaves a continuous move to the camera's own timeout, which the ledger already counts with.
        await inner.StopAsync(panTilt, zoom, cancellationToken).ConfigureAwait(false);
        ledger?.Stopped(Now);
        report(PtzCommandKind.Stop, null);
    }

    public Task RelativeMoveAsync(PtzRelativeMove move, CancellationToken cancellationToken)
    {
        Moving(null);
        // A camera whose steps were seen not to turn it (PtzStepsRecord) does not move on one, answered or not: nothing to undo.
        return Sent(
            () => inner.RelativeMoveAsync(move, cancellationToken),
            at =>
            {
                if (stepsIgnored?.Invoke() != true)
                {
                    ledger!.Relative(at, move.Pan, move.Tilt, move.Zoom, move.Fov);
                }
            });
    }

    public Task AbsoluteMoveAsync(PtzPosition position, CancellationToken cancellationToken)
    {
        Moving(null);
        return Sent(() => inner.AbsoluteMoveAsync(position, cancellationToken), null, "a move to a position");
    }

    public Task<PtzStatus> GetStatusAsync(CancellationToken cancellationToken) => inner.GetStatusAsync(cancellationToken);

    public Task<IReadOnlyList<PtzPreset>> GetPresetsAsync(CancellationToken cancellationToken) => inner.GetPresetsAsync(cancellationToken);

    public Task GotoPresetAsync(string token, CancellationToken cancellationToken)
    {
        Moving(null);
        return Sent(() => inner.GotoPresetAsync(token, cancellationToken), null, "a move to a preset");
    }

    public Task<string?> SetPresetAsync(string? name, string? token, CancellationToken cancellationToken) => inner.SetPresetAsync(name, token, cancellationToken);

    public Task RemovePresetAsync(string token, CancellationToken cancellationToken) => inner.RemovePresetAsync(token, cancellationToken);

    public Task GotoHomeAsync(CancellationToken cancellationToken)
    {
        Moving(null);

        // Where the camera's own home works, the go-home that follows resets the ledger; elsewhere it leads nowhere known.
        return Sent(() => inner.GotoHomeAsync(cancellationToken), null, "the camera's own home");
    }

    public Task SetHomeAsync(CancellationToken cancellationToken) => inner.SetHomeAsync(cancellationToken);

    public void Dispose() => inner.Dispose();
}
