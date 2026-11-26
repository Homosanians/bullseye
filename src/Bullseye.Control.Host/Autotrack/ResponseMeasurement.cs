using System.Collections.Concurrent;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;

// A part of PtzService (it needs the camera's lease, its loop and its session), kept beside the rest of autotrack.
namespace Bullseye.Control.Host.Ptz;

/// <summary>What a response measurement came to: the record kept, and its speeds as read with the view shares in use now.</summary>
public sealed record PtzResponseReading(PtzResponse Response, PtzResponseSpeeds Speeds);

/// <summary>
/// The response measurement (1k D8, spec "per-camera command→motion delay at adoption"): how the camera answers its commands, measured on it and kept with its
/// capabilities.
/// <list type="bullet">
/// <item><b>A step:</b> a quarter of the view on pan, toward the side of the range with room, by an absolute move (else a relative one). The delay is from the
/// send to the first change of the position read back; the step time to the read at which it settled.</item>
/// <item><b>Speeds:</b> on each axis, one at a time, a continuous move at each of <see cref="ResponseVelocities"/>, each toward the side with room from where the
/// camera is then (on a pan that turns all the way round, once its seam is seen, always the same way); the position is read every <see cref="ResponsePoll"/> for
/// <see cref="PtzOptions.ResponseSample"/> after it sets off, and the slope is the axis's rate in position units a second. The rates are kept as they are and
/// turned into shares of the picture when read, with the calibration of that moment (<see cref="PtzResponse.Speeds"/>).</item>
/// <item><b>The zoom curve:</b> how many times narrower the picture is at a few zoom levels, from the shift a small turn makes in the live picture at each
/// (<see cref="ZoomCurveAsync"/>).</item>
/// </list>
/// One measurement a camera at a time: a second one meanwhile (a double click, another tab) is 409 <c>ptz-busy</c>. The camera is held under a person's lease of
/// its own (the client <see cref="ResponseClient"/>) in one script that yields to moves: any control a person presses (a move, a stop, a step, a preset) takes the
/// camera at once and ends the measurement, which then keeps nothing, sends nothing more and does not move the camera back. Otherwise the camera is put back where
/// it was: by an absolute move, else a relative one. The self-test is not touched.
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

    /// <summary>The cameras a response measurement runs on now.</summary>
    private readonly ConcurrentDictionary<string, byte> _measuring = new(StringComparer.Ordinal);

    /// <summary>The camera's measured response read with the view shares in use now: a calibration made since applies at once.</summary>
    public PtzResponseSpeeds ResponseSpeeds(string cameraId, PtzResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;
        return response.Speeds(resolved?.PtzViewPanShare, resolved?.PtzViewTiltShare);
    }

    /// <summary>
    /// Measures the camera's response, keeps it with its capabilities and answers it. 422 for a camera that does not report where it points; 409
    /// <c>ptz-stopped</c> when a person took the camera meanwhile (nothing is kept); 409 <c>ptz-busy</c> when someone holds it or a measurement already runs on it.
    /// </summary>
    public async Task<PtzResponseReading> MeasureResponseAsync(string cameraId, string userId, CancellationToken cancellationToken)
    {
        CameraRecord camera = Camera(cameraId);
        if (!_measuring.TryAdd(cameraId, 0))
        {
            // Two runs would share the holder: the second would renew the first's lease and cancel its script, and the first's end would let go of the second's camera.
            throw new PtzProblemException(
                StatusCodes.Status409Conflict,
                Problems.PtzBusy,
                "The response is already being measured on this camera",
                "Wait for it to finish, then try again.",
                new Dictionary<string, object?> { ["heldBy"] = "action", ["retryAfterSeconds"] = 30, ["sameUser"] = false });
        }

        try
        {
            return await MeasureHeldAsync(camera, new PtzHolder(PtzHolderKind.Session, userId, ResponseClient), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _measuring.TryRemove(cameraId, out _);
        }
    }

    private async Task<PtzResponseReading> MeasureHeldAsync(CameraRecord camera, PtzHolder holder, CancellationToken cancellationToken)
    {
        string cameraId = camera.Id;
        await LeaseAsync(cameraId, holder, PtzLeases.ManualPriority, cancellationToken, options.ResponseBudget + TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        PtzPosition? start = null;
        PtzResponse? kept = null;
        PtzScriptHandle? script = null;
        using var budget = new CancellationTokenSource(options.ResponseBudget, time);
        DateTimeOffset until = time.GetUtcNow() + options.ResponseBudget;
        try
        {
            script = await ScriptAsync(cameraId, cancellationToken, options.ResponseBudget + TimeSpan.FromSeconds(5), yieldsToMoves: true).ConfigureAwait(false);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(budget.Token, script.Token);
            CancellationToken token = linked.Token;
            PtzScriptHandle held = script;

            // A person pressed a control: the script was taken over, not timed out, and neither the budget nor the caller ended it.
            bool Pressed() => held.Token.IsCancellationRequested && !held.TimedOut && !budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested;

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
            PtzResponse response = await MeasureAsync(cameraId, ptz, position, Pressed, until, token).ConfigureAwait(false);
            if (!CanTurnBack(ptz.Node))
            {
                response = response with
                {
                    Missing = new Dictionary<string, string>(response.Missing)
                    {
                        [PtzResponseGaps.PutBack] = "This camera takes no absolute or relative move, so it was left where the measurement ended.",
                    },
                };
            }

            store.SaveResponse(cameraId, response);
            kept = response;
            int? stepDelayMs = Milliseconds(response.StepDelay);
            int? stepTimeMs = Milliseconds(response.StepTime);
            ControlLog.PtzResponseMeasured(
                _logger,
                cameraId,
                stepDelayMs,
                stepTimeMs,
                response.PanRates.Count,
                response.TiltRates.Count,
                response.PanContinuous,
                response.TiltContinuous);

            // Back where it was, still in the script. Whatever stops the move back, what was measured stands and is answered as any measurement: a person who
            // presses meanwhile has the camera where they want it; any other end (the budget, the caller gone, a camera that refuses or stops answering) leaves
            // the camera where the measurement ended, and the record says so.
            try
            {
                await TurnBackAsync(cameraId, ptz, position, token).ConfigureAwait(false);
                script.Moved();
            }
            catch (OperationCanceledException) when (Pressed())
            {
                // Taken while being put back.
            }
            catch (Exception failure) when (failure is PtzProblemException or OperationCanceledException)
            {
                string why = failure is PtzProblemException problem ? problem.Type
                    : budget.IsCancellationRequested ? "the measurement ran out of time"
                    : "the request ended";
                ControlLog.PtzResponseProblem(_logger, cameraId, "it was not put back: " + why);
                response = response with
                {
                    Missing = new Dictionary<string, string>(response.Missing)
                    {
                        [PtzResponseGaps.PutBack] = "The camera could not be put back where the measurement began, so it was left where the measurement ended.",
                    },
                };
                store.SaveResponse(cameraId, response);
                kept = response;
            }

            return new PtzResponseReading(response, ResponseSpeeds(cameraId, response));
        }
        catch (OperationCanceledException) when (script is { TimedOut: false } && script.Token.IsCancellationRequested && !budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new PtzProblemException(
                StatusCodes.Status409Conflict,
                Problems.PtzStopped,
                "The measurement stopped",
                "Someone took the camera. Nothing was kept. Measure again when the camera is free.");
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
            if (start is { } from && kept is null)
            {
                await PutBackAfterFailureAsync(camera, holder, from).ConfigureAwait(false);
            }

            reads.Invalidate(cameraId);
            leases.Release(cameraId, holder);
        }
    }

    private async Task<PtzResponse> MeasureAsync(string cameraId, IPtz ptz, PtzPosition start, Func<bool> pressed, DateTimeOffset until, CancellationToken token)
    {
        PtzNode node = ptz.Node;
        var missing = new Dictionary<string, string>();
        EffectiveSettings? resolved = settings?.Resolve(cameraId).Settings;

        (TimeSpan? delay, TimeSpan? stepTime) = await TimeStepAsync(cameraId, ptz, node, start, resolved?.PtzViewPanShare ?? PtzGeometry.WidePanShare, missing, token).ConfigureAwait(false);

        var delays = new List<TimeSpan?>();
        double panWidth = node.AbsolutePan?.Width ?? GenericWidth;
        double tiltWidth = node.AbsoluteTilt?.Width ?? GenericWidth;
        IReadOnlyList<AxisRate> panRates = [];
        IReadOnlyList<AxisRate> tiltRates = [];
        if (node.ContinuousPan is not { } panRange)
        {
            missing[PtzResponseGaps.Continuous] = "This camera takes no continuous move, so autotrack moves it in steps.";
        }
        else
        {
            var runs = new SpeedRuns(cameraId, ptz, pressed, delays, missing);
            panRates = await SpeedRunsAsync(runs, true, panRange, node.AbsolutePan, panWidth, token).ConfigureAwait(false);
            tiltRates = await SpeedRunsAsync(runs, false, node.ContinuousTilt ?? panRange, node.AbsoluteTilt, null, token).ConfigureAwait(false);
            if (!PtzResponseFit.Usable(panRates) && !PtzResponseFit.Usable(tiltRates))
            {
                missing.TryAdd(PtzResponseGaps.Continuous, "Continuous moves did not give a usable set of speeds on this camera, so autotrack moves it in steps.");
            }
        }

        double? zoomRate = await ZoomRunAsync(cameraId, ptz, pressed, token).ConfigureAwait(false);
        IReadOnlyList<NarrowingPoint> narrowing = await ZoomCurveAsync(cameraId, ptz, start, resolved?.PtzViewPanShare ?? PtzGeometry.WidePanShare, missing, until, token).ConfigureAwait(false);

        return new PtzResponse
        {
            ZoomRate = zoomRate,
            ZoomNarrowing = narrowing,
            MeasuredAt = time.GetUtcNow(),
            StepDelay = delay,
            StepTime = stepTime,
            ContinuousDelay = PtzResponseFit.Median(delays),
            PanRates = panRates,
            TiltRates = tiltRates,
            PanWidth = panWidth,
            TiltWidth = tiltWidth,
            PanContinuous = PtzResponseFit.Usable(panRates),
            TiltContinuous = PtzResponseFit.Usable(tiltRates),
            Missing = missing,
        };
    }

    /// <summary>One step on pan, timed: from the send to the first motion, and to the read at which it settled.</summary>
    private async Task<(TimeSpan? Delay, TimeSpan? Time)> TimeStepAsync(
        string cameraId, IPtz ptz, PtzNode node, PtzPosition from, double panShare, Dictionary<string, string> missing, CancellationToken token)
    {
        double pan = from.Pan!.Value;
        double wrap = node.AbsolutePan?.Width ?? GenericWidth;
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
        long sent = options.Clock.GetTimestamp();
        await CallAsync(cameraId, PtzOperation.Move, send, token).ConfigureAwait(false);
        TimeSpan? settled = null;
        PtzStatus? previous = null;
        while (settled is null && options.Clock.GetElapsedTime(sent) < ResponseSettleLimit)
        {
            await options.Pause(ResponsePoll, token).ConfigureAwait(false);
            PtzStatus? status = await TryStatusAsync(cameraId, ptz, token).ConfigureAwait(false);
            TimeSpan at = options.Clock.GetElapsedTime(sent);
            if (status?.Position?.Pan is not { } now)
            {
                break;
            }

            samples.Add(new PositionSample(at, now));
            if (PtzResponseFit.FirstMotion(samples, wrap) is null)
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

        TimeSpan? delay = PtzResponseFit.FirstMotion(samples, wrap);
        if (delay is null || settled is null)
        {
            missing[PtzResponseGaps.Steps] = delay is null
                ? "A step was sent and the camera was not seen to move, so its step time could not be measured."
                : "A step was sent and the camera did not settle in time, so its step time could not be measured.";
        }

        return (delay, settled);
    }

    /// <summary>What every speed run of one measurement shares.</summary>
    private sealed record SpeedRuns(string CameraId, IPtz Ptz, Func<bool> Pressed, List<TimeSpan?> Delays, Dictionary<string, string> Missing);

    /// <summary>
    /// The speed runs of one axis: each velocity toward the side with room from where the camera is, read for the sample time after it sets off, then stopped.
    /// <paramref name="wrapWidth"/>: the width of a pan that may turn all the way round (null for tilt). A camera that refuses a continuous move on the axis
    /// ends that axis's runs, and the refusal is recorded as missing, not as a failure of the measurement.
    /// </summary>
    private async Task<IReadOnlyList<AxisRate>> SpeedRunsAsync(SpeedRuns runs, bool pan, PtzRange speeds, PtzRange? absolute, double? wrapWidth, CancellationToken token)
    {
        string cameraId = runs.CameraId;
        IPtz ptz = runs.Ptz;
        var measured = new List<(double Velocity, double? UnitsPerSecond)>();
        bool wraps = false;
        foreach (double share in ResponseVelocities)
        {
            PtzStatus? here = await SettleAsync(cameraId, ptz, token).ConfigureAwait(false);
            if ((pan ? here?.Position?.Pan : here?.Position?.Tilt) is not { } at)
            {
                break;
            }

            // A pan that turns all the way round has no end to keep away from: once its seam is seen, the runs go on the same way.
            bool low = !wraps && (absolute is { } range ? TowardLow(at, range) : at > 0);
            double velocity = low ? speeds.Min * share : speeds.Max * share;
            var samples = new List<PositionSample> { new(TimeSpan.Zero, at) };
            long sent = options.Clock.GetTimestamp();
            try
            {
                await CallAsync(cameraId, PtzOperation.Move, call => ptz.ContinuousMoveAsync(pan ? velocity : 0, pan ? 0 : velocity, 0, ResponseRunTimeout, call), token).ConfigureAwait(false);
            }
            catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
            {
                runs.Missing[PtzResponseGaps.Continuous] = $"The camera refused a continuous move on its {(pan ? "pan" : "tilt")}, so its speeds there could not be measured.";
                break;
            }

            try
            {
                while (true)
                {
                    await options.Pause(ResponsePoll, token).ConfigureAwait(false);
                    PtzStatus? status = await TryStatusAsync(cameraId, ptz, token).ConfigureAwait(false);
                    TimeSpan elapsed = options.Clock.GetElapsedTime(sent);
                    if ((pan ? status?.Position?.Pan : status?.Position?.Tilt) is not { } now)
                    {
                        break;
                    }

                    samples.Add(new PositionSample(elapsed, now));
                    TimeSpan? off = PtzResponseFit.FirstMotion(samples, wrapWidth);
                    if (off is null ? elapsed > ResponseStartLimit : elapsed - off.Value >= options.ResponseSample)
                    {
                        break;
                    }
                }
            }
            finally
            {
                // Stopped whatever happened (the budget, the caller gone, a refusal), but never after a person's press: their command is on its way, and a
                // stop now would cut it short. Bounded by a token of its own, since the measurement's may be the one that ended.
                if (!runs.Pressed())
                {
                    await StopRunAsync(cameraId, ptz).ConfigureAwait(false);
                }
            }

            wraps |= wrapWidth is { } width && PtzResponseFit.CrossesSeam(samples, width);
            runs.Delays.Add(PtzResponseFit.FirstMotion(samples, wrapWidth));
            measured.Add((share, PtzResponseFit.Speed(samples, wrapWidth)));
        }

        return PtzResponseFit.Rates(measured);
    }

    /// <summary>
    /// The zoom run (1k Task 12, for <c>autotrack.zoom</c>): a continuous zoom at <see cref="AutotrackFigures.ZoomVelocity"/>, toward the side of the zoom range
    /// with room, read for the sample time after it sets off, then stopped; the turn back puts the zoom back. The speed in shares of the zoom range a second, or
    /// null where the camera takes no continuous zoom, cannot be put back (no absolute move), does not say its zoom, or did not zoom.
    /// </summary>
    private async Task<double?> ZoomRunAsync(string cameraId, IPtz ptz, Func<bool> pressed, CancellationToken token)
    {
        PtzNode node = ptz.Node;
        if (node.ContinuousZoom is not { } speeds || node.AbsoluteZoom is not { Width: > 0 } range || !node.CanAbsolute)
        {
            return null;
        }

        PtzStatus? here = await SettleAsync(cameraId, ptz, token).ConfigureAwait(false);
        if (here?.Position?.Zoom is not { } at)
        {
            return null;
        }

        double velocity = (TowardLow(at, range) ? speeds.Min : speeds.Max) * AutotrackFigures.ZoomVelocity;
        var samples = new List<PositionSample> { new(TimeSpan.Zero, at) };
        long sent = options.Clock.GetTimestamp();
        try
        {
            await CallAsync(cameraId, PtzOperation.Zoom, call => ptz.ContinuousMoveAsync(0, 0, velocity, ResponseRunTimeout, call), token).ConfigureAwait(false);
        }
        catch (PtzProblemException failure) when (failure.Type is not (Problems.CameraLoginRefused or Problems.CameraUnreachable))
        {
            return null;
        }

        try
        {
            while (true)
            {
                await options.Pause(ResponsePoll, token).ConfigureAwait(false);
                PtzStatus? status = await TryStatusAsync(cameraId, ptz, token).ConfigureAwait(false);
                TimeSpan elapsed = options.Clock.GetElapsedTime(sent);
                if (status?.Position?.Zoom is not { } now)
                {
                    break;
                }

                samples.Add(new PositionSample(elapsed, now));
                TimeSpan? off = PtzResponseFit.FirstMotion(samples, null);
                if (off is null ? elapsed > ResponseStartLimit : elapsed - off.Value >= options.ResponseSample)
                {
                    break;
                }
            }
        }
        finally
        {
            // As a speed run's: stopped whatever happened, but never after a person's press.
            if (!pressed())
            {
                await StopRunAsync(cameraId, ptz, zoom: true).ConfigureAwait(false);
            }
        }

        return PtzResponseFit.Speed(samples) is { } unitsPerSecond && unitsPerSecond != 0 ? Math.Abs(unitsPerSecond) / range.Width : null;
    }

    /// <summary>The stop at the end of a speed run (or of the zoom run, <paramref name="zoom"/>), with a time of its own. A camera that does not take it still stops at the run's own timeout.</summary>
    private async Task StopRunAsync(string cameraId, IPtz ptz, bool zoom = false)
    {
        try
        {
            using var bounded = new CancellationTokenSource(options.StopSendTimeout, time);
            await CallAsync(cameraId, PtzOperation.Stop, call => ptz.StopAsync(!zoom, zoom, call), bounded.Token).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is PtzProblemException or OperationCanceledException)
        {
            ControlLog.PtzResponseProblem(_logger, cameraId, "the stop after a speed run was not taken: " + (failure is PtzProblemException problem ? problem.Type : "no answer in time"));
        }
    }

    private static bool CanTurnBack(PtzNode node) => node.CanAbsolute || node.RelativePan is not null;

    /// <summary>
    /// Back where the measurement began, and waits for it to get there: by an absolute move, else by a relative one in the generic space by the difference from
    /// where the camera is now. A camera that takes neither is left where it is (the measurement records it as missing).
    /// </summary>
    private async Task TurnBackAsync(string cameraId, IPtz ptz, PtzPosition start, CancellationToken token)
    {
        var point = new PtzPoint(start.Pan, start.Tilt, null);
        if (ptz.Node.CanAbsolute)
        {
            // The zoom too, which the zoom run changed (1k Task 12), where the camera has an absolute zoom.
            double? zoom = ptz.Node.AbsoluteZoom is not null ? start.Zoom : null;
            await CallAsync(cameraId, PtzOperation.Move, call => ptz.AbsoluteMoveAsync(new PtzPosition(start.Pan, start.Tilt, zoom), call), token).ConfigureAwait(false);
        }
        else if (ptz.Node.RelativePan is not null)
        {
            PtzStatus? now = await SettleAsync(cameraId, ptz, token).ConfigureAwait(false);
            if (now?.Position is not { Pan: { } pan, Tilt: { } tilt })
            {
                ControlLog.PtzResponseProblem(_logger, cameraId, "it was not put back: its position could not be read");
                return;
            }

            double dPan = start.Pan!.Value - pan;
            double dTilt = start.Tilt!.Value - tilt;
            await CallAsync(cameraId, PtzOperation.Move, call => ptz.RelativeMoveAsync(new PtzRelativeMove(dPan, dTilt, null, false), call), token).ConfigureAwait(false);
        }
        else
        {
            ControlLog.PtzResponseProblem(_logger, cameraId, "it was not put back: it takes no absolute or relative move");
            return;
        }

        await SettleAsync(cameraId, ptz, token, point).ConfigureAwait(false);
    }

    /// <summary>
    /// A measurement that failed (the camera refused something, the budget ran out, the caller went away) puts the camera back, in a script of its own and with a
    /// little time of its own, while the camera is still the measurement's: someone who took it meanwhile is never moved back.
    /// </summary>
    private async Task PutBackAfterFailureAsync(CameraRecord camera, PtzHolder holder, PtzPosition start)
    {
        if (leases.Current(camera.Id)?.Holder != holder)
        {
            return;
        }

        try
        {
            using var bounded = new CancellationTokenSource(options.OpenLimit, time);
            using PtzScriptHandle script = await ScriptAsync(camera.Id, bounded.Token, yieldsToMoves: true).ConfigureAwait(false);
            IPtz ptz = await OpenAsync(camera, PtzOperation.Move, script.Token).ConfigureAwait(false);
            await TurnBackAsync(camera.Id, ptz, start, script.Token).ConfigureAwait(false);
            script.Moved();
        }
        catch (Exception failure) when (failure is PtzProblemException or PtzActorDeadException or OperationCanceledException or ObjectDisposedException)
        {
            ControlLog.PtzResponseProblem(_logger, camera.Id, "it was not put back after a failure: " + (failure is PtzProblemException problem ? problem.Type : failure.GetType().Name));
        }
    }

    /// <summary>The camera at <paramref name="at"/> has more room toward the low end of <paramref name="range"/>.</summary>
    private static bool TowardLow(double at, PtzRange range) => at > (range.Min + range.Max) / 2;

    private static int? Milliseconds(TimeSpan? span) => span is { } value ? (int)Math.Round(value.TotalMilliseconds) : null;
}
