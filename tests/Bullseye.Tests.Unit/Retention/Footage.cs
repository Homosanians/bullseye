using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>Builders shared by the retention tests: one-minute segments, events, locks and a policy to vary.</summary>
internal static class Footage
{
    public static readonly DateTimeOffset Now = new(2026, 10, 12, 12, 0, 0, TimeSpan.Zero);
    public static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan PreRoll = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan PostRoll = TimeSpan.FromSeconds(10);

    /// <summary>The built-in defaults: 30 days for everything, the high/low feature off.</summary>
    public static readonly CameraRetention Camera = new()
    {
        TotalDays = 30,
        Tiered = false,
        HighQualityDays = 14,
    };

    /// <summary>Event footage kept in both streams for <paramref name="days"/>, the camera's total days when not given (the event footage days mode).</summary>
    public static CameraRetention KeepingEvents(CameraRetention camera, double? days = null) =>
        camera with { EventMode = EventFootageMode.Days, EventHighQualityDays = days ?? camera.TotalDays, EventLowQualityDays = days ?? camera.TotalDays };

    /// <summary>30 days of sub, 14 days of main.</summary>
    public static readonly CameraRetention TieredCamera = Camera with { Tiered = true };

    /// <summary>A policy with so much room that space never matters, unless a limit is given.</summary>
    public static RetentionPolicy Policy(
        CameraRetention? global = null,
        long limit = long.MaxValue,
        params (string Camera, CameraRetention Settings)[] cameras) =>
        new()
        {
            Global = global ?? Camera,
            Cameras = cameras.ToDictionary(c => c.Camera, c => c.Settings, StringComparer.Ordinal),
            SpaceLimitBytes = limit,
        };

    public static RecordedSegment Segment(string camera, StreamRole stream, DateTimeOffset start, long size = 100) =>
        new(new SegmentId(camera, stream, start), Minute, size);

    /// <summary>A one-minute segment that ended <paramref name="age"/> before <see cref="Now"/>.</summary>
    public static RecordedSegment Aged(string camera, StreamRole stream, TimeSpan age, long size = 100) =>
        Segment(camera, stream, Now - age - Minute, size);

    public static RecordedSegment AgedDays(string camera, StreamRole stream, double days, long size = 100) =>
        Aged(camera, stream, TimeSpan.FromDays(days), size);

    /// <summary>
    /// Unbroken footage of one stream at a constant bitrate: segments of <paramref name="length"/> back to back,
    /// the newest ending at <see cref="Now"/>, the oldest ending just under <paramref name="days"/> days ago.
    /// </summary>
    public static IEnumerable<RecordedSegment> Recording(string camera, StreamRole stream, double days, TimeSpan length, long size)
    {
        int count = (int)(TimeSpan.FromDays(days) / length);
        for (int i = 0; i < count; i++)
        {
            yield return new RecordedSegment(new SegmentId(camera, stream, Now - (length * (i + 1))), length, size);
        }
    }

    /// <summary>The age in days, counted from its end, of a segment.</summary>
    public static double AgeDays(RecordedSegment segment) => (Now - (segment.Id.StartUtc + segment.Duration)).TotalDays;

    /// <summary>The segments an executor leaves behind after carrying <paramref name="plan"/> out.</summary>
    public static List<RecordedSegment> Left(RetentionSnapshot snapshot, RetentionPlan plan)
    {
        var gone = plan.Deletions.Select(d => d.Segment).ToHashSet();
        return [.. snapshot.Segments.Where(s => !gone.Contains(s.Id))];
    }

    /// <summary>An ended ten-second event in the middle of <paramref name="segment"/>, on its camera.</summary>
    public static RecordedEvent EventInside(RecordedSegment segment, bool counted = true) =>
        new(segment.Id.CameraId, segment.Id.StartUtc.AddSeconds(20), segment.Id.StartUtc.AddSeconds(30), counted, PreRoll, PostRoll);

    /// <summary>A one-second lock inside the time <paramref name="segment"/> covers, on its camera.</summary>
    public static LockedRange LockOn(RecordedSegment segment) =>
        new(segment.Id.CameraId, segment.Id.StartUtc.AddSeconds(1), segment.Id.StartUtc.AddSeconds(2));

    public static RetentionSnapshot Snapshot(
        IEnumerable<RecordedSegment> segments,
        IEnumerable<RecordedEvent>? events = null,
        IEnumerable<LockedRange>? locked = null,
        long? filesystem = null) =>
        new()
        {
            Segments = [.. segments],
            Events = [.. events ?? []],
            Locked = [.. locked ?? []],
            FilesystemCapacityBytes = filesystem,
        };

    public static RetentionPlan Plan(RetentionSnapshot? snapshot, RetentionPolicy? policy = null, DateTimeOffset? now = null) =>
        RetentionPlanner.Plan(snapshot, policy ?? Policy(), now ?? Now);

    public static long Kept(RetentionSnapshot snapshot, RetentionPlan plan) =>
        Stored(snapshot) - plan.Deletions.Sum(d => d.Bytes);

    /// <summary>The bytes a snapshot holds: rows that share an id are one segment, counted once at the largest size given.</summary>
    public static long Stored(RetentionSnapshot snapshot) =>
        snapshot.Segments.GroupBy(s => s.Id).Sum(g => g.Max(s => Math.Max(0, s.SizeBytes)));

    public static void AssertSamePlan(RetentionPlan expected, RetentionPlan actual)
    {
        Assert.Equal(expected.Deletions, actual.Deletions);
        Assert.Equal(expected.Alerts, actual.Alerts);
        Assert.Equal(expected.Summary.BytesBefore, actual.Summary.BytesBefore);
        Assert.Equal(expected.Summary.BytesAfter, actual.Summary.BytesAfter);
        Assert.Equal(expected.Summary.CutoffAgeDays, actual.Summary.CutoffAgeDays);
        Assert.Equal(expected.Summary.EventCutoffAgeDays, actual.Summary.EventCutoffAgeDays);
        Assert.Equal(expected.Summary.Cameras, actual.Summary.Cameras);
        Assert.Equal(expected.Summary.InvalidRows, actual.Summary.InvalidRows);
        Assert.Equal(expected.Summary.LimitBytes, actual.Summary.LimitBytes);
    }
}
