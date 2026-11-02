using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The planner sorts and searches; it must never compare every segment with every event or with every
/// other segment. The full system (64 cameras, two streams, 30 days of one-minute segments) is about
/// 5.5 million segments, so quadratic work would not finish.
/// </summary>
public class PlannerScaleTests
{
    [Fact]
    public void Planning_four_hundred_thousand_segments_under_pressure_with_many_events_and_locks_takes_seconds_not_minutes()
    {
        const int Cameras = 16;
        const int Days = 9;
        var segments = new List<RecordedSegment>();
        var events = new List<RecordedEvent>();
        var locked = new List<LockedRange>();
        var random = new Random(1);
        for (int c = 0; c < Cameras; c++)
        {
            string camera = $"camera-{c:00}";
            segments.AddRange(Footage.Recording(camera, StreamRole.Main, Days, Footage.Minute, 4_000_000 + (c * 100_000)));
            segments.AddRange(Footage.Recording(camera, StreamRole.Sub, Days, Footage.Minute, 400_000));

            // 2,000 events per camera, many overlapping each other, and a few long ones still in progress.
            for (int i = 0; i < 2000; i++)
            {
                DateTimeOffset start = Footage.Now.AddDays(-Days * random.NextDouble());
                DateTimeOffset? end = i % 500 == 0 ? null : start.AddSeconds(random.Next(1, 600));
                events.Add(new RecordedEvent(camera, start, end, i % 3 != 0, Footage.PreRoll, Footage.PostRoll));
            }

            for (int i = 0; i < 50; i++)
            {
                DateTimeOffset start = Footage.Now.AddDays(-Days * random.NextDouble());
                locked.Add(new LockedRange(camera, start, start.AddMinutes(random.Next(1, 30))));
            }
        }

        RetentionSnapshot snapshot = Footage.Snapshot(segments, events, locked);
        long total = segments.Sum(s => s.SizeBytes);
        RetentionPolicy policy = Footage.Policy(Footage.KeepingEvents(Footage.TieredCamera with { TotalDays = 8, HighQualityDays = 4 }), total / 10);
        Assert.True(segments.Count > 400_000);

        var watch = Stopwatch.StartNew();
        RetentionPlan plan = RetentionPlanner.Plan(snapshot, policy, Footage.Now);
        watch.Stop();

        // The plan did the whole job: expiry, pressure through all regular footage and into event footage.
        Assert.All(plan.Alerts, alert => Assert.Equal(RetentionAlertKind.EventTargetNotMet, alert.Kind));
        Assert.Contains(plan.Deletions, d => d.Reason == DeletionReason.Expired);
        Assert.Contains(plan.Deletions, d => d is { Reason: DeletionReason.SpacePressure, Class: FootageClass.Regular });
        Assert.Contains(plan.Deletions, d => d is { Reason: DeletionReason.SpacePressure, Class: FootageClass.Event });
        Assert.True(plan.Summary.BytesAfter <= total / 10);
        Assert.True(plan.Deletions.Count > 300_000);

        // About a second on a developer machine. The bound is generous for a loaded CI runner; quadratic work would take hours.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Planning took {watch.Elapsed}.");
    }
}
