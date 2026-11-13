namespace Bullseye.Control.Domain.Autotrack;

/// <summary>
/// How a camera's PTZ answers its commands, measured on the camera (1k D8, spec "per-camera command→motion delay at adoption"): facts about the camera, kept with
/// its capabilities, never a setting. A member is null (or a list empty) where it was not measured; <see cref="Missing"/> says why in plain words.
/// <para>
/// The speeds are the camera's own axes (its pan and its tilt, before <c>ptz.swap_axes</c>), in shares of the widest picture a second: the angle the camera turns
/// a second, from its position read-back, over the angle its widest picture spans (<c>ptz.view_pan_share</c> and <c>ptz.view_tilt_share</c> of its range). The
/// angle turned does not depend on the zoom, so the speeds are those at the widest zoom whatever the zoom was during the measurement.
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

    /// <summary>The camera's pan speeds, slowest first (<see cref="PtzResponseFit.SpeedSteps"/>).</summary>
    public IReadOnlyList<SpeedStep> PanSpeeds { get; init; } = [];

    /// <summary>The camera's tilt speeds, slowest first, in shares of the picture's height a second.</summary>
    public IReadOnlyList<SpeedStep> TiltSpeeds { get; init; } = [];

    /// <summary>Continuous moves work on the camera's pan, with a usable table of speeds (<see cref="PtzResponseFit.Usable"/>). <c>autotrack.move_mode</c> <c>auto</c> reads it (D6).</summary>
    public bool PanContinuous { get; init; }

    /// <summary>The same for the camera's tilt.</summary>
    public bool TiltContinuous { get; init; }

    /// <summary>
    /// For each part that could not be measured, why, and the step that would let it (keys <see cref="PtzResponseGaps.Calibration"/>,
    /// <see cref="PtzResponseGaps.Continuous"/>, <see cref="PtzResponseGaps.Steps"/>).
    /// </summary>
    public IReadOnlyDictionary<string, string> Missing { get; init; } = new Dictionary<string, string>();
}

/// <summary>The keys of <see cref="PtzResponse.Missing"/>.</summary>
public static class PtzResponseGaps
{
    /// <summary>The view is not calibrated on an axis, so its speeds cannot be given in shares of the picture.</summary>
    public const string Calibration = "calibration";

    /// <summary>The camera takes no continuous move, or one that turned it was not seen.</summary>
    public const string Continuous = "continuous";

    /// <summary>The camera takes no step (no absolute or relative move), or one was not seen to arrive.</summary>
    public const string Steps = "steps";
}

/// <summary>One read of a camera's position on one axis during a measurement: when, from the command sent, and where.</summary>
public readonly record struct PositionSample(TimeSpan At, double Position);

/// <summary>The pure part of the response measurement: when the camera set off, how fast it went, and its speed steps from the speeds of each velocity.</summary>
public static class PtzResponseFit
{
    /// <summary>A position this far from the first read is a camera that moved (the self-test's own threshold).</summary>
    public const double Moved = 0.005;

    /// <summary>
    /// A speed within this share above the slower step's is the same speed: cheap cameras snap the velocities they are sent to a few speeds, and a velocity
    /// that gave no faster speed is no step of its own.
    /// </summary>
    public const double SameSpeed = 0.15;

    /// <summary>A table of speeds is usable for continuous moves with at least this many steps: one speed only is a stop-and-go.</summary>
    public const int UsableSteps = 2;

    /// <summary>When the position first moved off the first read; null when it never did.</summary>
    public static TimeSpan? FirstMotion(IReadOnlyList<PositionSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int index = FirstMoved(samples);
        return index < 0 ? null : samples[index].At;
    }

    /// <summary>
    /// The speed on the axis, in position units a second, signed: the least-squares slope of the reads from the first that moved to the last before the camera
    /// stopped changing (a camera held at the end of its range, or one already stopped). Null when it never moved, or moved in fewer than two reads.
    /// </summary>
    public static double? Speed(IReadOnlyList<PositionSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int first = FirstMoved(samples);
        if (first < 0)
        {
            return null;
        }

        // The last read that still differs from the final one: the reads after it are the camera held still (at a limit, or stopped).
        double final = samples[^1].Position;
        int last = samples.Count - 1;
        while (last > first && Math.Abs(samples[last - 1].Position - final) <= Moved / 5)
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
            meanT += samples[i].At.TotalSeconds;
            meanP += samples[i].Position;
        }

        meanT /= count;
        meanP /= count;
        double cross = 0;
        double square = 0;
        for (int i = first; i <= last; i++)
        {
            double dt = samples[i].At.TotalSeconds - meanT;
            cross += dt * (samples[i].Position - meanP);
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
    /// The camera's speed steps from the picture speed each velocity made (null where it did not move): slowest velocity first, each step faster than the one
    /// before by more than <see cref="SameSpeed"/>. A velocity that gave no faster speed is dropped, the slower velocity kept for that speed.
    /// </summary>
    public static IReadOnlyList<SpeedStep> SpeedSteps(IEnumerable<(double Velocity, double? ImageSpeed)> measured)
    {
        ArgumentNullException.ThrowIfNull(measured);
        var steps = new List<SpeedStep>();
        foreach ((double velocity, double? speed) in measured.OrderBy(item => Math.Abs(item.Velocity)))
        {
            if (speed is not { } value || !double.IsFinite(value) || value <= 0)
            {
                continue;
            }

            if (steps.Count == 0 || value > steps[^1].ImageSpeed * (1 + SameSpeed))
            {
                steps.Add(new SpeedStep(Math.Round(Math.Abs(velocity), 4), Math.Round(value, 4)));
            }
        }

        return steps;
    }

    /// <summary>A table of speeds continuous moves can be driven by (<see cref="UsableSteps"/> steps at least).</summary>
    public static bool Usable(IReadOnlyList<SpeedStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        return steps.Count >= UsableSteps;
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
