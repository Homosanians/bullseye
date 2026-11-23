using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Health;
using Bullseye.Control.Domain.Settings;
using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Control;

/// <summary>A camera's last day as spans, its availability, its drops and the minutes it lost.</summary>
public class HealthSpansTests
{
    private static readonly DateTimeOffset From = new(2026, 11, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = From.AddHours(24);

    private static DateTimeOffset At(double hours) => From.AddHours(hours);

    private static (StreamRole Role, IReadOnlyList<(DateTimeOffset, DateTimeOffset)> Ranges) Covered(StreamRole role, params (double From, double To)[] hours) =>
        (role, [.. hours.Select(range => (At(range.From), At(range.To)))]);

    private static BoxEvent Event(string kind, double from, double? to, EventSeverity severity = EventSeverity.Error, int? count = null, long? lostSeconds = null)
    {
        var data = new Dictionary<string, string>(StringComparer.Ordinal);
        if (count is { } c)
        {
            data[HealthData.Count] = c.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (lostSeconds is { } lost)
        {
            data[HealthData.LostSeconds] = lost.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new BoxEvent("e" + kind + from, EventSources.System, kind, "gate", severity, At(from), to is { } end ? At(end) : null, "A problem.", data);
    }

    [Fact]
    public void SubOnlyCoverageIsLowQuality()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Always, RecordedStreams.Both,
            [Covered(StreamRole.Main, (0, 10), (12, 24)), Covered(StreamRole.Sub, (0, 24))], []);

        Assert.Equal(
            [new HealthSpan(At(0), At(10), HealthSpans.Recording), new HealthSpan(At(10), At(12), HealthSpans.LowQuality), new HealthSpan(At(12), At(24), HealthSpans.Recording)],
            summary.Spans);

        // Low quality is still footage: nothing of the day was lost.
        Assert.Equal(100, summary.AvailabilityPercent);
        Assert.Equal(0, summary.MinutesLost);
    }

    [Fact]
    public void NoCoverageIsGap()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Always, RecordedStreams.Both,
            [Covered(StreamRole.Main, (0, 6), (12, 24)), Covered(StreamRole.Sub, (0, 6), (12, 24))], []);

