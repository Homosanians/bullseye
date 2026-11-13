using System.Diagnostics;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

// A part of PtzService (it needs the camera's lease, its loop and its session), kept beside the rest of autotrack.
namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// The response measurement (1k D8, spec "per-camera command→motion delay at adoption"): how the camera answers its commands, measured on it and kept with its
/// capabilities.
/// <list type="bullet">
/// <item><b>A step:</b> a quarter of the view on pan, toward the side of the range with room, by an absolute move (else a relative one). The delay is from the
/// send to the first change of the position read back; the step time to the read at which it settled.</item>
/// <item><b>Speeds:</b> on each axis, one at a time, a continuous move at each of <see cref="ResponseVelocities"/>, each toward the side with room from where the
/// camera is then; the position is read every <see cref="ResponsePoll"/> for <see cref="PtzOptions.ResponseSample"/> after it sets off, and the slope is the
/// axis's speed, turned into shares of the widest picture by the axis's calibrated view share. An axis whose view is not calibrated is not turned.</item>
/// </list>
/// The camera is held under a person's lease of its own (the client <see cref="ResponseClient"/>) in one script that yields to moves: any control a person presses
/// (a move, a stop, a step, a preset) takes the camera at once and ends the measurement, which then keeps nothing and does not move the camera back. Otherwise
/// the camera is put back where it was. The self-test is not touched.
/// </summary>
public sealed partial class PtzService
{
    /// <summary>The client of the response measurement's lease: the person's own, apart from each of their tabs, so that a press in any tab takes the camera.</summary>
    public const string ResponseClient = "ptz-response";

    /// <summary>How often the position is read while a step or a speed run is timed (a constant, 1k Task 6). Wall-clock: it is the camera's pace.</summary>
    private static readonly TimeSpan ResponsePoll = TimeSpan.FromMilliseconds(50);

    /// <summary>The velocities timed on each axis, as shares of the camera's continuous range.</summary>
    private static readonly double[] ResponseVelocities = [0.2, 0.4, 0.6, 0.8, 1.0];

    /// <summary>How big the timed step is: this share of the widest picture, about a click to move toward an edge.</summary>
    private const double ResponseStepShare = 0.25;

    /// <summary>The timeout a speed run is sent with: whole seconds (a tested camera refuses others), longer than the run, which is stopped by its own stop.</summary>
    private static readonly TimeSpan ResponseRunTimeout = TimeSpan.FromSeconds(2);

    /// <summary>How long a command may take to set the camera off before it is taken as one that did not move it.</summary>
    private static readonly TimeSpan ResponseStartLimit = TimeSpan.FromSeconds(3);

    /// <summary>How long a step may take to settle before the measurement stops waiting for it.</summary>
    private static readonly TimeSpan ResponseSettleLimit = TimeSpan.FromSeconds(8);

    /// <summary>The ONVIF generic space's width, for a camera that lists no absolute range.</summary>
    private const double GenericWidth = 2;

