using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.Control;

/// <summary>The wakes the camera's own events give, as live sends them and as a replay rebuilds them from the stored events.</summary>
public sealed class CameraWakeScheduleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Long = TimeSpan.FromMinutes(10);
    private static readonly IReadOnlyList<string> ByCameraEvents = [DetectorWake.CameraEvents];

    private static BoxEvent Event(double startSeconds, double? endSeconds, string source = CameraEventSources.ProfileT, string kind = CameraEventKinds.Motion) =>
        new($"e{startSeconds}", source, kind, "gate", EventSeverity.Info, T0.AddSeconds(startSeconds),
            endSeconds is { } end ? T0.AddSeconds(end) : null, "Motion", new Dictionary<string, string>());

    private static double[] Starts(IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes) =>
        [.. wakes.Select(wake => (wake.At - T0).TotalSeconds)];

    [Fact]
    public void An_open_event_wakes_at_its_start_and_every_five_seconds_for_ten()
    {
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes =
            CameraWakeSchedule.Wakes([Event(0, null)], ByCameraEvents, Long, T0, T0.AddSeconds(20));

        Assert.Equal([0, 5, 10, 15], Starts(wakes));
        Assert.All(wakes, wake => Assert.Equal(CameraWakeSchedule.Window, wake.Until - wake.At));
        Assert.Equal(TimeSpan.FromSeconds(5), CameraWakeSchedule.RenewEvery);
        Assert.Equal(TimeSpan.FromSeconds(10), CameraWakeSchedule.Window);
    }

    [Fact]
    public void Renewals_stop_at_the_event_end()
    {
        Assert.Equal([0, 5, 10], Starts(CameraWakeSchedule.Wakes([Event(0, 12)], ByCameraEvents, Long, T0, T0.AddMinutes(1))));

        // A renewal due at the end itself is not sent; the start is, however short the event.
        Assert.Equal([0, 5], Starts(CameraWakeSchedule.Wakes([Event(0, 10)], ByCameraEvents, Long, T0, T0.AddMinutes(1))));
        Assert.Equal([0], Starts(CameraWakeSchedule.Wakes([Event(0, 0)], ByCameraEvents, Long, T0, T0.AddMinutes(1))));
    }

    [Fact]
    public void Renewals_stop_at_events_max_duration()
    {
        // The pinned live numbers: under the default 10 min, 120 wakes, the last at 595 s.
        double[] starts = Starts(CameraWakeSchedule.Wakes([Event(0, null)], ByCameraEvents, Long, T0, T0.AddHours(1)));
        Assert.Equal(120, starts.Length);
        Assert.Equal(595, starts[^1]);

        Assert.Equal([0, 5, 10, 15, 20], Starts(CameraWakeSchedule.Wakes([Event(0, null)], ByCameraEvents, TimeSpan.FromSeconds(22), T0, T0.AddHours(1))));
        Assert.Equal([0, 5, 10, 15], Starts(CameraWakeSchedule.Wakes([Event(0, null)], ByCameraEvents, TimeSpan.FromSeconds(20), T0, T0.AddHours(1))));
    }

    [Fact]
    public void Only_kinds_the_wake_setting_holds_wake()
    {
        BoxEvent[] events =
        [
            Event(0, 1),
            Event(1, 2, CameraEventSources.ProfileM, CameraEventKinds.Person),
            Event(2, 3, CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm),
            Event(3, 4, CameraEventSources.ProfileT, CameraEventKinds.Tamper),
        ];
        double[] For(params string[] wake) => Starts(CameraWakeSchedule.Wakes(events, wake, Long, T0, T0.AddMinutes(1)));

        Assert.Equal([0, 1], For(DetectorWake.CameraEvents));
        Assert.Equal([2], For(DetectorWake.Sound));
        Assert.Equal([0, 1, 2], For(DetectorWake.Motion, DetectorWake.CameraEvents, DetectorWake.Sound));
        Assert.Empty(For(DetectorWake.Motion));
        Assert.Empty(For(DetectorWake.Always));

        Assert.Equal(DetectorWake.CameraEvents, CameraWakeSchedule.WakeFor(CameraEventSources.ProfileM, CameraEventKinds.Person));
        Assert.Equal(DetectorWake.Sound, CameraWakeSchedule.WakeFor(CameraEventSources.ProfileT, CameraEventKinds.AudioAlarm));
        Assert.Null(CameraWakeSchedule.WakeFor(CameraEventSources.ProfileT, CameraEventKinds.Tamper));
    }

    [Fact]
    public void Wakes_before_the_span_but_alive_in_it_are_kept()
    {
        // Span [30, 40): the wake at 25 lasts to 35 and is kept; the one at 20 ends at 30 and is not; none at or after 40.
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes =
            CameraWakeSchedule.Wakes([Event(0, null), Event(50, null)], ByCameraEvents, Long, T0.AddSeconds(30), T0.AddSeconds(40));

        Assert.Equal([25, 30, 35], Starts(wakes));
    }

    [Fact]
    public void A_capped_event_begun_a_cap_and_a_window_before_the_span_still_reaches_it()
    {
        // Cap 600 s: the event's last wake is at 595 s and lasts to 605 s, so one that starts 603 s before the span reaches 2 s into it.
        TimeSpan cap = TimeSpan.FromSeconds(600);
        DateTimeOffset from = T0.AddSeconds(603);
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes =
            CameraWakeSchedule.Wakes([Event(0, null)], ByCameraEvents, cap, from, from.AddSeconds(30));

        (DateTimeOffset At, DateTimeOffset Until) last = Assert.Single(wakes);
        Assert.Equal((595, 605), ((last.At - T0).TotalSeconds, (last.Until - T0).TotalSeconds));
        Assert.True(CameraWakeSchedule.EventsFrom(from, cap) <= T0);
        Assert.Equal(from - cap - CameraWakeSchedule.Window, CameraWakeSchedule.EventsFrom(from, cap));
    }

    [Fact]
    public void Wakes_of_several_events_come_in_time_order()
    {
        IReadOnlyList<(DateTimeOffset At, DateTimeOffset Until)> wakes = CameraWakeSchedule.Wakes(
            [Event(7, 13, CameraEventSources.ProfileM, CameraEventKinds.Person), Event(0, 11)], ByCameraEvents, Long, T0, T0.AddMinutes(1));

        Assert.Equal([0, 5, 7, 10, 12], Starts(wakes));
    }
}
