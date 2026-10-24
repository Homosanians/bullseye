using Bullseye.Media.Domain;
using Bullseye.Media.Recording;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// A stream that says nothing for a second or more and then goes on has a gap in its own coverage, told as a
/// <see cref="DropCause.Stall"/>. The segment and its file are untouched: the pause is one long frame, as before.
/// </summary>
public class StreamRecorderGapTests
{
    private readonly FaultInjectingSegmentStore _store = new();
    private readonly List<DropRange> _drops = [];

    private StreamRecorder Recorder(StreamRecorderOptions? options = null)
    {
        var events = new SegmentEvents { Dropped = drop => _drops.Add(drop) };
        var recorder = new StreamRecorder("gate", StreamRole.Main, _store, options ?? new StreamRecorderOptions(), new RecordedLog(), events);
        recorder.BeginSession(VideoCodec.H264);
        return recorder;
    }

    /// <summary>Frames at <paramref name="step"/> from <paramref name="from"/> up to but not including <paramref name="to"/>, a keyframe every <paramref name="gop"/>.</summary>
    private static void Frames(StreamRecorder recorder, long from, long to, long step = F, long gop = S)
    {
        for (long at = from; at < to; at += step)
        {
            recorder.Append(at % gop == 0 ? Key(at) : Delta(at));
        }
    }

    private async Task<IReadOnlyList<DropRange>> Told(StreamRecorder recorder)
    {
        recorder.Complete();
        await recorder.ReportsDelivered().WaitAsync(TimeSpan.FromSeconds(30));
        return _drops;
    }

    [Fact]
    public async Task A_stall_of_one_and_a_half_seconds_inside_a_segment_is_told_as_a_gap_from_where_the_last_frame_ends_to_the_next_frame()
    {
        StreamRecorder recorder = Recorder();

        // Four seconds of video; the last frame is at 3.96 s and lasts to 4.00 s. Then nothing for 1.5 s.
        Frames(recorder, 0, 4 * S);
        long resume = (4 * S) - F + (3 * S / 2);
        recorder.Append(Delta(resume));
        Frames(recorder, resume + F, resume + (2 * S));

        IReadOnlyList<DropRange> told = await Told(recorder);

        DropRange gap = Assert.Single(told);
        Assert.Equal(DropCause.Stall, gap.Cause);
        Assert.Equal(StreamRole.Main, gap.Stream);
        Assert.Equal(StartUtc.AddSeconds(4.0), gap.Start);
        Assert.Equal(StartUtc.AddSeconds(5.46), gap.End);
        Assert.Single(_store.Inner.Segments);
    }

    [Fact]
    public async Task A_pause_shorter_than_the_threshold_is_no_gap()
    {
        StreamRecorder recorder = Recorder();
        Frames(recorder, 0, 4 * S);
        long resume = (4 * S) - F + (9 * S / 10);
        recorder.Append(Delta(resume));
        Frames(recorder, resume + F, resume + S);

        Assert.Empty(await Told(recorder));
    }

    [Fact]
    public async Task The_threshold_is_twice_the_frame_interval_when_that_is_more_than_a_second()
    {
        // A stream of one frame every 0.8 s, a keyframe every 4th. A step of 1.5 s is under twice the interval (1.6 s).
        long step = 8 * S / 10;
        StreamRecorder under = Recorder();
        Frames(under, 0, 12 * step, step, gop: 4 * step);
        under.Append(Delta((11 * step) + (3 * S / 2)));
        Assert.DoesNotContain(await Told(under), drop => drop.Cause == DropCause.Stall);

        // A step of 2 s is over it.
        _drops.Clear();
        StreamRecorder over = Recorder();
        Frames(over, 0, 12 * step, step, gop: 4 * step);
        over.Append(Delta((11 * step) + (2 * S)));
        Assert.Single(await Told(over), drop => drop.Cause == DropCause.Stall);
    }

    [Fact]
    public async Task Past_the_cap_a_new_gap_widens_the_last_one_so_the_records_stay_bounded()
    {
        StreamRecorder recorder = Recorder(new StreamRecorderOptions { MaxGapsPerSegment = 3, SegmentLength = TimeSpan.FromMinutes(5) });
        Frames(recorder, 0, 2 * S);
        long last = (2 * S) - F;
        long resume = 0;
        for (int i = 0; i < 10; i++)
        {
            // Normal frames, then 1.5 s of nothing, ten times over.
            resume = last + (3 * S / 2);
            recorder.Append(Delta(resume));
            Frames(recorder, resume + F, resume + (10 * F));
            last = resume + (9 * F);
        }

        IReadOnlyList<DropRange> told = await Told(recorder);

        // Ten stalls, three starts: the seven past the cap widen the third.
        Assert.Equal(10, told.Count);
        Assert.Equal(3, told.Select(drop => drop.Start).Distinct().Count());
        DropRange widest = told.MaxBy(drop => drop.End - drop.Start);
        Assert.Equal(told[2].Start, widest.Start);
        Assert.Equal(StartUtc.AddMilliseconds(resume * 1000 / S), told[^1].End);
    }

    [Fact]
    public async Task A_break_is_no_gap()
    {
        StreamRecorder recorder = Recorder();
        Frames(recorder, 0, 4 * S);

        // Ten seconds of nothing is a jump: the segment ends, which the missing footage shows as it always did.
        Frames(recorder, 14 * S, 17 * S);

        Assert.Empty(await Told(recorder));
        Assert.Equal(2, _store.Inner.Segments.Count);
    }

    [Fact]
    public async Task A_threshold_of_zero_turns_the_marking_off()
    {
        StreamRecorder recorder = Recorder(new StreamRecorderOptions { GapThreshold = TimeSpan.Zero });
        Frames(recorder, 0, 4 * S);
        recorder.Append(Delta((4 * S) - F + (2 * S)));

        Assert.Empty(await Told(recorder));
    }
}
