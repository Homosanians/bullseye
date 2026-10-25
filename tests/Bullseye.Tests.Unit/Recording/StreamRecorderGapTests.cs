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
    public async Task The_last_stall_is_kept_for_the_stats_overlay_and_is_none_before_one()
    {
        StreamRecorder recorder = Recorder();
        Frames(recorder, 0, 4 * S);
        Assert.Null(recorder.LastStall);

        long resume = (4 * S) - F + (3 * S / 2);
        recorder.Append(Delta(resume));
        Frames(recorder, resume + F, resume + (2 * S));

        StallMark mark = Assert.IsType<StallMark>(recorder.LastStall);
        Assert.Equal(StartUtc.AddSeconds(4.0), mark.Start);
        Assert.Equal(TimeSpan.FromSeconds(1.46), mark.Length);
        await Told(recorder);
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
    public async Task Past_the_cap_the_two_nearest_gaps_are_merged_and_the_footage_after_the_last_stall_stays_covered()
    {
        StreamRecorder recorder = Recorder(new StreamRecorderOptions { SegmentLength = TimeSpan.FromMinutes(30) });
        Frames(recorder, 0, S);
        long last = S - F;
        List<(long Start, long End)> stalls = [];

        // Forty stalls of 1.5 s, 20 s apart (one pair 16 s apart: the nearest), all in one segment.
        for (int i = 0; i < 40; i++)
        {
            long spacing = i == 20 ? 16 * S : 20 * S;
            long resume = last + (3 * S / 2);
            stalls.Add((last + F, resume));
            recorder.Append(Delta(resume));
            Frames(recorder, resume + F, resume + spacing);
            last = resume + spacing - F;
        }

        IReadOnlyList<DropRange> told = await Told(recorder);

        Assert.Single(_store.Inner.Segments);
        Assert.True(told.Count <= 12, $"{told.Count} gaps");
        Assert.All(told, drop => Assert.Equal(DropCause.Stall, drop.Cause));
        DateTimeOffset At(long ticks) => StartUtc.AddMilliseconds(ticks * 1000 / S);
        HashSet<DateTimeOffset> starts = [.. stalls.Select(stall => At(stall.Start))];
        HashSet<DateTimeOffset> ends = [.. stalls.Select(stall => At(stall.End))];

        // Every gap runs from the start of a real stall to the end of a real one, and none reaches past the last stall.
        Assert.All(told, drop =>
        {
            Assert.Contains(drop.Start, starts);
            Assert.Contains(drop.End, ends);
        });
        Assert.Equal(At(stalls[0].Start), told.Min(drop => drop.Start));
        Assert.Equal(At(stalls[^1].End), told.Max(drop => drop.End));

        // Footage stays covered between the gaps that were not merged: they are apart, and the last one ends at the last stall.
        DropRange[] ordered = [.. told.OrderBy(drop => drop.Start)];
        for (int i = 1; i < ordered.Length; i++)
        {
            Assert.True(ordered[i].Start > ordered[i - 1].End, "gaps that touch");
        }

        Assert.True(ordered.Length >= 6, $"{ordered.Length} gaps");
    }

    private static long Burst(StreamRecorder recorder, long start, bool key)
    {
        for (int i = 0; i < 10; i++)
        {
            long at = start + (i * F);
            recorder.Append(i == 0 && key ? Key(at) : Delta(at));
        }

        return start + (9 * F);
    }

    [Fact]
    public async Task A_smooth_stream_with_a_stall_of_exactly_one_second_has_a_gap()
    {
        StreamRecorder recorder = Recorder();
        Frames(recorder, 0, 4 * S);
        long resume = (4 * S) - F + S;
        recorder.Append(Delta(resume));
        Frames(recorder, resume + F, resume + S);

        DropRange gap = Assert.Single(await Told(recorder));
        Assert.Equal(StartUtc.AddSeconds(4), gap.Start);
        Assert.Equal(StartUtc.AddMilliseconds((resume * 1000) / S), gap.End);
    }

    [Fact]
    public async Task A_bursty_stream_with_pauses_of_three_seconds_has_no_gap_after_the_first_pause()
    {
        StreamRecorder recorder = Recorder();
        long last = -3 * S;
        for (int burst = 0; burst < 10; burst++)
        {
            last = Burst(recorder, last + (3 * S), key: burst % 2 == 0);
        }

        // Judged once, as each pause ends: the first has no pause before it and is marked (accepted); every later one is the stream's routine.
        IReadOnlyList<DropRange> told = await Told(recorder);
        Assert.True(told.Count <= 1, $"{told.Count} gaps");
        Assert.All(told, drop => Assert.True(drop.End < StartUtc.AddSeconds(4), "a gap after the first pause"));
        Assert.Single(_store.Inner.Segments);
    }

    [Fact]
    public async Task A_bursty_stream_that_freezes_for_nine_and_a_half_seconds_has_that_one_gap()
    {
        StreamRecorder recorder = Recorder();
        long last = -3 * S;
        for (int burst = 0; burst < 8; burst++)
        {
            last = Burst(recorder, last + (3 * S), key: burst % 2 == 0);
        }

        // The freeze: the connection stays up and nothing comes for 9.5 s; then the bursts go on.
        long freezeStart = last + F;
        last = Burst(recorder, last + (19 * S / 2), key: false);
        long freezeEnd = last - (9 * F);
        for (int burst = 0; burst < 4; burst++)
        {
            last = Burst(recorder, last + (3 * S), key: burst % 2 == 0);
        }

        // Besides the first pause of the stream (marked, accepted), the freeze is the only gap.
        IReadOnlyList<DropRange> told = await Told(recorder);
        DropRange gap = Assert.Single(told, drop => drop.End > StartUtc.AddSeconds(4));
        Assert.True(told.Count <= 2, $"{told.Count} gaps");
        Assert.Equal(DropCause.Stall, gap.Cause);
        Assert.Equal(StartUtc.AddMilliseconds(freezeStart * 1000 / S), gap.Start);
        Assert.Equal(StartUtc.AddMilliseconds(freezeEnd * 1000 / S), gap.End);
        Assert.Single(_store.Inner.Segments);
    }

    [Fact]
    public async Task Stopping_completes_the_open_segment_up_to_the_last_frame_and_tells_its_gaps_before_it_is_closed()
    {
        List<string> told = [];
        var events = new SegmentEvents
        {
            Dropped = drop => told.Add($"gap {drop.Cause}"),
            Closed = (_, completed) => told.Add($"closed {completed}"),
        };
        var recorder = new StreamRecorder("gate", StreamRole.Main, _store, new StreamRecorderOptions(), new RecordedLog(), events);
        recorder.BeginSession(VideoCodec.H264);
        Frames(recorder, 0, 4 * S);
        long resume = (4 * S) - F + (3 * S / 2);
        recorder.Append(Delta(resume));
        Frames(recorder, resume + F, resume + (2 * S));
        long lastFrame = resume + (2 * S) - F;

        // The stop comes while the segment is open.
        recorder.Complete();
        await recorder.ReportsDelivered().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(["gap Stall", "closed True"], told);
        var stored = Assert.Single(_store.Inner.Segments);
        Assert.True(stored.Completed);
        using MemoryStream bytes = stored.Open();
        long ticks = Bullseye.Media.Mp4.FragmentReader.Read(bytes).Fragments.Sum(fragment => fragment.Duration);

        // The file runs to the end of the last frame received: nothing of the stop's segment is lost.
        Assert.Equal(lastFrame + F, ticks);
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
