using Bullseye.Control.Domain.Autotrack;
using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Tests.Unit.Control;

/// <summary>Click to move's last fallback (2026-11-15): a step as a timed continuous pulse, the route a camera's moves take, and the picture's check.</summary>
public class PtzPulseTests
{
    private static readonly IReadOnlyList<SpeedStep> Speeds = AutotrackFigures.SpeedSteps;

    [Fact]
    public void A_pulse_takes_the_slowest_speed_that_covers_the_offset_within_the_longest_pulse()
    {
        PtzPulsePlan plan = PtzPulse.Plan(0.35, 0, Speeds, Speeds)!;

        // 0.35 of the picture: 0.04 and 0.09 a second would take longer than 2 s, 0.18 takes 1.94 s.
        Assert.Equal(0.6, plan.Pan);
        Assert.Equal(0, plan.Tilt);
        Assert.Equal(TimeSpan.FromMilliseconds(1944), plan.Length);
        Assert.Equal(0.18, plan.PanImageSpeed);
        Assert.Equal(0.35, plan.PanImageSpeed * plan.Length.TotalSeconds, 2);
    }

    [Fact]
    public void A_far_offset_is_the_fastest_speed_for_the_longest_pulse_and_says_how_far_that_really_turns()
    {
        PtzPulsePlan plan = PtzPulse.Plan(-2, 0, Speeds, Speeds)!;

        Assert.Equal(-1.0, plan.Pan);
        Assert.Equal(PtzPulse.Longest, plan.Length);
        Assert.Equal(-0.7, plan.PanImageSpeed);
    }

    [Fact]
    public void A_near_offset_is_the_shortest_pulse_at_the_slowest_speed()
    {
        PtzPulsePlan plan = PtzPulse.Plan(0, -0.01, Speeds, Speeds)!;

        Assert.Equal(PtzPulse.Shortest, plan.Length);
        Assert.Equal(-0.2, plan.Tilt);
        Assert.Equal(-0.04, plan.TiltImageSpeed);
    }

    [Fact]
    public void Both_axes_share_one_length_and_the_smaller_takes_its_nearest_speed()
    {
        PtzPulsePlan plan = PtzPulse.Plan(0.35, 0.09, Speeds, Speeds)!;

        Assert.Equal(0.6, plan.Pan);
        Assert.Equal(0.2, plan.Tilt);
        Assert.Equal(0.04, plan.TiltImageSpeed);
    }

    [Fact]
    public void A_camera_that_moves_one_axis_at_a_time_gets_the_larger_axis_only_and_nothing_is_no_pulse()
    {
        PtzPulsePlan plan = PtzPulse.Plan(0.35, 0.2, Speeds, Speeds, diagonal: false)!;

        Assert.Equal(0, plan.Tilt);
        Assert.Equal(0, plan.TiltImageSpeed);
        Assert.Null(PtzPulse.Plan(0.001, 0, Speeds, Speeds));
    }

    [Fact]
    public void Measured_rates_give_the_speeds_with_the_standard_shares_where_the_view_is_not_calibrated_and_swap_with_the_axes()
    {
        var response = new PtzResponse { PanRates = [new(0.5, 0.25)], PanWidth = 2, TiltRates = [new(0.5, 0.15)], TiltWidth = 2 };

        (IReadOnlyList<SpeedStep> horizontal, IReadOnlyList<SpeedStep> vertical) = PtzPulse.Speeds(response, null, null, swapAxes: false);
        (IReadOnlyList<SpeedStep> swappedH, _) = PtzPulse.Speeds(response, null, null, swapAxes: true);
        (IReadOnlyList<SpeedStep> standard, _) = PtzPulse.Speeds(null, null, null, swapAxes: false);

        Assert.Equal(new SpeedStep(0.5, 0.5), Assert.Single(horizontal));
        Assert.Equal(new SpeedStep(0.5, 0.5), Assert.Single(vertical));
        Assert.Equal(vertical, swappedH);
        Assert.Equal(AutotrackFigures.SpeedSteps, standard);
    }

    private static readonly PtzNodeFacts Full = new() { ContinuousPanTilt = true, RelativePanTilt = true };

    [Fact]
    public void The_route_is_the_steps_until_they_are_seen_ignored_then_pulses_then_nothing()
    {
        PtzCapabilities caps = PtzCapabilities.Untested;

        Assert.Equal(PtzStepRoute.Steps, PtzPulse.Route(Full, caps, null, hasStep: true));
        Assert.Equal(PtzStepRoute.Steps, PtzPulse.Route(null, caps, null, hasStep: false));
        Assert.Equal(PtzStepRoute.Pulses, PtzPulse.Route(Full, caps, new PtzStepsRecord { Steps = PtzStepVerdict.Ignored }, hasStep: true));
        Assert.Equal(PtzStepRoute.Pulses, PtzPulse.Route(Full with { RelativePanTilt = false }, caps, null, hasStep: false));
        Assert.Equal(PtzStepRoute.None, PtzPulse.Route(Full, caps, new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, Pulses = PtzStepVerdict.Ignored }, hasStep: true));
        Assert.Equal(PtzStepRoute.None, PtzPulse.Route(new PtzNodeFacts(), caps, null, hasStep: false));
        Assert.Equal(PtzStepRoute.None, PtzPulse.Route(Full, caps with { TestedAt = DateTimeOffset.UnixEpoch, CanMove = false }, null, hasStep: true));
        Assert.Equal(PtzStepRoute.Pulses, PtzPulse.Route(Full, caps with { TestedAt = DateTimeOffset.UnixEpoch, CanMove = false }, new PtzStepsRecord { Steps = PtzStepVerdict.Ignored, Pulses = PtzStepVerdict.Works }, hasStep: true));
    }

    private static PictureSample Noise(int shiftX, int shiftY, int seed = 1, Func<int, int, byte?>? over = null)
    {
        byte[] grey = new byte[64 * 36];
        for (int y = 0; y < 36; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                uint h = unchecked((uint)((x + shiftX) * 73856093) ^ (uint)((y + shiftY) * 19349663) ^ (uint)(seed * 83492791));
                h ^= h >> 13;
                h *= 0x5bd1e995;
                grey[(y * 64) + x] = over?.Invoke(x, y) ?? (byte)(h >> 24);
            }
        }

        return new PictureSample(64, 36, grey, DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void The_picture_says_a_turn_when_it_shifted_and_none_when_it_stayed_or_a_person_walked_through()
    {
        PictureSample before = Noise(0, 0);

        Assert.True(PictureShift.Moved(before, Noise(5, 0)));
        Assert.True(PictureShift.Moved(before, Noise(-3, 2)));
        Assert.True(PictureShift.Moved(before, Noise(40, 0)));
        Assert.False(PictureShift.Moved(before, Noise(0, 0)));
        Assert.False(PictureShift.Moved(before, Noise(0, 0, over: (x, y) => x is > 20 and < 30 && y > 10 ? (byte)255 : null)));
        Assert.Null(PictureShift.Moved(before, before with { Width = 32 }));
    }

    [Fact]
    public void A_flat_picture_or_a_turn_too_small_to_see_is_no_verdict_never_not_moved()
    {
        PictureSample dark = Noise(0, 0, over: (_, _) => 12);
        PictureSample noise = Noise(0, 0);

        Assert.Null(PictureShift.Moved(dark, dark));
        Assert.Null(PictureShift.Moved(noise, noise, expectedShare: 0.01));
        Assert.False(PictureShift.Moved(noise, noise, expectedShare: 0.2));
    }
}
