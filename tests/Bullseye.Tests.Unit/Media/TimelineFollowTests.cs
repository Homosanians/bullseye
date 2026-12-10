using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>
/// A camera clock off by more than the 500 ppm slew and less than the 10 % at which the rate is corrected: a camera whose encoder
/// falls behind its own timestamps in daylight, 0.2 to 1 % slow, did this to a recording. Its sub stream sat over three minutes
/// behind the clock, its main stream twenty seconds, so an event's low-quality clip showed footage from minutes after the event.
/// <see cref="DriftingCamera"/> checks every frame: time only moves forward, and no step changes by more than the timeline allows.
/// </summary>
public class TimelineFollowTests
{
    private const long FramesPerSecond = 25;
    private const long FramesPerHour = 60 * 60 * FramesPerSecond;

    /// <summary>Frames arrive up to this late, as they do over a network: 30 ms.</summary>
    private const long Jitter = 30 * TimeSpan.TicksPerMillisecond;

    [Theory]
    [InlineData(-3_500)] // 0.35 % slow: the main stream of that camera in daylight
    [InlineData(-9_000)] // 0.9 % slow: its sub stream
    [InlineData(9_000)] // 0.9 % fast
    [InlineData(-50_000)] // 5 % slow
    [InlineData(-90_000)] // 9 % slow: just under where the rate is corrected
    public void A_camera_clock_off_by_more_than_the_slew_stays_within_seconds_of_the_server_clock(int ppmFast)
    {
        var camera = new DriftingCamera(Jitter);

        camera.Run(4 * FramesPerHour, DriftingCamera.FrameOfCameraFastBy(ppmFast));

        // Left alone 0.9 % is 130 s in four hours. Followed, the drift settles a second plus a second for each 2 % of rate, plus
        // what the clock loses in the twenty seconds the least late frame may be old; and 0.3 s for jitter and smoothing.
        double rate = Math.Abs(ppmFast) / 1_000_000.0;
        TimeSpan bound = TimeSpan.FromSeconds(1.3 + (rate / 0.02) + (rate * 20));
        Assert.Equal(0, camera.Jumps);
        Assert.True(camera.WorstDrift <= bound, $"{ppmFast} ppm: {camera.WorstDrift} from the clock at worst, more than {bound}.");
    }

    [Fact]
    public void A_camera_on_time_whose_frames_arrive_up_to_three_seconds_late_is_slewed_no_faster_than_500_ppm()
    {
        // On average its frames are 1.5 s late, but the least late of them is on time: its clock keeps time.
        var camera = new DriftingCamera(jitter: 3 * TimeSpan.TicksPerSecond);

        camera.Run(5 * 60 * FramesPerSecond);

        long fiveMinutesAt500Ppm = 5L * 60 * 90_000 * 500 / 1_000_000;
        Assert.Equal(0, camera.Jumps);
        Assert.InRange(camera.TotalSlew, 0, fiveMinutesAt500Ppm + 1);
    }

    [Fact]
    public void A_camera_slow_by_day_whose_frames_arrive_up_to_three_seconds_late_is_still_followed()
    {
        var camera = new DriftingCamera(jitter: 3 * TimeSpan.TicksPerSecond);

        camera.Run(4 * FramesPerHour, DriftingCamera.FrameOfCameraFastBy(-9_000));

        // The bound of the steady camera, and the three seconds a frame may be late on top.
        Assert.Equal(0, camera.Jumps);
        Assert.True(camera.Last.Drift > TimeSpan.FromSeconds(-(1.3 + 0.45 + 0.18 + 3)), $"{camera.Last.Drift} from the clock.");
    }

    [Fact]
    public void The_two_streams_of_a_camera_whose_clock_runs_slow_by_day_show_the_same_moment_at_the_same_time()
    {
        // The same camera's main and sub streams, each slow at its own rate, through a working day.
        var main = new DriftingCamera(Jitter);
        var sub = new DriftingCamera(Jitter, firstRtp: 1_000);
        long day = 8 * 60 * 60 * TimeSpan.TicksPerSecond;
        long mainFrame = DriftingCamera.FrameOfCameraFastBy(-3_500), subFrame = DriftingCamera.FrameOfCameraFastBy(-9_000);

        main.Run(day / mainFrame, mainFrame);
        sub.Run(day / subFrame, subFrame);

        // Both have run for the same eight hours of the server's clock, give or take a frame. A frame recorded at this moment is
        // placed this far from where the other stream places one of the same moment.
        TimeSpan apart = (main.Last.Drift - sub.Last.Drift).Duration();
        Assert.True(apart <= TimeSpan.FromMilliseconds(500), $"The streams are {apart} apart on the timeline.");
    }
}
