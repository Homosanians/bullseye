using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Tests.Unit.Retention;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The built-in defaults read as the Standard preset: event footage kept past continuous footage within the event
/// share, under Automatic and under Fixed days (there within the days, continuous footage giving way under pressure). The policy is
/// built as the server builds it, from the settings through the desired configuration to the media core's retention policy, once for
/// the old Standard (event mode off, stored as such) and once for the new defaults (nothing stored). Switching must delete nothing that
/// still fits, and never what is locked, held back or the sub stream's newest hour.
/// </summary>
public class DefaultRetentionSwitchTests
{
    private static readonly DateTimeOffset Created = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ten = TimeSpan.FromMinutes(10);
    private static readonly string[] CameraIds = ["gate", "yard"];

    /// <summary>The old Standard, as a server that saved it stores it.</summary>
    private static readonly SettingsLayer OldStandard = new() { RetentionEventMode = RetentionEventMode.Off };

    public static TheoryData<string> Layers => ["old", "new"];

    private static SettingsLayer LayerOf(string name) => name == "old" ? OldStandard : SettingsLayer.Empty;

    private static CameraRecord Camera(string id) => new(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Created);

    private static CameraSecret Two(string id) => new("viewer", "sim-password", new Uri($"rtsp://192.0.2.10/{id}/main"), new Uri($"rtsp://192.0.2.10/{id}/sub"));

