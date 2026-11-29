using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Tests.Unit.Retention;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The built-in defaults read as the Standard preset: everything As space allows, event footage kept past
/// continuous footage within the event share. The policy is built as the server builds it, from the settings through the
/// desired configuration to the media core's retention policy, once for the old Standard (event mode off, stored as such) and
/// once for the new defaults (nothing stored). Switching must delete nothing that still fits, and never what is locked, held or
/// the sub stream's newest hour.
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

    /// <summary>Three days of both streams of both cameras in ten-minute segments, an event in every <paramref name="every"/>th segment.</summary>
    private static RetentionSnapshot Recorded(IEnumerable<RecordedEvent>? extraEvents = null, IEnumerable<LockedRange>? locked = null, int every = 6)
    {
        List<RecordedSegment> segments =
        [
            .. Footage.Recording("gate", StreamRole.Main, 3, Ten, 1_000),
            .. Footage.Recording("gate", StreamRole.Sub, 3, Ten, 200),
            .. Footage.Recording("yard", StreamRole.Main, 3, Ten, 1_000),
            .. Footage.Recording("yard", StreamRole.Sub, 3, Ten, 200),
        ];
        IEnumerable<RecordedEvent> events = segments.Where((_, i) => i % every == 0).Select(segment => Footage.EventInside(segment));
        return Footage.Snapshot(segments, [.. events, .. extraEvents ?? []], locked);
    }

    [Fact]
    public void The_built_in_defaults_keep_event_footage_by_its_share_and_a_stored_off_stays_off()
    {
        Assert.Equal(EventFootageMode.Share, PolicyOf(SettingsLayer.Empty, long.MaxValue).Global.EventMode);
        Assert.Equal(RetentionLimits.DefaultEventSpacePercent, PolicyOf(SettingsLayer.Empty, long.MaxValue).Global.EventSpacePercent);
        Assert.Equal(EventFootageMode.Off, PolicyOf(OldStandard, long.MaxValue).Global.EventMode);
    }

    [Fact]
    public void Switching_from_the_old_standard_to_the_new_defaults_deletes_nothing_while_the_footage_fits()
    {
        RetentionSnapshot snapshot = Recorded();
        long fits = Footage.Stored(snapshot);

        RetentionPlan before = Footage.Plan(snapshot, PolicyOf(OldStandard, fits));
        RetentionPlan after = Footage.Plan(snapshot, PolicyOf(SettingsLayer.Empty, fits));

        Assert.Empty(before.Deletions);
        Assert.Empty(after.Deletions);
        Assert.DoesNotContain(after.Alerts, alert => alert.Kind == RetentionAlertKind.PolicyInvalid);
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void Under_pressure_locked_and_held_footage_and_the_newest_hour_of_the_sub_stream_are_never_taken(string layer)
    {
        RetentionSnapshot plain = Recorded();
        List<RecordedSegment> gateMain = [.. plain.Segments.Where(s => s.Id.CameraId == "gate" && s.Id.Stream == StreamRole.Main).OrderBy(s => s.Id.StartUtc)];
        RecordedSegment oldestYard = plain.Segments.Where(s => s.Id.CameraId == "yard").MinBy(s => s.Id.StartUtc);

        // The oldest main footage of the gate is locked; a counted event row with no end holds the yard back.
        LockedRange[] locks = [.. gateMain.Take(12).Select(Footage.LockOn)];
        var broken = new RecordedEvent("yard", oldestYard.Id.StartUtc, oldestYard.Id.StartUtc.AddSeconds(-5), true, Footage.PreRoll, Footage.PostRoll);
        RetentionSnapshot snapshot = Recorded([broken], locks);
        RetentionPlan plan = Footage.Plan(snapshot, PolicyOf(LayerOf(layer), Footage.Stored(snapshot) / 2));

        Assert.NotEmpty(plan.Deletions);
        var ids = snapshot.Segments.Select(s => s.Id).ToHashSet();
        Assert.All(plan.Deletions, deletion => Assert.Contains(deletion.Segment, ids));
        var gone = plan.Deletions.Select(d => d.Segment).ToHashSet();
        Assert.DoesNotContain(gateMain.Take(12), segment => gone.Contains(segment.Id));
        Assert.DoesNotContain(gone, id => id.CameraId == "yard");
        Assert.DoesNotContain(
            snapshot.Segments.Where(s => s.Id.CameraId == "gate" && s.Id.Stream == StreamRole.Sub && Footage.AgeDays(s) < RetentionPlanner.SubMinimum.TotalDays),
            segment => gone.Contains(segment.Id));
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
        // Events in one segment of 24, well within the share of what is left at half the space.
        RetentionSnapshot snapshot = Recorded(every: 24);
        long limit = Footage.Stored(snapshot) / 2;

        RetentionPlan before = Footage.Plan(snapshot, PolicyOf(OldStandard, limit));
        RetentionPlan after = Footage.Plan(snapshot, PolicyOf(SettingsLayer.Empty, limit));

        // The old Standard takes the oldest footage, events and all; the new defaults take continuous footage and keep the events.
        var withEvents = snapshot.Segments.Where(s => snapshot.Events.Any(e => e.CameraId == s.Id.CameraId && e.StartUtc >= s.Id.StartUtc && e.StartUtc < s.Id.StartUtc + s.Duration)).Select(s => s.Id).ToHashSet();
        Assert.Contains(before.Deletions, deletion => withEvents.Contains(deletion.Segment));
        Assert.DoesNotContain(after.Deletions, deletion => withEvents.Contains(deletion.Segment));
        Assert.Equal(before.Deletions.Sum(d => d.Bytes) > 0, after.Deletions.Sum(d => d.Bytes) > 0);
    }
}
