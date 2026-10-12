using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>Builders shared by the retention tests: one-minute segments, events and a policy to vary.</summary>
internal static class Footage
{
    public static readonly DateTimeOffset Now = new(2026, 10, 12, 12, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>Main 14 days, sub 30 days, person kept 90 days, vehicle and person counted, motion not.</summary>
    public static readonly CameraRetention Camera = new()
    {
        Mode = RecordingMode.Always,
        MainRetention = TimeSpan.FromDays(14),
        SubRetention = TimeSpan.FromDays(30),
        HoldWindow = TimeSpan.FromMinutes(10),
        PreRoll = TimeSpan.FromSeconds(10),
        PostRoll = TimeSpan.FromSeconds(10),
        CountedEvents = new HashSet<string>(["person", "vehicle"], StringComparer.Ordinal),
        EventTypes = new Dictionary<string, EventTypeRetention>(StringComparer.Ordinal)
        {
            ["person"] = new(Retention: TimeSpan.FromDays(90)),
            ["motion"] = new(Retention: TimeSpan.FromDays(365)),
        },
    };

    /// <summary>A policy with so much room that space never matters.</summary>
    public static RetentionPolicy Policy(CameraRetention? global = null, params (string Camera, CameraRetention Settings)[] cameras) =>
        new()
        {
            Global = global ?? Camera,
            Cameras = cameras.ToDictionary(c => c.Camera, c => c.Settings, StringComparer.Ordinal),
            CapacityBytes = 1_000_000_000,
            HighWaterMarkBytes = 1_000_000_000,
        };

    public static RecordedSegment Segment(string camera, StreamRole stream, DateTimeOffset start, long size = 100) =>
        new(new SegmentId(camera, stream, start), Minute, size);

    /// <summary>A one-minute segment that ended <paramref name="age"/> before <see cref="Now"/>.</summary>
    public static RecordedSegment Aged(string camera, StreamRole stream, TimeSpan age, long size = 100) =>
        Segment(camera, stream, Now - age - Minute, size);

    /// <summary>A ten-second event in the middle of <paramref name="segment"/>, on its camera.</summary>
    public static RecordedEvent EventInside(RecordedSegment segment, string type = "person") =>
        new(segment.Id.CameraId, type, segment.Id.StartUtc.AddSeconds(20), segment.Id.StartUtc.AddSeconds(30));

    public static RetentionSnapshot Snapshot(IEnumerable<RecordedSegment> segments, params RecordedEvent[] events) =>
        new([.. segments], events);

    public static RetentionPlan Plan(RetentionSnapshot snapshot, RetentionPolicy? policy = null, DateTimeOffset? now = null) =>
        RetentionPlanner.Plan(snapshot, policy ?? Policy(), now ?? Now);

    /// <summary>The snapshot an executor leaves behind after carrying <paramref name="plan"/> out.</summary>
    public static RetentionSnapshot After(RetentionSnapshot snapshot, RetentionPlan plan)
    {
        var gone = plan.Deletions.Select(d => d.Segment).ToHashSet();
        return snapshot with { Segments = [.. snapshot.Segments.Where(s => !gone.Contains(s.Id))] };
    }
}
