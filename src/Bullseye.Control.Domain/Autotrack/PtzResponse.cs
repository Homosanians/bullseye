namespace Bullseye.Control.Domain.Autotrack;

/// <summary>
/// How a camera's PTZ answers its commands, measured on the camera (1k D8, spec "per-camera command→motion delay at adoption"): facts about the camera, kept with
/// its capabilities, never a setting. A member is null (or a list empty) where it was not measured; <see cref="Missing"/> says why in plain words.
/// <para>
/// The speeds are kept as the camera measured them: position units a second on its own axes (its pan and its tilt, before <c>ptz.swap_axes</c>), with the width of
/// each axis's range. They are turned into shares of the widest picture when they are read (<see cref="Speeds"/>), with the view shares of that moment
/// (<c>ptz.view_pan_share</c>, <c>ptz.view_tilt_share</c>), so a calibration made after the measurement applies at once and never leaves stale speeds. The angle
/// turned a second does not depend on the zoom, so the speeds are those at the widest zoom whatever the zoom was during the measurement.
/// </para>
/// </summary>
public sealed record PtzResponse
{
    /// <summary>When the measurement ran.</summary>
    public DateTimeOffset MeasuredAt { get; init; }

    /// <summary>From a step sent to the first change of the position the camera reports.</summary>
    public TimeSpan? StepDelay { get; init; }

    /// <summary>From a step sent to the camera settled where it went, the delay included.</summary>
    public TimeSpan? StepTime { get; init; }

    /// <summary>From a continuous move sent to the first change of the position: the middle of the speed runs.</summary>
    public TimeSpan? ContinuousDelay { get; init; }

    /// <summary>The camera's pan rates, slowest first, one per distinct speed (<see cref="PtzResponseFit.Rates"/>).</summary>
    public IReadOnlyList<AxisRate> PanRates { get; init; } = [];

    /// <summary>The camera's tilt rates, slowest first.</summary>
    public IReadOnlyList<AxisRate> TiltRates { get; init; } = [];

    /// <summary>The width of the pan range the pan rates are in (the absolute range's, else the generic space's 2).</summary>
    public double PanWidth { get; init; }

    /// <summary>The width of the tilt range the tilt rates are in.</summary>
    public double TiltWidth { get; init; }

    /// <summary>
    /// Continuous moves work on the camera's pan, with at least <see cref="PtzResponseFit.UsableSteps"/> distinct speeds. It does not depend on the calibration
    /// (the speeds compare the same way in any unit). <c>autotrack.move_mode</c> <c>auto</c> reads it (D6).
    /// </summary>
    public bool PanContinuous { get; init; }

    /// <summary>The same for the camera's tilt.</summary>
    public bool TiltContinuous { get; init; }

    /// <summary>
    /// How fast the camera zooms at <see cref="AutotrackFigures.ZoomVelocity"/>, in shares of its zoom range a second (1k Task 12, for <c>autotrack.zoom</c>);
    /// null where the camera takes no continuous zoom or does not say how far it is zoomed. Older measurements have none.
    /// </summary>
    public double? ZoomRate { get; init; }

    /// <summary>
    /// The camera's zoom curve: how many times narrower its picture is at a few zoom levels (shares of its absolute zoom range) than at
    /// its widest, measured by the shift a small known turn makes in its live picture at each level. Empty where it was not measured (older measurements, a
    /// camera without an absolute zoom, no live picture, a failed run); <see cref="Ptz.NarrowingCurve.For"/> then gives the guess.
    /// </summary>
    public IReadOnlyList<Ptz.NarrowingPoint> ZoomNarrowing { get; init; } = [];

    /// <summary>
    /// For each part the measurement could not do, why, in plain words (keys <see cref="PtzResponseGaps.Continuous"/>, <see cref="PtzResponseGaps.Steps"/>,
    /// <see cref="PtzResponseGaps.PutBack"/>, <see cref="PtzResponseGaps.ZoomCurve"/>). A missing calibration is not kept here: it is said when the speeds are read (<see cref="Speeds"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> Missing { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// The speeds in shares of the widest picture a second, with the view shares in use now (null: the axis is not calibrated, and has no speeds), and what is
    /// missing: <see cref="Missing"/>, and the calibration of an axis that has rates but no share.
    /// </summary>
    public PtzResponseSpeeds Speeds(double? panShare, double? tiltShare)
    {
        IReadOnlyList<SpeedStep> pan = panShare is { } p ? PtzResponseFit.ToSpeeds(PanRates, p, PanWidth) : [];
        IReadOnlyList<SpeedStep> tilt = tiltShare is { } t ? PtzResponseFit.ToSpeeds(TiltRates, t, TiltWidth) : [];
        var missing = new Dictionary<string, string>(Missing);
        string? uncalibrated = (PanRates.Count > 0 && panShare is null, TiltRates.Count > 0 && tiltShare is null) switch
        {
            (true, true) => "pan and tilt",
            (true, false) => "pan",
            (false, true) => "tilt",
            _ => null,
        };
        if (uncalibrated is not null)
        {
            missing[PtzResponseGaps.Calibration] =
                $"Calibrate the view in this camera's PTZ settings ({uncalibrated}). The speeds of continuous moves are worked out from it; no new measurement is needed.";
        }

        // A calibration made zoomed in before the curve was measured went by the guess's narrowing: the person is told, plainly, once there is a curve.
        if (Ptz.NarrowingCurve.Of(ZoomNarrowing) is not null && (panShare is not null || tiltShare is not null))
        {
            missing[PtzResponseGaps.Recalibrate] = "If the camera was calibrated while zoomed in, calibrate it again.";
        }

        // Continuous only with a table to drive it by: an axis that is not calibrated has rates but no speeds yet.
        return new PtzResponseSpeeds(pan, tilt, PanContinuous && pan.Count >= PtzResponseFit.UsableSteps, TiltContinuous && tilt.Count >= PtzResponseFit.UsableSteps, missing);
    }
}

