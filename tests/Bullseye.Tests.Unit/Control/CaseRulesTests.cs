using Bullseye.Control.Domain.Cases;

namespace Bullseye.Tests.Unit.Control;

public sealed class CaseRulesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);

    private static (string CameraId, DateTimeOffset Start, DateTimeOffset End) Span(string camera, int startMinute, int endMinute) =>
        (camera, Noon.AddMinutes(startMinute), Noon.AddMinutes(endMinute));

    [Fact]
    public void Overlapping_and_touching_clips_of_one_camera_merge_into_one_lock()
    {
        IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> locked = CaseRules.LockedRanges(
        [
            Span("gate", 10, 20),
            Span("gate", 0, 5),
            Span("gate", 5, 8),
            Span("gate", 15, 30),
            Span("gate", 12, 14),
            Span("gate", 40, 50),
        ]);

        Assert.Equal([Span("gate", 0, 8), Span("gate", 10, 30), Span("gate", 40, 50)], locked);
    }

    [Fact]
    public void Clips_of_different_cameras_never_merge()
    {
        IReadOnlyList<(string CameraId, DateTimeOffset Start, DateTimeOffset End)> locked = CaseRules.LockedRanges(
        [
            Span("yard", 0, 10),
            Span("gate", 5, 15),
            Span("gate", 0, 10),
        ]);

        Assert.Equal([Span("gate", 0, 15), Span("yard", 0, 10)], locked);
    }

    [Fact]
    public void A_clip_that_ends_before_it_starts_locks_nothing_and_no_clips_lock_nothing()
    {
        Assert.Empty(CaseRules.LockedRanges([]));
        Assert.Empty(CaseRules.LockedRanges([Span("gate", 10, 10), Span("gate", 10, 5)]));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(21_600, true)]
    [InlineData(21_601, false)]
    public void A_clip_lasts_one_second_to_six_hours(int seconds, bool allowed) =>
        Assert.Equal(allowed, CaseRules.IsClipLength(TimeSpan.FromSeconds(seconds)));
}
