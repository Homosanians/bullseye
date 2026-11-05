using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// The space held by cases, as a pass reports it: the locked footage of the whole index, not only of the window
/// a round is shown, and the part only cases keep: locked footage past its days, or older than footage of its stream that went for
/// space. Every size differs, so no figure stands in for another.
/// </summary>
public sealed partial class RetentionExecutorTests
{
    [Fact]
    public async Task The_locked_footage_counts_whole_though_the_window_shows_only_what_aged_out_and_only_aged_out_locked_footage_is_the_cases_own()
    {
        SegmentId old = Recorded(40, units: 12);
        SegmentId young = Recorded(3, units: 7);
        Recorded(2, units: 5);
        _marks = new RetentionMarks([], [new LockedRange("gate", old.StartUtc, old.StartUtc.AddSeconds(10)), new LockedRange("gate", young.StartUtc.AddSeconds(5), young.StartUtc.AddSeconds(6))]);

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(19 * U, report.LockedBytes);
        Assert.Equal(12 * U, report.CasesOnlyBytes);
        Assert.Contains(old, OnDisk);
    }

    [Fact]
    public async Task Locked_footage_older_than_footage_of_its_stream_that_went_for_space_is_kept_only_by_the_case()
    {
        // Ten days of one 10-unit segment a day, a limit of 45: the locked oldest stays and six younger ones go in its place.
        _configuration = _configuration with { SpaceLimitBytes = 45 * U };
        SegmentId[] days = [.. Enumerable.Range(1, 10).Select(day => Recorded(day + 0.5, units: day == 10 ? 11 : day == 2 ? 13 : 10))];
        SegmentId oldest = days[9];
        SegmentId recent = days[1];
        SegmentId other = Recorded(9.5, units: 4, camera: "yard");
        _marks = new RetentionMarks([], [new LockedRange("gate", oldest.StartUtc, oldest.StartUtc), new LockedRange("gate", recent.StartUtc, recent.StartUtc), new LockedRange("yard", other.StartUtc, other.StartUtc)]);

        using RetentionExecutor executor = Executor();
        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Contains(oldest, OnDisk);
        Assert.Equal((11 + 13 + 4) * U, report.LockedBytes);

        // The two-day clip is younger than what went. A clip is judged by its own stream: nothing of the yard's went for space.
        Assert.Equal(11 * U, report.CasesOnlyBytes);

        // The next pass still says so, with nothing more to delete.
        RetentionReport next = await executor.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, next.Deleted);
        Assert.Equal((11 * U, (11 + 13 + 4) * U), (next.CasesOnlyBytes, next.LockedBytes));
    }

    [Fact]
    public async Task No_case_holds_no_space_and_an_index_still_filling_does_not_say_what_only_cases_keep()
    {
        Recorded(40, units: 12);
        RetentionReport free = await Executor().RunOnceAsync(CancellationToken.None);
        Assert.Equal((0L, 0L), (free.LockedBytes, free.CasesOnlyBytes));

        SegmentId old = Recorded(41, units: 9);
        _marks = new RetentionMarks([], [new LockedRange("gate", old.StartUtc, old.StartUtc)]);
        _index.Dispose();
        _index = SegmentIndex.OpenOrRebuild(IndexPath, _store.Inner, _time, out _, fill: false);
        Assert.False(_index.IsComplete);

        RetentionReport filling = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal(9 * U, filling.LockedBytes);
        Assert.Null(filling.CasesOnlyBytes);
    }
}