/// <summary>
/// A camera's speeds as read now: each axis in shares of the widest picture a second, slowest first; whether continuous moves can be driven on it now (the camera
/// takes them with distinct speeds, and the axis is calibrated, so there is a table of speeds); and what is missing, in plain words.
/// </summary>
public sealed record PtzResponseSpeeds(IReadOnlyList<SpeedStep> Pan, IReadOnlyList<SpeedStep> Tilt, bool PanContinuous, bool TiltContinuous, IReadOnlyDictionary<string, string> Missing);

/// <summary>One speed of a camera's axis as measured: the velocity sent (0..1 of its range) and the position units a second it turned.</summary>
public readonly record struct AxisRate(double Velocity, double UnitsPerSecond);

/// <summary>The keys of <see cref="PtzResponse.Missing"/> and <see cref="PtzResponseSpeeds.Missing"/>.</summary>
public static class PtzResponseGaps
{
    /// <summary>The view is not calibrated on an axis, so its speeds cannot be given in shares of the picture.</summary>
    public const string Calibration = "calibration";

    /// <summary>The camera takes no continuous move, refused one, or one that turned it was not seen.</summary>
    public const string Continuous = "continuous";

    /// <summary>The camera takes no step (no absolute or relative move), or one was not seen to arrive.</summary>
    public const string Steps = "steps";

    /// <summary>The camera could not be put back where the measurement began.</summary>
    public const string PutBack = "putBack";

    /// <summary>The zoom curve was not measured, or some of its levels were left out.</summary>
    public const string ZoomCurve = "zoomCurve";

    /// <summary>
    /// A note, not a gap: the zoom curve was measured and the view is calibrated, and a calibration made zoomed in before the curve was measured went by the
    /// guess's narrowing, so it may be off.
    /// </summary>
    public const string Recalibrate = "recalibrate";
}

/// <summary>One read of a camera's position on one axis during a measurement: when, from the command sent, and where.</summary>
public readonly record struct PositionSample(TimeSpan At, double Position);

/// <summary>The pure part of the response measurement: when the camera set off, how fast it went, and its distinct speeds.</summary>
public static class PtzResponseFit
{
    /// <summary>A position this far from the first read is a camera that moved (the self-test's own threshold).</summary>
    public const double Moved = 0.005;

    /// <summary>
    /// A speed within this share above the slower one is the same speed: cheap cameras snap the velocities they are sent to a few speeds, and a velocity
    /// that gave no faster speed is no step of its own.
    /// </summary>
    public const double SameSpeed = 0.15;

    /// <summary>A table of speeds is usable for continuous moves with at least this many steps: one speed only is a stop-and-go.</summary>
    public const int UsableSteps = 2;

    /// <summary>
    /// The reads with the seam taken out: on an axis that turns all the way round, the position jumps from one end of the range to the other; a jump of more
    /// than half of <paramref name="wrapWidth"/> between two reads is taken as that, and every read after it is shifted by the width. Null leaves them as they are.
    /// </summary>
    public static IReadOnlyList<PositionSample> Unwrap(IReadOnlyList<PositionSample> samples, double? wrapWidth)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (wrapWidth is not { } width || width <= 0 || samples.Count < 2)
        {
            return samples;
        }

        var unwrapped = new PositionSample[samples.Count];
        unwrapped[0] = samples[0];
        double offset = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            double jump = samples[i].Position - samples[i - 1].Position;
            if (jump > width / 2)
            {
                offset -= width;
            }
            else if (jump < -width / 2)
            {
                offset += width;
            }

