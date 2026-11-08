using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Tests.Unit.AiDomain;

public class StreamOffsetTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_main_stream_300_ms_late_measures_300()
    {
        // The sub stream at 10 fps, the main at 25 fps showing every moment 300 ms after the sub does.
        OffsetMeasurement? measured = StreamOffset.Measure(Curve(fps: 10, lag: 0), Curve(fps: 25, lag: 300, from: -3000, to: 23_000));

        Assert.NotNull(measured);
        Assert.InRange(measured.Offset.TotalMilliseconds, 290, 310);
        Assert.True(measured.Score > 0.8);
    }

    [Fact]
    public void A_main_stream_ahead_of_the_sub_measures_a_negative_offset()
    {
        OffsetMeasurement? measured = StreamOffset.Measure(Curve(fps: 12, lag: 0), Curve(fps: 30, lag: -150, from: -3000, to: 23_000));

        Assert.NotNull(measured);
        Assert.InRange(measured.Offset.TotalMilliseconds, -160, -140);
    }

    [Fact]
    public void A_scene_where_nothing_moves_measures_nothing()
    {
        IReadOnlyList<ChangeSample> still = Enumerable.Range(0, 200).Select(i => new ChangeSample(T0.AddMilliseconds(i * 100), 2.0)).ToList();

        Assert.Null(StreamOffset.Measure(still, still));
    }

    [Fact]
    public void Too_few_frames_measure_nothing()
    {
        Assert.Null(StreamOffset.Measure(Curve(fps: 10, lag: 0, to: 500), Curve(fps: 25, lag: 300)));
    }

    [Fact]
    public void A_change_is_the_mean_difference_per_second_stamped_halfway()
    {
        var dark = new GreyPlane(4, 2, new byte[8]);
        var light = new GreyPlane(4, 2, Enumerable.Repeat((byte)10, 8).ToArray());

        ChangeSample? change = StreamOffset.Change(T0, dark, T0.AddMilliseconds(100), light);

        Assert.Equal(new ChangeSample(T0.AddMilliseconds(50), 100), change);
        Assert.Null(StreamOffset.Change(T0, dark, T0.AddMilliseconds(100), new GreyPlane(2, 2, new byte[4])));
        Assert.Null(StreamOffset.Change(T0, dark, T0, light));
        Assert.Null(StreamOffset.Change(T0, dark, T0.AddMilliseconds(100), light, nextToKeyframe: true));
    }

    [Fact]
    public void A_lag_beyond_the_search_is_refused_rather_than_read_as_its_edge()
    {
        Assert.Null(StreamOffset.Measure(Curve(fps: 10, lag: 0), Curve(fps: 25, lag: 3100, from: -3000, to: 23_000)));
        Assert.True(StreamOffset.Peak(Curve(fps: 10, lag: 0), Curve(fps: 25, lag: 3100, from: -3000, to: 23_000))?.AtEdge);
    }

    [Fact]
    public void Repetitive_motion_agrees_at_many_lags_and_measures_nothing()
    {
        // Branches swaying every 0.8 s, with the camera's noise: every lag a period apart agrees almost as well as the true one.
        OffsetMeasurement? measured = StreamOffset.Measure(Sway(fps: 10, lag: 0, seed: 1), Sway(fps: 25, lag: 300, seed: 2, from: -3000, to: 23_000));

        Assert.Null(measured);
        OffsetPeak? peak = StreamOffset.Peak(Sway(fps: 10, lag: 0, seed: 1), Sway(fps: 25, lag: 300, seed: 2, from: -3000, to: 23_000));
        Assert.NotNull(peak);
        Assert.True(peak.Prominence < StreamOffset.MinProminence / 2, $"prominence {peak.Prominence}");
    }

    [Fact]
    public void Distinct_events_over_swaying_and_noise_stand_clear_of_the_threshold()
    {
        // The same sway and noise, with cars passing: the true lag clears the runner-up by several times the threshold.
        List<ChangeSample> sub = Mix(Curve(fps: 10, lag: 0), Sway(fps: 10, lag: 0, seed: 3));
        List<ChangeSample> main = Mix(Curve(fps: 25, lag: 300, from: -3000, to: 23_000), Sway(fps: 25, lag: 300, seed: 4, from: -3000, to: 23_000));

        OffsetMeasurement? measured = StreamOffset.Measure(sub, main);

        Assert.NotNull(measured);
        Assert.InRange(measured.Offset.TotalMilliseconds, 280, 320);
        Assert.True(measured.Prominence > 2 * StreamOffset.MinProminence, $"prominence {measured.Prominence}");
        Assert.Equal(TimeSpan.FromMilliseconds(50), measured.Resolution);
    }

    private static List<ChangeSample> Mix(List<ChangeSample> a, List<ChangeSample> b)
    {
        Assert.Equal(a.Count, b.Count);
        return a.Zip(b, (x, y) => new ChangeSample(x.At, x.Rate + y.Rate)).ToList();
    }

    /// <summary>Periodic motion (0.8 s) and per-frame noise, as a stream at <paramref name="fps"/> sees it, <paramref name="lag"/> ms late.</summary>
    private static List<ChangeSample> Sway(int fps, int lag, int seed, int from = 0, int to = 20_000)
    {
        var random = new Random(seed);
        double frame = 1000.0 / fps;
        var samples = new List<ChangeSample>();
        for (double at = from; at + frame <= to; at += frame)
        {
            double middle = at + (frame / 2);
            double scene = middle - lag;
            double rate = 20 + (15 * Math.Abs(Math.Sin(Math.PI * scene / 800))) + (random.NextDouble() * 3);
            samples.Add(new ChangeSample(T0.AddMilliseconds(middle), rate));
        }

        return samples;
    }

    /// <summary>
    /// A scene's change over 20 s: bursts of movement at made-up times, as a stream at <paramref name="fps"/> sees it, each moment
    /// stamped <paramref name="lag"/> ms after it happened.
    /// </summary>
    private static List<ChangeSample> Curve(int fps, int lag, int from = 0, int to = 20_000)
    {
        double[] bursts = [700, 1900, 2600, 4100, 5300, 5800, 7400, 9100, 10_200, 11_900, 13_300, 14_000, 15_800, 17_200, 18_500];
        double frame = 1000.0 / fps;
        var samples = new List<ChangeSample>();
        for (double at = from; at + frame <= to; at += frame)
        {
            double middle = at + (frame / 2);
            double scene = middle - lag;
            double rate = 1.0 + bursts.Sum(b => 40 * Math.Exp(-Math.Pow((scene - b) / 120.0, 2)));
            samples.Add(new ChangeSample(T0.AddMilliseconds(middle), rate));
        }

        return samples;
    }
}
