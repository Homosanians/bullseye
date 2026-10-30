using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>Which segments lose their audio (D18): by the segment's end, against the camera's own audio retention.</summary>
public class AudioExpiryTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);

    private static AudioCandidate Candidate(RecordedSegment segment) => new(segment.Id, segment.Id.StartUtc + segment.Duration);

    private static IReadOnlyList<SegmentId> Expiring(RetentionPolicy policy, params RecordedSegment[] segments) =>
        AudioExpiry.Expiring(segments.Select(Candidate), policy, Footage.Now);

    [Fact]
    public void Audio_older_than_its_retention_expires_and_the_video_stays()
    {
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { AudioRetentionDays = 7 });
        RecordedSegment old = Footage.AgedDays("gate", StreamRole.Main, 8);
        RecordedSegment young = Footage.AgedDays("gate", StreamRole.Main, 6);

        Assert.Equal([old.Id], Expiring(policy, old, young));

        // The picture is the video's retention's: thirty days, so neither segment goes.
        Assert.Empty(Footage.Plan(Footage.Snapshot([old, young]), policy).Deletions);
    }

    [Fact]
    public void A_segment_straddling_the_cutoff_keeps_its_audio_until_its_end_passes()
    {
        RetentionPolicy policy = Footage.Policy(Footage.Camera with { AudioRetentionDays = 7 });

        // It began before the cutoff and ends a tick after it.
        RecordedSegment straddling = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromDays(7) - Tick);
        Assert.True(straddling.Id.StartUtc < Footage.Now - TimeSpan.FromDays(7));
        Assert.Empty(Expiring(policy, straddling));

        // Once its end has passed the cutoff, it goes whole.
        RecordedSegment passed = Footage.Aged("gate", StreamRole.Sub, TimeSpan.FromDays(7) + Tick);
        Assert.Equal([passed.Id], Expiring(policy, passed));
    }

    [Fact]
    public void Unset_audio_retention_follows_the_video_and_expires_nothing_early()
    {
        RetentionPolicy policy = Footage.Policy();
        RecordedSegment month = Footage.AgedDays("gate", StreamRole.Main, 29);
        RecordedSegment older = Footage.AgedDays("gate", StreamRole.Main, 400);

        Assert.Null(AudioExpiry.Cutoff(policy, "gate", Footage.Now));
        Assert.Empty(Expiring(policy, month, older));

        // A value outside the planner's days is no retention of its own either.
        Assert.Empty(Expiring(Footage.Policy(Footage.Camera with { AudioRetentionDays = double.NaN }), month, older));
        Assert.Empty(Expiring(Footage.Policy(Footage.Camera with { AudioRetentionDays = 0 }), month, older));
    }

    [Fact]
    public void A_camera_override_beats_the_global_audio_retention()
    {
        RetentionPolicy policy = Footage.Policy(
            Footage.Camera with { AudioRetentionDays = 20 },
            long.MaxValue,
            ("door", Footage.Camera with { AudioRetentionDays = 2 }),
            ("yard", Footage.Camera));
        RecordedSegment gate = Footage.AgedDays("gate", StreamRole.Main, 3);
        RecordedSegment door = Footage.AgedDays("door", StreamRole.Main, 3);
        RecordedSegment yard = Footage.AgedDays("yard", StreamRole.Main, 25);
        RecordedSegment gateOld = Footage.AgedDays("gate", StreamRole.Sub, 21);

        // The door keeps two days of sound, the gate the global twenty, and the yard's own entry has none of its own.
        Assert.Equal([door.Id, gateOld.Id], Expiring(policy, gate, door, yard, gateOld));
    }
}