            unwrapped[i] = samples[i] with { Position = samples[i].Position + offset };
        }

        return unwrapped;
    }

    /// <summary>True when the reads cross the seam of an axis that turns all the way round (<see cref="Unwrap"/>).</summary>
    public static bool CrossesSeam(IReadOnlyList<PositionSample> samples, double wrapWidth)
    {
        ArgumentNullException.ThrowIfNull(samples);
        for (int i = 1; i < samples.Count; i++)
        {
            if (Math.Abs(samples[i].Position - samples[i - 1].Position) > wrapWidth / 2)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>When the position first moved off the first read; null when it never did. <paramref name="wrapWidth"/> as for <see cref="Unwrap"/>.</summary>
    public static TimeSpan? FirstMotion(IReadOnlyList<PositionSample> samples, double? wrapWidth = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        IReadOnlyList<PositionSample> reads = Unwrap(samples, wrapWidth);
        int index = FirstMoved(reads);
        return index < 0 ? null : reads[index].At;
    }

    /// <summary>
    /// The speed on the axis, in position units a second, signed: the least-squares slope of the reads from the first that moved to the last before the camera
    /// stopped changing (a camera held at the end of its range, or one already stopped). A seam crossed is taken out first (<see cref="Unwrap"/>). Null when it
    /// never moved, or moved in fewer than two reads.
    /// </summary>
    public static double? Speed(IReadOnlyList<PositionSample> samples, double? wrapWidth = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        IReadOnlyList<PositionSample> reads = Unwrap(samples, wrapWidth);
        int first = FirstMoved(reads);
        if (first < 0)
        {
            return null;
        }

        // The last read that still differs from the final one: the reads after it are the camera held still (at a limit, or stopped).
        double final = reads[^1].Position;
        int last = reads.Count - 1;
        while (last > first && Math.Abs(reads[last - 1].Position - final) <= Moved / 5)
        {
            last--;
        }

        if (last - first < 1)
        {
            return null;
        }

        double meanT = 0;
        double meanP = 0;
        int count = last - first + 1;
        for (int i = first; i <= last; i++)
        {
            meanT += reads[i].At.TotalSeconds;
            meanP += reads[i].Position;
        }

        meanT /= count;
        meanP /= count;
        double cross = 0;
        double square = 0;
        for (int i = first; i <= last; i++)
        {
            double dt = reads[i].At.TotalSeconds - meanT;
            cross += dt * (reads[i].Position - meanP);
            square += dt * dt;
        }

        return square > 0 ? cross / square : null;
    }

    /// <summary>
    /// The picture's speed for an axis speed: <paramref name="unitsPerSecond"/> of the camera's position, over the units the widest picture spans
    /// (<paramref name="viewShare"/> of the axis's range of <paramref name="rangeWidth"/>). Always positive.
    /// </summary>
    public static double ImageSpeed(double unitsPerSecond, double viewShare, double rangeWidth) =>
        viewShare > 0 && rangeWidth > 0 ? Math.Abs(unitsPerSecond) / (viewShare * rangeWidth) : 0;

    /// <summary>
    /// The camera's distinct speeds from the rate each velocity made (null where it did not move): slowest velocity first, each faster than the one before by
    /// more than <see cref="SameSpeed"/>. A velocity that gave no faster speed is dropped, the slower velocity kept for that speed. Rates are kept positive.
    /// </summary>
    public static IReadOnlyList<AxisRate> Rates(IEnumerable<(double Velocity, double? UnitsPerSecond)> measured)
    {
        ArgumentNullException.ThrowIfNull(measured);
        var rates = new List<AxisRate>();
        foreach ((double velocity, double? rate) in measured.OrderBy(item => Math.Abs(item.Velocity)))
        {
            if (rate is not { } value || !double.IsFinite(value) || Math.Abs(value) <= 0)
            {
                continue;
            }

            double speed = Math.Abs(value);
            if (rates.Count == 0 || speed > rates[^1].UnitsPerSecond * (1 + SameSpeed))
            {
                rates.Add(new AxisRate(Math.Round(Math.Abs(velocity), 4), Math.Round(speed, 6)));
            }
        }

        return rates;
    }

    /// <summary>The rates in shares of the widest picture a second (<see cref="ImageSpeed"/>), slowest first.</summary>
    public static IReadOnlyList<SpeedStep> ToSpeeds(IReadOnlyList<AxisRate> rates, double viewShare, double rangeWidth)
    {
        ArgumentNullException.ThrowIfNull(rates);
        return [.. rates.Select(rate => new SpeedStep(rate.Velocity, Math.Round(ImageSpeed(rate.UnitsPerSecond, viewShare, rangeWidth), 4)))];
    }

    /// <summary>Enough distinct speeds for continuous moves (<see cref="UsableSteps"/> at least).</summary>
    public static bool Usable(IReadOnlyList<AxisRate> rates)
    {
        ArgumentNullException.ThrowIfNull(rates);
        return rates.Count >= UsableSteps;
    }

    /// <summary>The middle of the delays seen; null when none was.</summary>
    public static TimeSpan? Median(IEnumerable<TimeSpan?> delays)
    {
        ArgumentNullException.ThrowIfNull(delays);
        TimeSpan[] seen = [.. delays.OfType<TimeSpan>().Order()];
        return seen.Length == 0 ? null : seen.Length % 2 == 1 ? seen[seen.Length / 2] : (seen[(seen.Length / 2) - 1] + seen[seen.Length / 2]) / 2;
    }

    private static int FirstMoved(IReadOnlyList<PositionSample> samples)
    {
        if (samples.Count == 0)
        {
            return -1;
        }

        double start = samples[0].Position;
        for (int i = 1; i < samples.Count; i++)
        {
            if (Math.Abs(samples[i].Position - start) > Moved)
            {
                return i;
            }
        }

        return -1;
    }
}
