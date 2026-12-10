using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using Bullseye.Tests.Unit.Media;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Delivery;

/// <summary>
/// A replay of the pattern seen on a Dahua camera over a poor link (fake data only): the picture is made at 25
/// frames a second, but is delivered in bursts four seconds apart, so the arrival of a frame is up to four seconds after
/// its time; and once its timestamps leap ahead (an encoder that restarts its counter), which the timeline answers by
/// setting the time from the clock. Live view must not show that as a step.
/// </summary>
public class LiveBurstReplayTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private const int FramesPerBurst = 100;

    private sealed record Replay(List<TimelineSample> Samples, List<AccessUnit> Units);

    private static Replay Run(int frames, int leapAt, long leapTicks)
    {
        var time = new ManualTimeProvider(Start);
        var timeline = new StreamTimeline(new UnifiedClock(time));
        var samples = new List<TimelineSample>();
        var units = new List<AccessUnit>();
        TimeSpan now = TimeSpan.Zero;
        long rtp = 1_000_000;
        for (int i = 0; i < frames; i++)
        {
            if (i == leapAt)
            {
                rtp += leapTicks;
            }

            // Every other burst of a hundred frames is held back four seconds; what is behind it follows in a clump.
            TimeSpan arrival = TimeSpan.FromMilliseconds(i * 40) + (i / FramesPerBurst % 2 == 1 ? TimeSpan.FromSeconds(4) : TimeSpan.Zero);
            arrival = arrival > now ? arrival : now;
            if (arrival > now)
            {
                time.Advance(arrival - now);
                now = arrival;
            }

            TimelineSample sample = timeline.Map(unchecked((uint)rtp), atKeyframe: i % 25 == 0);
            samples.Add(sample);
            AccessUnit unit = i % 25 == 0 ? Key(0) : Delta(0);
            units.Add(unit with { Time = sample.Time, TimelineBroke = sample.Jumped || sample.Retimed });
            rtp += F;
        }

        return new Replay(samples, units);
    }

    private static List<long> Steps(Replay replay) =>
        [.. replay.Samples.Zip(replay.Samples.Skip(1), (before, after) => after.Time.Ticks - before.Time.Ticks)];

    [Fact]
    public void Bursts_with_four_seconds_of_drift_are_not_jumps_and_the_timeline_goes_on_at_the_cameras_pace()
    {
        Replay replay = Run(frames: 3_000, leapAt: -1, leapTicks: 0);

        Assert.DoesNotContain(replay.Samples, sample => sample.Jumped);
        // The drift swung from 0 to 4 s behind, and the timeline followed the clock by 500 ppm at most.
        Assert.Contains(replay.Samples, sample => sample.Drift < -TimeSpan.FromSeconds(3));
        Assert.All(Steps(replay), step => Assert.InRange(step, F - 2, F + 2));
    }

    [Fact]
    public void A_leap_of_the_cameras_timestamps_re_anchors_the_timeline_once_and_live_view_sees_no_step()
    {
        Replay replay = Run(frames: 3_000, leapAt: 1_150, leapTicks: 8 * S);

        Assert.Single(replay.Samples, sample => sample.Jumped);
        Assert.Single(replay.Units, unit => unit.TimelineBroke);
        // The timeline did step: the time was set from the clock, which was behind the frames by the burst's delay.
        Assert.Contains(Steps(replay), step => step > 2 * S);

        var fragmenter = new LiveFragmenter(VideoCodec.H264);
        var file = new MemoryStream();
        foreach (AccessUnit unit in replay.Units)
        {
            foreach (LiveMessage message in fragmenter.Push(unit).Where(message => !message.IsText))
            {
                file.Write(message.Payload.Span);
            }
        }

        file.Position = 0;
        FragmentScan scan = FragmentReader.Read(file);
        long next = 0;
        foreach (Fragment fragment in scan.Fragments)
        {
            Assert.Equal(next, fragment.BaseDecodeTime);
            // Set from a late arrival, the timeline stands seconds ahead of the camera and gives it back: past a second of drift a
            // frame may be shortened by up to 10 %. A step would be seconds.
            Assert.InRange(fragment.Duration, F - (F / 10) - 1, F + 2);
            next += fragment.Duration;
        }

        Assert.Equal(replay.Units.Count - 1, scan.Fragments.Count);
    }

    [Fact]
    public void The_times_the_recorder_is_given_are_the_timelines_own()
    {
        Replay replay = Run(frames: 1_200, leapAt: 600, leapTicks: 8 * S);

        Assert.Equal(replay.Samples.Select(sample => sample.Time), replay.Units.Select(unit => unit.Time));
    }
}
