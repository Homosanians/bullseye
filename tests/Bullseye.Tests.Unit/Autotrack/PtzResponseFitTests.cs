using System.Text.Json;
using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Tests.Unit.Autotrack;

/// <summary>The pure part of the response measurement (1k Task 6): when the camera set off, how fast it went, and its speed steps.</summary>
public class PtzResponseFitTests
{
    /// <summary>Reads every 50 ms of a camera that sets off at <paramref name="delayMs"/> and turns at <paramref name="unitsPerSecond"/>, held at <paramref name="limit"/>.</summary>
    private static PositionSample[] Run(double unitsPerSecond, int delayMs, int reads = 20, double start = 0.3, double limit = 1)
    {
        var samples = new PositionSample[reads];
        for (int i = 0; i < reads; i++)
        {
            int at = i * 50;
            double moved = at <= delayMs ? 0 : unitsPerSecond * (at - delayMs) / 1000.0;
            samples[i] = new PositionSample(TimeSpan.FromMilliseconds(at), Math.Clamp(start + moved, -limit, limit));
        }

        return samples;
    }

    [Fact]
    public void Speed_steps_are_fitted_from_samples()
    {
        // A camera with three real speeds: 0.4 and 0.6 snap to the same one, and 1.0 never moved (a velocity it refused). The view spans 0.25 of a range of 2.
        (double Velocity, double UnitsPerSecond)[] runs = [(0.2, 0.05), (0.4, 0.2), (0.6, 0.21), (0.8, 0.4), (1.0, 0)];
        var measured = runs.Select(run => (run.Velocity, PtzResponseFit.Speed(Run(run.UnitsPerSecond, 150)) is { } speed ? PtzResponseFit.ImageSpeed(speed, 0.25, 2) : (double?)null));

        IReadOnlyList<SpeedStep> steps = PtzResponseFit.SpeedSteps(measured);

        Assert.Equal([0.2, 0.4, 0.8], steps.Select(step => step.Velocity));
        Assert.Equal(0.1, steps[0].ImageSpeed, 3);
        Assert.Equal(0.4, steps[1].ImageSpeed, 3);
        Assert.Equal(0.8, steps[2].ImageSpeed, 3);
        Assert.True(PtzResponseFit.Usable(steps));
    }

    [Fact]
    public void The_speed_leaves_out_the_delay_and_the_end_of_the_range()
    {
        // Sets off at 300 ms, and runs into the end of its range at 1 before the reads stop.
        PositionSample[] samples = Run(0.5, 300, reads: 40, start: 0.3);

        Assert.Equal(0.5, PtzResponseFit.Speed(samples)!.Value, 2);
        Assert.Equal(TimeSpan.FromMilliseconds(350), PtzResponseFit.FirstMotion(samples));
    }

    [Fact]
    public void A_camera_that_never_moved_has_no_speed_and_no_first_motion()
    {
        PositionSample[] samples = Run(0, 0);

        Assert.Null(PtzResponseFit.Speed(samples));
        Assert.Null(PtzResponseFit.FirstMotion(samples));
        Assert.Empty(PtzResponseFit.SpeedSteps([(0.2, null), (0.4, 0)]));
        Assert.False(PtzResponseFit.Usable([new SpeedStep(1, 0.5)]));
    }

    [Fact]
    public void The_measurement_is_kept_through_json_as_the_store_keeps_it()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var response = new PtzResponse
        {
            MeasuredAt = new DateTimeOffset(2026, 11, 14, 8, 0, 0, TimeSpan.Zero),
            StepDelay = TimeSpan.FromMilliseconds(320),
            StepTime = TimeSpan.FromMilliseconds(710),
            PanSpeeds = [new SpeedStep(0.2, 0.1), new SpeedStep(0.4, 0.2)],
            PanContinuous = true,
            Missing = new Dictionary<string, string> { [PtzResponseGaps.Calibration] = "Calibrate the tilt." },
        };

        PtzCapabilities back = JsonSerializer.Deserialize<PtzCapabilities>(JsonSerializer.Serialize(PtzCapabilities.Untested with { Response = response }, options), options)!;

        Assert.Equal(response.StepDelay, back.Response!.StepDelay);
        Assert.Equal(response.StepTime, back.Response.StepTime);
        Assert.Equal(response.PanSpeeds, back.Response.PanSpeeds);
        Assert.True(back.Response.PanContinuous);
        Assert.Equal("Calibrate the tilt.", back.Response.Missing[PtzResponseGaps.Calibration]);
    }
}