    /// <summary>
    /// Measures the camera's response, keeps it with its capabilities and answers it. 422 for a camera that does not report where it points; 409
    /// <c>ptz-stopped</c> when a person took the camera meanwhile (nothing is kept); 409 <c>ptz-busy</c> when someone holds it.
    /// </summary>
    public async Task<PtzResponse> MeasureResponseAsync(string cameraId, string userId, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        var holder = new PtzHolder(PtzHolderKind.Session, userId, ResponseClient);
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken, options.ResponseBudget + TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        PtzPosition? start = null;
        bool back = false;
        PtzScriptHandle? script = null;
        using var budget = new CancellationTokenSource(options.ResponseBudget, time);
        try
        {
            script = await ScriptAsync(cameraId, cancellationToken, options.ResponseBudget + TimeSpan.FromSeconds(5), yieldsToMoves: true).ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, script.Token);
            CancellationToken token = linked.Token;
            reads.Invalidate(cameraId);
            IPtz ptz = await OpenAsync(camera, PtzOperation.Move, token).ConfigureAwait(false);
            PtzStatus? first = await SettleAsync(cameraId, ptz, token).ConfigureAwait(false);
            if (first?.Position is not { Pan: not null, Tilt: not null } position)
            {
                throw PtzProblemException.Unsupported(
                    "This camera's response can't be measured",
                    "It does not say where it points, so there is nothing to time its moves by. Autotrack moves it in steps with standard timings.");
            }

            start = position;
            PtzResponse response = await MeasureAsync(cameraId, ptz, position, token).ConfigureAwait(false);
            store.SaveResponse(cameraId, response);
            int? stepDelayMs = Milliseconds(response.StepDelay);
            int? stepTimeMs = Milliseconds(response.StepTime);
            ControlLog.PtzResponseMeasured(
                _logger,
                cameraId,
                stepDelayMs,
                stepTimeMs,
                response.PanSpeeds.Count,
                response.TiltSpeeds.Count,
                response.PanContinuous,
                response.TiltContinuous);

            // Back where it was, still in the script: a person who presses meanwhile takes the camera from the move back too.
            back = true;
            await TurnBackAsync(cameraId, ptz, position, token).ConfigureAwait(false);
            script.Moved();
            return response;
        }
        catch (OperationCanceledException) when (script is { TimedOut: false } && script.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new PtzProblemException(
                StatusCodes.Status409Conflict,
                Problems.PtzStopped,
                "The measurement stopped",
                back
                    ? "Someone took the camera while it was being put back. What was measured is kept."
                    : "Someone took the camera. Nothing was kept. Measure again when the camera is free.");
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new PtzProblemException(
                StatusCodes.Status504GatewayTimeout,
                Problems.CameraUnreachable,
                "The camera took too long to measure",
                "The measurement stopped after the longest it may take, and nothing was kept. Try again.");
        }
        finally
        {
            script?.Dispose();
            if (start is { } from && !back)
            {
                await PutBackAfterFailureAsync(camera, holder, from).ConfigureAwait(false);
            }

            reads.Invalidate(cameraId);
            leases.Release(cameraId, holder);
        }
    }

    private async Task<PtzResponse> MeasureAsync(string cameraId, IPtz ptz, PtzPosition start, CancellationToken token)
    {
        PtzNode node = ptz.Node;
        var missing = new Dictionary<string, string>();
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;
        double? panShare = resolved?.PtzViewPanShare;
        double? tiltShare = resolved?.PtzViewTiltShare;

        (TimeSpan? delay, TimeSpan? stepTime) = await TimeStepAsync(cameraId, ptz, node, start, panShare ?? PtzGeometry.WidePanShare, missing, token).ConfigureAwait(false);

        var delays = new List<TimeSpan?>();
        IReadOnlyList<SpeedStep> panSpeeds = [];
        IReadOnlyList<SpeedStep> tiltSpeeds = [];
        if (node.ContinuousPan is not { } panRange)
        {
            missing[PtzResponseGaps.Continuous] = "This camera takes no continuous move, so autotrack moves it in steps.";
        }
        else
        {
            if (panShare is { } pan)
            {
                panSpeeds = await SpeedRunsAsync(cameraId, ptz, true, panRange, node.AbsolutePan, pan, delays, token).ConfigureAwait(false);
            }

            if (tiltShare is { } tilt)
            {
                tiltSpeeds = await SpeedRunsAsync(cameraId, ptz, false, node.ContinuousTilt ?? panRange, node.AbsoluteTilt, tilt, delays, token).ConfigureAwait(false);
            }

            string? uncalibrated = (panShare, tiltShare) switch
            {
                (null, null) => "pan and tilt",
                (null, _) => "pan",
                (_, null) => "tilt",
                _ => null,
            };
            if (uncalibrated is not null)
            {
                missing[PtzResponseGaps.Calibration] =
                    $"Calibrate the view in this camera's PTZ settings ({uncalibrated}), then measure again. The speeds of continuous moves are worked out from it.";
            }

            bool measuredAny = panShare is not null || tiltShare is not null;
            if (measuredAny && !PtzResponseFit.Usable(panSpeeds) && !PtzResponseFit.Usable(tiltSpeeds))
            {
                missing[PtzResponseGaps.Continuous] = "Continuous moves did not give a usable set of speeds on this camera, so autotrack moves it in steps.";
            }
        }

        return new PtzResponse
        {
            MeasuredAt = time.GetUtcNow(),
            StepDelay = delay,
            StepTime = stepTime,
            ContinuousDelay = PtzResponseFit.Median(delays),
            PanSpeeds = panSpeeds,
            TiltSpeeds = tiltSpeeds,
            PanContinuous = PtzResponseFit.Usable(panSpeeds),
            TiltContinuous = PtzResponseFit.Usable(tiltSpeeds),
            Missing = missing,
        };
    }

    /// <summary>One step on pan, timed: from the send to the first motion, and to the read at which it settled.</summary>
    private async Task<(TimeSpan? Delay, TimeSpan? Time)> TimeStepAsync(
        string cameraId, IPtz ptz, PtzNode node, PtzPosition from, double panShare, Dictionary<string, string> missing, CancellationToken token)
    {
        double pan = from.Pan!.Value;
        Func<CancellationToken, Task> send;
        if (node.CanAbsolute && node.AbsolutePan is { } range)
        {
            double amount = panShare * ResponseStepShare * range.Width;
            double target = range.Clamp(TowardLow(pan, range) ? pan - amount : pan + amount);
            send = call => ptz.AbsoluteMoveAsync(new PtzPosition(target, from.Tilt, null), call);
        }
        else if (node.RelativePan is { } relative)
        {
            // The generic translation space: its width is taken as the range's, as the proportional click to move does.
            double amount = panShare * ResponseStepShare * relative.Width / 2;
            send = call => ptz.RelativeMoveAsync(new PtzRelativeMove(pan > 0 ? -amount : amount, 0, null, false), call);
        }
        else if (node.FovPan is { } fov)
        {
            double amount = fov.Max * ResponseStepShare;
            send = call => ptz.RelativeMoveAsync(new PtzRelativeMove(pan > 0 ? -amount : amount, 0, null, true), call);
        }
        else
        {
            missing[PtzResponseGaps.Steps] = "This camera takes no step (no absolute or relative move), so its step time could not be measured.";
            return (null, null);
        }

        var samples = new List<PositionSample> { new(TimeSpan.Zero, pan) };
        long sent = Stopwatch.GetTimestamp();
        await CallAsync(cameraId, PtzOperation.Move, send, token).ConfigureAwait(false);
        TimeSpan? settled = null;
        PtzStatus? previous = null;
        while (settled is null && Stopwatch.GetElapsedTime(sent) < ResponseSettleLimit)
        {
            await options.Pause(ResponsePoll, token).ConfigureAwait(false);
            PtzStatus? status = await TryStatusAsync(cameraId, ptz, token).ConfigureAwait(false);
            TimeSpan at = Stopwatch.GetElapsedTime(sent);
            if (status?.Position?.Pan is not { } now)
            {
                break;
            }

            samples.Add(new PositionSample(at, now));
            if (PtzResponseFit.FirstMotion(samples) is null)
            {
                if (at > ResponseStartLimit)
                {
                    break;
                }

                previous = status;
                continue;
            }

            // Settled: a camera that says how it moves says it stopped; one that does not says so by reading the same place twice (the first of the two is when).
            bool says = status.PanTilt != PtzMoveState.Unknown;
            if (says && !status.Moving)
            {
                settled = at;
            }
            else if (!says && previous?.Position?.Pan is { } before && Math.Abs(before - now) <= StillWithin && samples.Count >= 3)
            {
                settled = samples[^2].At;
            }

            previous = status;
        }

        TimeSpan? delay = PtzResponseFit.FirstMotion(samples);
        if (delay is null || settled is null)
        {
            missing[PtzResponseGaps.Steps] = delay is null
                ? "A step was sent and the camera was not seen to move, so its step time could not be measured."
                : "A step was sent and the camera did not settle in time, so its step time could not be measured.";
        }

        return (delay, settled);
    }

    /// <summary>
    /// The speed runs of one axis: each velocity toward the side with room from where the camera is, read for the sample time after it sets off, then stopped.
    /// Adds each run's delay to <paramref name="delays"/>.
    /// </summary>
    private async Task<IReadOnlyList<SpeedStep>> SpeedRunsAsync(
        string cameraId, IPtz ptz, bool pan, PtzRange speeds, PtzRange? absolute, double viewShare, List<TimeSpan?> delays, CancellationToken token)
    {
        double width = absolute?.Width ?? GenericWidth;
        var measured = new List<(double Velocity, double? ImageSpeed)>();
        foreach (double share in ResponseVelocities)
        {
            PtzStatus? here = await SettleAsync(cameraId, ptz, token).ConfigureAwait(false);
            if ((pan ? here?.Position?.Pan : here?.Position?.Tilt) is not { } at)
            {
                break;
            }

            bool low = absolute is { } range ? TowardLow(at, range) : at > 0;
            double velocity = low ? speeds.Min * share : speeds.Max * share;
            var samples = new List<PositionSample> { new(TimeSpan.Zero, at) };
            long sent = Stopwatch.GetTimestamp();
            await CallAsync(cameraId, PtzOperation.Move, call => ptz.ContinuousMoveAsync(pan ? velocity : 0, pan ? 0 : velocity, 0, ResponseRunTimeout, call), token).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    await options.Pause(ResponsePoll, token).ConfigureAwait(false);
                    PtzStatus? status = await TryStatusAsync(cameraId, ptz, token).ConfigureAwait(false);
                    TimeSpan elapsed = Stopwatch.GetElapsedTime(sent);
                    if ((pan ? status?.Position?.Pan : status?.Position?.Tilt) is not { } now)
                    {
                        break;
                    }

                    samples.Add(new PositionSample(elapsed, now));
                    TimeSpan? off = PtzResponseFit.FirstMotion(samples);
                    if (off is null ? elapsed > ResponseStartLimit : elapsed - off.Value >= options.ResponseSample)
                    {
                        break;
                    }
                }
            }
            finally
            {
                // Stopped whatever happened, unless a person took the camera (their command is on its way, and a stop now would cut it short).
                if (!token.IsCancellationRequested)
                {
                    await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(true, false, call), token).ConfigureAwait(false);
                }
            }

            delays.Add(PtzResponseFit.FirstMotion(samples));
            double? speed = PtzResponseFit.Speed(samples);
            measured.Add((share, speed is { } units ? PtzResponseFit.ImageSpeed(units, viewShare, width) : null));
        }

        return PtzResponseFit.SpeedSteps(measured);
    }

    /// <summary>Back where the measurement began, and waits for it to get there.</summary>
    private async Task TurnBackAsync(string cameraId, IPtz ptz, PtzPosition start, CancellationToken token)
    {
        if (!ptz.Node.CanAbsolute)
        {
            return;
        }

        var point = new PtzPoint(start.Pan, start.Tilt, null);
        await CallAsync(cameraId, PtzOperation.Move, call => ptz.AbsoluteMoveAsync(new PtzPosition(start.Pan, start.Tilt, null), call), token).ConfigureAwait(false);
        await SettleAsync(cameraId, ptz, token, point).ConfigureAwait(false);
    }

    /// <summary>
    /// A measurement that failed (the camera refused something, the budget ran out) puts the camera back, in a script of its own and with a little time of its own,
    /// while the camera is still the measurement's: someone who took it meanwhile is never moved back.
    /// </summary>
    private async Task PutBackAfterFailureAsync(CameraRecord camera, PtzHolder holder, PtzPosition start)
    {
        if (leases.Current(camera.Id)?.Holder != holder)
        {
            return;
        }

        try
        {
            using var bounded = new CancellationTokenSource(options.CallLimit, time);
            using PtzScriptHandle script = await ScriptAsync(camera.Id, bounded.Token, yieldsToMoves: true).ConfigureAwait(false);
            IPtz ptz = await OpenAsync(camera, PtzOperation.Move, script.Token).ConfigureAwait(false);
            await TurnBackAsync(camera.Id, ptz, start, script.Token).ConfigureAwait(false);
            script.Moved();
        }
        catch (Exception failure) when (failure is PtzProblemException or PtzActorDeadException or OperationCanceledException or ObjectDisposedException)
        {
            ControlLog.PtzResponseNotPutBack(_logger, camera.Id, failure is PtzProblemException problem ? problem.Type : failure.GetType().Name);
        }
    }

    /// <summary>The camera at <paramref name="at"/> has more room toward the low end of <paramref name="range"/>.</summary>
    private static bool TowardLow(double at, PtzRange range) => at > (range.Min + range.Max) / 2;

    private static int? Milliseconds(TimeSpan? span) => span is { } value ? (int)Math.Round(value.TotalMilliseconds) : null;
}