        Assert.Equal(
            [new HealthSpan(At(0), At(6), HealthSpans.Recording), new HealthSpan(At(6), At(12), HealthSpans.Gap), new HealthSpan(At(12), At(24), HealthSpans.Recording)],
            summary.Spans);
        Assert.Equal(75, summary.AvailabilityPercent);
        Assert.Equal(360, summary.MinutesLost);
    }

    [Fact]
    public void ADownEventNamesItsGap()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Always, RecordedStreams.Main,
            [Covered(StreamRole.Main, (0, 6), (12, 24))], [Event(SystemEventKinds.CameraOffline, 6, 12)]);

        Assert.Equal(
            [new HealthSpan(At(0), At(6), HealthSpans.Recording), new HealthSpan(At(6), At(12), HealthSpans.Down), new HealthSpan(At(12), At(24), HealthSpans.Recording)],
            summary.Spans);
    }

    [Fact]
    public void EventsOnlyGapsDoNotCostAvailability()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.EventsOnly, RecordedStreams.Both,
            [Covered(StreamRole.Main, (1, 2)), Covered(StreamRole.Sub, (1, 2))],
            [Event(SystemEventKinds.CameraOffline, 6, 12, lostSeconds: 600)]);

        // The hours between events are no gap; only the time the camera could not have recorded counts.
        Assert.Equal(
            [new HealthSpan(At(0), At(6), HealthSpans.Recording), new HealthSpan(At(6), At(12), HealthSpans.Down), new HealthSpan(At(12), At(24), HealthSpans.Recording)],
            summary.Spans);
        Assert.Equal(75, summary.AvailabilityPercent);
        Assert.Equal(10, summary.MinutesLost);
    }

    [Fact]
    public void EventsOnlyWarningStreamDownCostsNoAvailability()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.EventsOnly, RecordedStreams.Main, [],
            [Event(SystemEventKinds.CameraStreamDown, 6, 12, EventSeverity.Warning)]);

        Assert.Equal(100, summary.AvailabilityPercent);
    }

    [Fact]
    public void AnUnrecordedStreamDownIsNotDown()
    {
        // The sub stream feeds detection only and is down; the recorded main stream records all day.
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Always, RecordedStreams.Main,
            [Covered(StreamRole.Main, (0, 24))], [Event(SystemEventKinds.CameraStreamDown, 6, 12, EventSeverity.Warning)]);

        Assert.Equal([new HealthSpan(At(0), At(24), HealthSpans.Recording)], summary.Spans);
        Assert.Equal(100, summary.AvailabilityPercent);
    }

    [Fact]
    public void ManyRangesAreWalkedNotSearched()
    {
        // A month of a main stream that stalls every few seconds: one walk, not a search of every range at every cut.
        const int count = 100_000;
        var ranges = new List<(DateTimeOffset, DateTimeOffset)>(count);
        for (int i = 0; i < count; i++)
        {
            DateTimeOffset start = From.AddSeconds(i * 10);
            ranges.Add((start, start.AddSeconds(9)));
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        CameraHealthSummary summary = HealthSpans.Build(From, From.AddSeconds(count * 10), RecordingMode.Always, RecordedStreams.Main,
            [(StreamRole.Main, ranges)], []);
        watch.Stop();

        Assert.Equal(2 * count, summary.Spans.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}.");
    }

    [Fact]
    public void NeverHasNoAvailability()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Never, RecordedStreams.Both, [], []);

        Assert.Null(summary.AvailabilityPercent);
        Assert.Empty(summary.Spans);
        Assert.Equal((0, 0), (summary.Drops, summary.MinutesLost));
    }

    [Fact]
    public void DropsSumCounts()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Always, RecordedStreams.Main,
            [Covered(StreamRole.Main, (0, 24))],
            [Event(SystemEventKinds.CameraStreamFlapping, 2, 3, EventSeverity.Warning, count: 3), Event(SystemEventKinds.CameraOffline, 5, 5.5, count: 1)]);

        Assert.Equal(4, summary.Drops);
        Assert.Contains(new HealthSpan(At(2), At(3), HealthSpans.Flapping), summary.Spans);
    }

    [Fact]
    public void ClippedToCameraCreation()
    {
        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.Always, RecordedStreams.Main,
            [Covered(StreamRole.Main, (12, 24))], [], createdUtc: At(12));

        // Added at noon: the morning is not a gap, and the camera recorded all the time it existed.
        Assert.Equal([new HealthSpan(At(12), At(24), HealthSpans.Recording)], summary.Spans);
        Assert.Equal(100, summary.AvailabilityPercent);
        Assert.Equal(0, summary.MinutesLost);
    }

    [Fact]
    public void FootageRemovedByRetentionIsNoGap()
    {
        // Thirty days asked, ten kept: the twenty before were recorded and removed.
        DateTimeOffset to = From.AddDays(30);
        DateTimeOffset kept = to.AddDays(-10);
        CameraHealthSummary summary = HealthSpans.Build(From, to, RecordingMode.Always, RecordedStreams.Main,
            [(StreamRole.Main, [(kept, to)])], [], keptSince: new Dictionary<StreamRole, DateTimeOffset> { [StreamRole.Main] = kept });

        Assert.Equal([new HealthSpan(kept, to, HealthSpans.Recording)], summary.Spans);
        Assert.Equal(100, summary.AvailabilityPercent);
        Assert.Equal(0, summary.MinutesLost);
    }

    [Fact]
    public void MainKeptShorterThanSubIsNotLowQuality()
    {
        // Tiered retention: main kept 3 days, sub 10.
        DateTimeOffset to = From.AddDays(10);
        DateTimeOffset mainKept = to.AddDays(-3);
        CameraHealthSummary summary = HealthSpans.Build(From, to, RecordingMode.Always, RecordedStreams.Both,
            [(StreamRole.Main, [(mainKept, to)]), (StreamRole.Sub, [(From, to)])], [],
            keptSince: new Dictionary<StreamRole, DateTimeOffset> { [StreamRole.Main] = mainKept, [StreamRole.Sub] = From });

        Assert.Equal([new HealthSpan(From, to, HealthSpans.Recording)], summary.Spans);
    }

    [Fact]
    public void AnOpenProblemThatClearedEndsWhereItCleared()
    {
        BoxEvent cleared = Event(SystemEventKinds.CameraOffline, 6, null) is var open
            ? open with { Data = new Dictionary<string, string>(open.Data) { [HealthData.ClearedAt] = At(7).ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture) } }
            : throw new InvalidOperationException();

        CameraHealthSummary summary = HealthSpans.Build(From, To, RecordingMode.EventsOnly, RecordedStreams.Main, [], [cleared]);

        Assert.Contains(new HealthSpan(At(6), At(7), HealthSpans.Down), summary.Spans);
    }

    [Fact]
    public void TheTailBeingWrittenReachesNow()
    {
        IReadOnlyList<(DateTimeOffset, DateTimeOffset)> ranges = [(At(0), At(10)), (At(12), To.AddSeconds(-10))];

        Assert.Equal([(At(0), At(10)), (At(12), To)], HealthSpans.ReachNow(ranges, To, TimeSpan.FromSeconds(15)));
        Assert.Equal(ranges, HealthSpans.ReachNow(ranges, To.AddMinutes(1), TimeSpan.FromSeconds(15)));
    }
}