    /// <summary>The retention policy the media core runs for <paramref name="global"/>, with <paramref name="limit"/> bytes of space.</summary>
    private static RetentionPolicy PolicyOf(SettingsLayer global, long limit)
    {
        var desired = DesiredConfigurationBuilder.Build(1, [.. CameraIds.Select(Camera)], Two, global, new Dictionary<string, SettingsLayer>());
        CoreConfiguration core = WireMapping.ToCore(desired, 0, out IReadOnlyList<string> problems, out _);
        Assert.Empty(problems);
        var ids = core.Cameras.Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);
        return new RetentionPolicy
        {
            Global = core.GlobalRetention,
            Cameras = core.Cameras.ToDictionary(camera => camera.Id, camera => camera.Retention, StringComparer.Ordinal),
            SpaceLimitBytes = limit,
            Strategy = core.RetentionStrategy,
            CameraSharing = core.CameraSharing,
            RecordingCameras = ids,
            ConfiguredCameras = ids,
        };
    }

    /// <summary>
    /// Two cameras that differ: the gate, three days of a busy main stream with an event in every sixth segment; the yard, two days of
    /// a quieter one with an event in every ninth. Ten-minute segments, the newest ending now.
    /// </summary>
    private static RetentionSnapshot Recorded(
        IEnumerable<RecordedEvent>? extraEvents = null, IEnumerable<LockedRange>? locked = null, int gateEvery = 6, int yardEvery = 9, bool writing = false)
    {
        List<RecordedSegment> gate = [.. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1_000), .. Footage.Recording("gate", StreamRole.Sub, 3, Ten, 200)];
        List<RecordedSegment> yard = [.. Footage.Recording("yard", StreamRole.Main, 2, Ten, 600), .. Footage.Recording("yard", StreamRole.Sub, 2, Ten, 150)];
        IEnumerable<RecordedEvent> events = [
            .. gate.Where((_, i) => i % gateEvery == 0).Select(segment => Footage.EventInside(segment)),
            .. yard.Where((_, i) => i % yardEvery == 0).Select(segment => Footage.EventInside(segment)),
        ];
        return Footage.Snapshot([.. gate, .. yard, .. writing ? Writing(Ten, 1_000) : []], [.. events, .. extraEvents ?? []], locked);
    }

    /// <summary>
    /// The segment each stream is writing, as a row the planner is handed: it began where the newest closed one ends, now, and runs
    /// past it. A real snapshot leaves it out; here it is in, so a plan that would take it can fail the test.
    /// </summary>
    private static RecordedSegment[] Writing(TimeSpan length, long size) =>
        [.. CameraIds.SelectMany(camera => new[] { StreamRole.Main, StreamRole.Sub }.Select(stream => new RecordedSegment(new SegmentId(camera, stream, Footage.Now), length, size)))];

    private static List<RecordedSegment> Stream(RetentionSnapshot snapshot, string camera, StreamRole stream) =>
        [.. snapshot.Segments.Where(s => s.Id.CameraId == camera && s.Id.Stream == stream).OrderBy(s => s.Id.StartUtc)];

    private static HashSet<SegmentId> Gone(RetentionPlan plan) => plan.Deletions.Select(d => d.Segment).ToHashSet();

    /// <summary>The bytes of the segments that share time with an event still in progress, from its pre-roll on.</summary>
    private static long OpenEventBytes(RetentionSnapshot snapshot, RecordedEvent open, HashSet<SegmentId>? only = null) =>
        snapshot.Segments
            .Where(s => s.Id.CameraId == open.CameraId && s.Id.StartUtc + s.Duration > open.StartUtc - open.PreRoll && (only is null || only.Contains(s.Id)))
            .Sum(s => s.SizeBytes);

    private static RecordedEvent InProgress(string camera, TimeSpan startedAgo) =>
        new(camera, Footage.Now - startedAgo, null, true, Footage.PreRoll, Footage.PostRoll);

    [Fact]
    public void Under_automatic_the_built_in_defaults_keep_event_footage_by_its_share_and_a_stored_off_stays_off()
    {
        Assert.Equal(EventFootageMode.Share, PolicyOf(SettingsLayer.Empty, long.MaxValue).Global.EventMode);
        Assert.Equal(RetentionLimits.DefaultEventSpacePercent, PolicyOf(SettingsLayer.Empty, long.MaxValue).Global.EventSpacePercent);
        Assert.Equal(EventFootageMode.Off, PolicyOf(OldStandard, long.MaxValue).Global.EventMode);
    }

    /// <summary>Fixed 30 days on two cameras, an hour a segment, with two days past the days and an event in every tenth hour.</summary>
    private static RetentionSnapshot FixedDaysRecorded(IEnumerable<LockedRange>? locked = null, bool writing = false)
    {
        TimeSpan hour = TimeSpan.FromHours(1);
        List<RecordedSegment> segments =
        [
            .. Footage.Recording("gate", StreamRole.Main, 32, hour, 1_000), .. Footage.Recording("gate", StreamRole.Sub, 32, hour, 200),
            .. Footage.Recording("yard", StreamRole.Main, 32, hour, 800), .. Footage.Recording("yard", StreamRole.Sub, 32, hour, 150),
        ];
        return Footage.Snapshot(
            [.. segments, .. writing ? Writing(hour, 1_000) : []], segments.Where((_, i) => i % 10 == 0).Select(s => Footage.EventInside(s)), locked);
    }

    private static readonly SettingsLayer FixedDays = new() { RetentionStrategy = Bullseye.Control.Domain.Settings.RetentionStrategy.Days };

    [Fact]
    public void Under_fixed_days_the_built_in_defaults_keep_event_footage_by_its_share_too()
    {
        Assert.Equal(EventFootageMode.Share, PolicyOf(FixedDays, long.MaxValue).Global.EventMode);
        Assert.Equal(EventFootageMode.Off, PolicyOf(FixedDays with { RetentionEventMode = RetentionEventMode.Off }, long.MaxValue).Global.EventMode);
    }

    [Fact]
    public void Under_fixed_days_with_room_the_defaults_take_only_what_is_past_the_days()
    {
        RetentionSnapshot snapshot = FixedDaysRecorded();

        RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(FixedDays, Footage.Stored(snapshot)));

        Assert.NotEmpty(plan.Deletions);
        Assert.All(plan.Deletions, deletion => Assert.True(Footage.AgeDays(snapshot.Segments.First(s => s.Id == deletion.Segment)) >= 30));
        Assert.All(Footage.Left(snapshot, plan), segment => Assert.True(Footage.AgeDays(segment) < 30));
    }

    [Fact]
    public void Under_fixed_days_and_pressure_the_defaults_protect_events_within_the_days_and_continuous_footage_gives_way()
    {
        // Fixed 30 days, a disk that holds 25 of them; a clip locked on the yard 27 days ago; the segment being written in the snapshot.
        RecordedSegment[] yardLocked = [.. Stream(FixedDaysRecorded(), "yard", StreamRole.Main).Where(s => Footage.AgeDays(s) is > 27 and < 27.3)];
        RetentionSnapshot snapshot = FixedDaysRecorded([.. yardLocked.Select(Footage.LockOn)], writing: true);
        long within30 = snapshot.Segments.Where(s => Footage.AgeDays(s) < 30).Sum(s => s.SizeBytes);
        long holds25 = within30 * 25 / 30;
        var withEvents = snapshot.Segments.Where(s => snapshot.Events.Any(e => e.CameraId == s.Id.CameraId && e.StartUtc >= s.Id.StartUtc && e.StartUtc < s.Id.StartUtc + s.Duration)).Select(s => s.Id).ToHashSet();

        RetentionPlan defaults = Footage.Plan(snapshot, PolicyOf(FixedDays, holds25));
        RetentionPlan off = Footage.Plan(snapshot, PolicyOf(FixedDays with { RetentionEventMode = RetentionEventMode.Off }, holds25));
        List<RecordedSegment> left = Footage.Left(snapshot, defaults);

        // Both keep to the limit, and nothing outlives the days.
        Assert.True(Footage.Kept(snapshot, defaults) <= holds25);
        Assert.True(Footage.Kept(snapshot, off) <= holds25);
        Assert.All(left, segment => Assert.True(Footage.AgeDays(segment) < 30));

        // Events outlive the continuous footage around them: the oldest kept event is older than the oldest kept continuous footage.
        double oldestContinuous = left.Where(s => !withEvents.Contains(s.Id)).Max(Footage.AgeDays);
        double oldestEvent = left.Where(s => withEvents.Contains(s.Id)).Max(Footage.AgeDays);
        Assert.True(oldestEvent > oldestContinuous + 1, $"oldest event {oldestEvent:F1} d, oldest continuous {oldestContinuous:F1} d");

        // Within the share: continuous footage gives way, so the defaults keep more event bytes and fewer continuous bytes than off.
        long Bytes(List<RecordedSegment> kept, bool events) => kept.Where(s => withEvents.Contains(s.Id) == events).Sum(s => s.SizeBytes);
        List<RecordedSegment> leftOff = Footage.Left(snapshot, off);
        Assert.True(Bytes(left, events: true) > Bytes(leftOff, events: true));
        Assert.True(Bytes(left, events: false) < Bytes(leftOff, events: false));
        // What only the share keeps, the events older than all kept continuous footage: some, and at most the share of the space.
        long protectedOnly = left.Where(s => withEvents.Contains(s.Id) && Footage.AgeDays(s) > oldestContinuous).Sum(s => s.SizeBytes);
        long share = holds25 * RetentionLimits.DefaultEventSpacePercent / 100;
        Assert.True(protectedOnly > 0, "the share keeps events past the continuous footage");
        Assert.True(protectedOnly <= share, $"kept by the share alone: {protectedOnly}, the share {share}");

        // Continuous footage goes oldest first in each stream: every continuous segment taken is older than every one kept.
        HashSet<SegmentId> gone = Gone(defaults);
        // A lock holds the camera's time, so both of the yard's streams over the clip.
        var locked = snapshot.Segments.Where(s => s.Id.CameraId == "yard" && yardLocked.Any(l => l.Id.StartUtc == s.Id.StartUtc)).Select(s => s.Id).ToHashSet();
        foreach (string camera in CameraIds)
        {
            foreach (StreamRole stream in new[] { StreamRole.Main, StreamRole.Sub })
            {
                List<RecordedSegment> continuous = [.. Stream(snapshot, camera, stream).Where(s => !withEvents.Contains(s.Id) && !locked.Contains(s.Id) && Footage.AgeDays(s) >= 0)];
                double youngestTaken = continuous.Where(s => gone.Contains(s.Id)).Min(Footage.AgeDays);
                double oldestKept = continuous.Where(s => !gone.Contains(s.Id)).Max(Footage.AgeDays);
                Assert.True(oldestKept < youngestTaken, $"{camera} {stream}: kept {oldestKept:F2} d, taken {youngestTaken:F2} d");
            }
        }

        // The locked clip, the sub stream's newest hour and the segment being written stay.
        Assert.NotEmpty(yardLocked);
        Assert.DoesNotContain(locked, gone.Contains);
        Assert.DoesNotContain(snapshot.Segments.Where(s => s.Id.Stream == StreamRole.Sub && Footage.AgeDays(s) < RetentionPlanner.SubMinimum.TotalDays), segment => gone.Contains(segment.Id));
        Assert.DoesNotContain(Writing(TimeSpan.FromHours(1), 1_000), segment => gone.Contains(segment.Id));
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void Switching_deletes_nothing_while_the_footage_fits_at_or_below_the_limit(string layer)
    {
        RetentionSnapshot snapshot = Recorded();
        long stored = Footage.Stored(snapshot);

        foreach (long limit in new[] { stored, stored + 1, stored + (stored / 2) })
        {
            RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(LayerOf(layer), limit));
            Assert.Empty(plan.Deletions);
            Assert.DoesNotContain(plan.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid);
        }
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void Under_pressure_locked_clips_on_either_camera_and_the_newest_hour_of_the_sub_stream_are_never_taken(string layer)
    {
        RetentionSnapshot plain = Recorded();
        RecordedSegment[] gateLocked = [.. Stream(plain, "gate", StreamRole.Main).Take(12)];
        RecordedSegment[] yardLocked = [.. Stream(plain, "yard", StreamRole.Sub).Skip(3).Take(6)];
        RetentionSnapshot snapshot = Recorded(locked: [.. gateLocked.Concat(yardLocked).Select(Footage.LockOn)]);

        RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(LayerOf(layer), Footage.Stored(snapshot) / 2));

        HashSet<SegmentId> gone = Gone(plan);
        Assert.Contains(gone, id => id.CameraId == "yard");
        Assert.DoesNotContain(gateLocked.Concat(yardLocked), segment => gone.Contains(segment.Id));
        Assert.DoesNotContain(
            snapshot.Segments.Where(s => s.Id.Stream == StreamRole.Sub && Footage.AgeDays(s) < RetentionPlanner.SubMinimum.TotalDays),
            segment => gone.Contains(segment.Id));
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void A_camera_held_back_by_an_unreadable_event_row_loses_nothing(string layer)
    {
        RecordedSegment oldestYard = Recorded().Segments.Where(s => s.Id.CameraId == "yard").MinBy(s => s.Id.StartUtc);
        var unreadable = new RecordedEvent("yard", oldestYard.Id.StartUtc, oldestYard.Id.StartUtc.AddSeconds(-5), true, Footage.PreRoll, Footage.PostRoll);
        RetentionSnapshot snapshot = Recorded([unreadable]);

        RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(LayerOf(layer), Footage.Stored(snapshot) / 2));

        Assert.NotEmpty(plan.Deletions);
        Assert.DoesNotContain(Gone(plan), id => id.CameraId == "yard");
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void Every_deletion_names_a_segment_of_the_snapshot_and_never_the_one_being_written(string layer)
    {
        RetentionSnapshot snapshot = Recorded(writing: true);
        var ids = snapshot.Segments.Select(s => s.Id).ToHashSet();

        RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(LayerOf(layer), Footage.Stored(snapshot) / 4));

        Assert.Contains(Gone(plan), id => id.CameraId == "gate");
        Assert.Contains(Gone(plan), id => id.CameraId == "yard");
        Assert.All(plan.Deletions, deletion => Assert.Contains(deletion.Segment, ids));
        Assert.DoesNotContain(Writing(Ten, 1_000), segment => Gone(plan).Contains(segment.Id));
        foreach (string camera in CameraIds)
        {
            Assert.DoesNotContain(Stream(snapshot, camera, StreamRole.Main)[^2].Id, Gone(plan));
            Assert.DoesNotContain(Stream(snapshot, camera, StreamRole.Sub)[^2].Id, Gone(plan));
        }
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void A_plan_carried_out_and_planned_again_deletes_nothing_more(string layer)
    {
        RetentionSnapshot snapshot = Recorded();
        RetentionPolicy policy = PolicyOf(LayerOf(layer), Footage.Stored(snapshot) / 2);
        RetentionPlan first = Footage.Plan(snapshot, policy);

        RetentionPlan again = Footage.Plan(Footage.Snapshot(Footage.Left(snapshot, first), snapshot.Events, snapshot.Locked), policy);

        Assert.NotEmpty(first.Deletions);
        Assert.Empty(again.Deletions);
    }

    [Fact]
    public void Under_pressure_the_new_defaults_take_continuous_footage_before_the_event_footage_within_its_share()
    {
        RetentionSnapshot snapshot = Recorded();
        long limit = Footage.Stored(snapshot) / 2;

        RetentionPlan before = Footage.Plan(snapshot, PolicyOf(OldStandard, limit));
        RetentionPlan after = Footage.Plan(snapshot, PolicyOf(SettingsLayer.Empty, limit));

        // Both keep to the limit. The old Standard takes the oldest footage, events and all; the new defaults keep more event footage.
        var withEvents = snapshot.Segments.Where(s => snapshot.Events.Any(e => e.CameraId == s.Id.CameraId && e.StartUtc >= s.Id.StartUtc && e.StartUtc < s.Id.StartUtc + s.Duration)).Select(s => s.Id).ToHashSet();
        long EventBytesKept(RetentionPlan plan) => snapshot.Segments.Where(s => withEvents.Contains(s.Id) && !Gone(plan).Contains(s.Id)).Sum(s => s.SizeBytes);
        Assert.True(Footage.Kept(snapshot, before) <= limit);
        Assert.True(Footage.Kept(snapshot, after) <= limit);
        Assert.Contains(before.Deletions, deletion => withEvents.Contains(deletion.Segment));
        Assert.True(EventBytesKept(after) > EventBytesKept(before), $"event bytes kept: {EventBytesKept(after)} against {EventBytesKept(before)}");
    }

    [Fact]
    public void Under_pressure_with_sparse_events_the_new_defaults_never_take_event_footage_within_its_share()
    {
        // Events in one segment of 24 on both cameras, well within the share of what is left at half the space.
        RetentionSnapshot snapshot = Recorded(gateEvery: 24, yardEvery: 24);
        var withEvents = snapshot.Segments.Where(s => snapshot.Events.Any(e => e.CameraId == s.Id.CameraId && e.StartUtc >= s.Id.StartUtc && e.StartUtc < s.Id.StartUtc + s.Duration)).Select(s => s.Id).ToHashSet();

        RetentionPlan before = Footage.Plan(snapshot, PolicyOf(OldStandard, Footage.Stored(snapshot) / 2));
        RetentionPlan after = Footage.Plan(snapshot, PolicyOf(SettingsLayer.Empty, Footage.Stored(snapshot) / 2));

        Assert.Contains(before.Deletions, deletion => withEvents.Contains(deletion.Segment));
        Assert.NotEmpty(after.Deletions);
        Assert.DoesNotContain(after.Deletions, deletion => withEvents.Contains(deletion.Segment));
    }

    [Fact]
    public void An_event_still_in_progress_within_its_share_is_never_taken_under_the_new_defaults()
    {
        RecordedEvent open = InProgress("yard", TimeSpan.FromHours(3));
        RetentionSnapshot snapshot = Recorded([open]);

        RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(SettingsLayer.Empty, Footage.Stored(snapshot) / 2));

        Assert.Contains(Gone(plan), id => id.CameraId == "yard");
        Assert.Equal(0, OpenEventBytes(snapshot, open, Gone(plan)));
    }

    [Fact]
    public void At_a_tight_limit_the_new_defaults_take_no_more_of_an_event_in_progress_than_the_old_standard()
    {
        RecordedEvent open = InProgress("yard", TimeSpan.FromHours(9));
        RetentionSnapshot snapshot = Recorded([open]);
        long tight = Footage.Stored(snapshot) / 10;

        long takenBefore = OpenEventBytes(snapshot, open, Gone(Footage.Plan(snapshot, PolicyOf(OldStandard, tight))));
        long takenAfter = OpenEventBytes(snapshot, open, Gone(Footage.Plan(snapshot, PolicyOf(SettingsLayer.Empty, tight))));

        // An event in progress covers the camera's newest footage, which both keep longest; past its share it goes as regular
        // footage, oldest first, so the new defaults can only match the old Standard here, never take more.
        Assert.True(takenBefore > 0, "the old Standard takes part of it");
        Assert.True(takenAfter <= takenBefore, $"taken: {takenAfter} against {takenBefore}");
    }
}
