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
        OffsetMeasurement? measured = StreamOffset.Measure(Curve(fps: 10, lag: 0), Curve(fps: 25, lag: 300, from: -1000, to: 21_000));

        Assert.NotNull(measured);
        Assert.InRange(measured.Offset.TotalMilliseconds, 290, 310);
        Assert.True(measured.Score > 0.8);
    }

    [Fact]
    public void A_main_stream_ahead_of_the_sub_measures_a_negative_offset()
    {
        OffsetMeasurement? measured = StreamOffset.Measure(Curve(fps: 12, lag: 0), Curve(fps: 30, lag: -150, from: -1000, to: 21_000));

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
