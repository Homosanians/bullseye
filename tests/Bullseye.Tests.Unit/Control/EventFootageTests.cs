using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

public sealed class EventFootageTests
{
    private const string ProfileT = "onvif_profile_t";
    private const string ServerMotion = "server_motion";

    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    // No rolls, every row kept, footage kept for ever: each test changes only what it is about.
    private static readonly EffectiveSettings Plain = BuiltInDefaults.Settings with
    {
        PreRoll = TimeSpan.Zero,
        PostRoll = TimeSpan.Zero,
        RetentionStrategy = RetentionStrategy.Space,
        RetentionMaxDays = null,
    };

    private static readonly HashSet<string> Stored = new(["gate", "yard"], StringComparer.Ordinal);

    private static EventFootageRow Ended(string? camera, int startMinute, int endMinute, string source = ProfileT, string kind = "motion") =>
        new(camera, source, kind, Now.AddMinutes(startMinute), Now.AddMinutes(endMinute));

    private static EventFootageRow Open(string? camera, int startMinute, string source = ProfileT, string kind = "motion") =>
        new(camera, source, kind, Now.AddMinutes(startMinute), null);

    private static EventFootageRange Range(int startMinute, int endMinute) => new(Now.AddMinutes(startMinute), Now.AddMinutes(endMinute));

    private static EventFootageSet Protect(IEnumerable<EventFootageRow> rows, Func<string, EffectiveSettings>? settingsOf = null, int maxRanges = EventFootage.MaxRanges,
        Func<EventFootageRow, bool>? keeps = null) =>
        EventFootage.Protect(rows, settingsOf ?? (_ => Plain), Stored, Now, maxRanges, keeps);

    private static CameraEventFootage Camera(EventFootageSet set, string cameraId) =>
        Assert.Single(set.Cameras, camera => camera.CameraId == cameraId);

    [Fact]
    public void A_per_camera_override_of_the_counted_list_makes_the_same_kind_count_on_one_camera_and_not_on_another()
    {
        var all = new CountedLists([new(EventSource.OnvifProfileT)], new Dictionary<string, IReadOnlyList<CountedEvent>> { ["yard"] = [new(EventSource.ServerMotion)] });

        EventFootageSet set = Protect(
            [Ended("gate", -30, -20), Ended("yard", -30, -20), Ended("yard", -10, -5, ServerMotion)],
            keeps: row => all.Counts(row.CameraId, row.Source, row.Kind));

        Assert.Equal([Range(-30, -20)], Camera(set, "gate").Ranges);
        Assert.Equal([Range(-10, -5)], Camera(set, "yard").Ranges);
    }

    [Fact]
    public void A_kind_the_counted_list_does_not_name_protects_nothing()
    {
        var onlyPerson = new CountedLists([new(EventSource.OnvifProfileT, "person")], new Dictionary<string, IReadOnlyList<CountedEvent>>());

        EventFootageSet set = Protect([Ended("gate", -30, -20, kind: "motion"), Ended("gate", -10, -5, kind: "person")],
            keeps: row => onlyPerson.Counts(row.CameraId, row.Source, row.Kind));

        Assert.Equal([Range(-10, -5)], Camera(set, "gate").Ranges);
    }

    [Fact]
    public void Each_camera_widens_its_events_by_its_own_pre_roll_and_post_roll()
    {
        EffectiveSettings wide = Plain with { PreRoll = TimeSpan.FromMinutes(2), PostRoll = TimeSpan.FromMinutes(3) };

        EventFootageSet set = Protect([Ended("gate", -30, -20), Ended("yard", -30, -20)], camera => camera == "yard" ? wide : Plain);

        Assert.Equal([Range(-30, -20)], Camera(set, "gate").Ranges);
        Assert.Equal([Range(-32, -17)], Camera(set, "yard").Ranges);
    }

    [Fact]
    public void An_open_event_protects_from_its_start_less_the_pre_roll_with_no_end()
    {
        EffectiveSettings rolled = Plain with { PreRoll = TimeSpan.FromMinutes(1) };

        EventFootageSet set = Protect([Open("gate", -10), Open("gate", -5)], _ => rolled);

        CameraEventFootage gate = Camera(set, "gate");
        Assert.Empty(gate.Ranges);
        Assert.Equal(Now.AddMinutes(-11), gate.OpenFrom);
    }

    [Fact]
    public void An_open_event_swallows_the_ranges_that_end_at_or_after_its_start_and_reaches_back_to_one_it_straddles()
    {
        EventFootageSet set = Protect(
        [
            Ended("gate", -60, -50),
            Ended("gate", -40, -30),
            Ended("gate", -5, 0),
            Open("gate", -35),
            Ended("yard", -40, -30),
            Ended("yard", -20, -10),
            Open("yard", -10),
        ]);

        CameraEventFootage gate = Camera(set, "gate");
        Assert.Equal([Range(-60, -50)], gate.Ranges);
        Assert.Equal(Now.AddMinutes(-40), gate.OpenFrom);

        CameraEventFootage yard = Camera(set, "yard");
        Assert.Equal([Range(-40, -30)], yard.Ranges);
        Assert.Equal(Now.AddMinutes(-20), yard.OpenFrom);
    }

    [Fact]
    public void A_system_event_never_protects_footage_even_when_every_source_counts()
    {
        EventFootageSet set = Protect(
        [
            Ended("gate", -30, -20, EventSources.System, SystemEventKinds.CameraOffline),
            Open("gate", -10, EventSources.System, SystemEventKinds.StorageProblem),
        ]);

        Assert.Empty(set.Cameras);
    }

    [Fact]
    public void An_event_without_a_camera_or_of_a_camera_not_stored_is_left_out()
    {
        EventFootageSet set = Protect([Ended(null, -30, -20), Open(null, -5), Ended("porch", -30, -20), Open("porch", -5)]);

        Assert.Empty(set.Cameras);
    }

    [Fact]
    public void Overlapping_and_touching_ranges_merge_and_ranges_a_millisecond_apart_do_not()
    {
        DateTimeOffset end = Now.AddMinutes(-20);
        EventFootageSet set = Protect(
        [
            Ended("gate", -60, -50),
            Ended("gate", -55, -45),
            Ended("gate", -45, -40),
            new("gate", ProfileT, "motion", Now.AddMinutes(-30), end),
            new("gate", ProfileT, "motion", end.AddMilliseconds(1), Now.AddMinutes(-10)),
        ]);

        Assert.Equal(
            [Range(-60, -40), Range(-30, -20), new EventFootageRange(end.AddMilliseconds(1), Now.AddMinutes(-10))],
            Camera(set, "gate").Ranges);
    }

    [Fact]
    public void Ranges_of_different_cameras_never_merge_and_cameras_come_in_ordinal_order()
    {
        EventFootageSet set = Protect([Ended("yard", -30, -20), Ended("gate", -25, -15)]);

        Assert.Equal(["gate", "yard"], set.Cameras.Select(camera => camera.CameraId));
        Assert.Equal([Range(-25, -15)], Camera(set, "gate").Ranges);
        Assert.Equal([Range(-30, -20)], Camera(set, "yard").Ranges);
    }

    [Fact]
    public void Under_the_days_strategy_the_window_is_the_larger_of_the_total_and_the_event_days_plus_a_day()
    {
        EffectiveSettings days = Plain with
        {
            RetentionStrategy = RetentionStrategy.Days,
            RetentionTotalDays = 10,
            RetentionEventMode = RetentionEventMode.Days,
            RetentionEventHqDays = 20,
            RetentionEventLqDays = 20,
            PostRoll = TimeSpan.FromMinutes(1),
        };
        DateTimeOffset edge = Now.AddDays(-21);

        EventFootageSet set = Protect(
        [
            new("gate", ProfileT, "motion", edge.AddMinutes(-10), edge.AddMinutes(-1)),
            new("gate", ProfileT, "motion", edge.AddMinutes(-20), edge.AddMinutes(-1).AddTicks(-1)),
            Open("yard", -60 * 24 * 365),
        ],
            _ => days);

        Assert.Equal(TimeSpan.FromDays(20), EventFootage.Horizon(days));
        Assert.Equal(edge.AddMinutes(-1), EventFootage.OldestEnd(days, Now));
        Assert.Equal([new EventFootageRange(edge.AddMinutes(-10), edge)], Camera(set, "gate").Ranges);
        Assert.Equal(Now.AddDays(-365), Camera(set, "yard").OpenFrom);
    }

    [Fact]
    public void Under_the_days_strategy_an_ended_event_on_the_window_edge_is_kept_and_an_older_one_is_not()
    {
        EffectiveSettings days = Plain with { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 30 };
        DateTimeOffset edge = Now.AddDays(-31);

        EventFootageSet set = Protect(
        [
            new("gate", ProfileT, "motion", edge.AddMinutes(-10), edge),
            new("yard", ProfileT, "motion", edge.AddMinutes(-10), edge.AddTicks(-1)),
        ],
            _ => days);

        Assert.Equal(TimeSpan.FromDays(30), EventFootage.Horizon(days));
        Assert.Equal([new EventFootageRange(edge.AddMinutes(-10), edge)], Camera(set, "gate").Ranges);
        Assert.DoesNotContain(set.Cameras, camera => camera.CameraId == "yard");
    }

    [Fact]
    public void Under_the_space_strategy_the_window_is_the_most_days_when_set_and_unbounded_otherwise()
    {
        EffectiveSettings capped = Plain with { RetentionStrategy = RetentionStrategy.Space, RetentionMaxDays = 7 };
        DateTimeOffset old = Now.AddDays(-100);

        EventFootageSet set = Protect(
        [
            new("gate", ProfileT, "motion", old, old.AddMinutes(1)),
            new("yard", ProfileT, "motion", old, old.AddMinutes(1)),
            new("gate", ProfileT, "motion", Now.AddDays(-8), Now.AddDays(-8)),
        ],
            camera => camera == "gate" ? capped : Plain);

        Assert.Equal(TimeSpan.FromDays(7), EventFootage.Horizon(capped));
        Assert.Null(EventFootage.Horizon(Plain));
        Assert.Null(EventFootage.OldestEnd(Plain, Now));
        Assert.Equal([new EventFootageRange(Now.AddDays(-8), Now.AddDays(-8))], Camera(set, "gate").Ranges);
        Assert.Equal([new EventFootageRange(old, old.AddMinutes(1))], Camera(set, "yard").Ranges);
    }

    [Fact]
    public void Over_the_cap_the_smallest_gaps_merge_first_across_cameras_and_the_set_says_so()
    {
        // Gaps: gate 5 and 2 minutes, yard 2 and 9 minutes. Two merges: the two 2-minute gaps, one on each camera.
        EventFootageSet set = Protect(
        [
            Ended("gate", -60, -55),
            Ended("gate", -50, -45),
            Ended("gate", -43, -40),
            Ended("yard", -60, -55),
            Ended("yard", -53, -50),
            Ended("yard", -41, -40),
        ],
            maxRanges: 4);

        Assert.True(set.Coarsened);
        Assert.Equal(4, set.RangeCount);
        Assert.Equal([Range(-60, -55), Range(-50, -40)], Camera(set, "gate").Ranges);
        Assert.Equal([Range(-60, -50), Range(-41, -40)], Camera(set, "yard").Ranges);
    }

    [Fact]
    public void On_a_tie_the_cap_merges_the_earlier_camera_in_ordinal_order_first()
    {
        EventFootageSet set = Protect(
            [Ended("yard", -60, -55), Ended("yard", -53, -50), Ended("gate", -60, -55), Ended("gate", -53, -50)],
            maxRanges: 3);

        Assert.True(set.Coarsened);
        Assert.Equal([Range(-60, -50)], Camera(set, "gate").Ranges);
        Assert.Equal([Range(-60, -55), Range(-53, -50)], Camera(set, "yard").Ranges);
    }

    [Fact]
    public void An_open_event_counts_toward_the_cap_as_the_media_core_counts_it()
    {
        // Two closed ranges and one open start are three ranges: over a cap of two, the closed ones merge.
        EventFootageSet set = Protect([Ended("gate", -60, -55), Ended("gate", -50, -45), Open("yard", -10)], maxRanges: 2);

        Assert.True(set.Coarsened);
        Assert.Equal(2, set.RangeCount);
        Assert.Equal([Range(-60, -45)], Camera(set, "gate").Ranges);
        Assert.NotNull(Camera(set, "yard").OpenFrom);
    }

    [Fact]
    public void Within_the_cap_nothing_is_coarsened()
    {
        EventFootageSet set = Protect([Ended("gate", -60, -55), Ended("gate", -50, -45)], maxRanges: 2);

        Assert.False(set.Coarsened);
        Assert.Equal([Range(-60, -55), Range(-50, -45)], Camera(set, "gate").Ranges);
    }

    [Fact]
    public void The_output_does_not_depend_on_the_order_of_the_rows()
    {
        EventFootageRow[] rows =
        [
            Ended("gate", -60, -50),
            Ended("yard", -45, -40),
            Ended("gate", -55, -30),
            Open("yard", -20),
            Ended("gate", -10, -5),
            Ended("yard", -90, -80),
            Ended("gate", -29, -28),
        ];

        EventFootageSet forward = Protect(rows, maxRanges: 4);
        EventFootageSet backward = Protect(rows.Reverse(), maxRanges: 4);

        Assert.Equal(forward.Coarsened, backward.Coarsened);
        Assert.Equal(forward.Cameras.Count, backward.Cameras.Count);
        foreach ((CameraEventFootage left, CameraEventFootage right) in forward.Cameras.Zip(backward.Cameras))
        {
            Assert.Equal(left.CameraId, right.CameraId);
            Assert.Equal(left.Ranges, right.Ranges);
            Assert.Equal(left.OpenFrom, right.OpenFrom);
        }
    }

    [Fact]
    public void The_settings_of_each_camera_are_resolved_once()
    {
        var resolved = new List<string>();

        Protect(
            [Ended("gate", -60, -50), Ended("gate", -40, -30), Open("gate", -5), Ended("yard", -60, -50)],
            camera =>
            {
                resolved.Add(camera);
                return Plain;
            });

        Assert.Equal(["gate", "yard"], resolved);
    }

    [Fact]
    public void Alert_footage_is_the_part_of_the_event_footage_that_alerts_protect_and_counts_toward_the_ranges()
    {
        EventFootageSet set = Protect(
        [
            Ended("gate", -30, -20) with { Alert = true },
            Ended("gate", -25, -10),
            Ended("gate", -5, -4),
            Open("yard", -3) with { Alert = true },
        ]);

        CameraEventFootage gate = Camera(set, "gate");
        Assert.Equal([Range(-30, -10), Range(-5, -4)], gate.Ranges);
        Assert.Equal([Range(-30, -20)], gate.AlertRanges);
        Assert.Null(gate.AlertOpenFrom);
        Assert.Equal(Now.AddMinutes(-3), Camera(set, "yard").AlertOpenFrom);
        Assert.Equal(5, set.RangeCount);
    }

    [Fact]
    public void Under_the_days_strategy_only_the_days_mode_reaches_past_the_total_days_and_only_by_the_streams_it_keeps()
    {
        EffectiveSettings days = Plain with
        {
            RetentionStrategy = RetentionStrategy.Days,
            RetentionTotalDays = 30,
            RetentionEventMode = RetentionEventMode.Days,
            RetentionEventHqDays = 20,
            RetentionEventLqDays = 90,
        };

        Assert.Equal(TimeSpan.FromDays(90), EventFootage.Horizon(days));
        Assert.Equal(TimeSpan.FromDays(30), EventFootage.Horizon(days with { RetentionEventQuality = RetentionEventQuality.High }));
        Assert.Equal(TimeSpan.FromDays(30), EventFootage.Horizon(days with { RetentionEventMode = RetentionEventMode.Share }));
        Assert.Equal(TimeSpan.FromDays(30), EventFootage.Horizon(days with { RetentionEventMode = RetentionEventMode.Off }));
    }

    [Fact]
    public void The_event_log_keeps_a_counted_events_row_as_long_as_its_mode_can_still_protect_its_footage()
    {
        EffectiveSettings settings = Plain with { RetentionTotalDays = 30, RetentionEventHqDays = 20, RetentionEventLqDays = 90, RetentionMaxDays = 400 };

        Assert.Equal(TimeSpan.Zero, EventFootage.Protection(settings with { RetentionEventMode = RetentionEventMode.Off }));
        Assert.Equal(TimeSpan.FromDays(90), EventFootage.Protection(settings with { RetentionEventMode = RetentionEventMode.Days }));
        Assert.Equal(TimeSpan.FromDays(20), EventFootage.Protection(settings with { RetentionEventMode = RetentionEventMode.Days, RetentionEventQuality = RetentionEventQuality.High }));

        // A share keeps no age of its own: the days under fixed days, the age limit under automatic retention, and without one no
        // longer than the event log days (the built-in defaults: rows follow logs.event_days as before).
        EffectiveSettings share = settings with { RetentionEventMode = RetentionEventMode.Share };
        Assert.Equal(TimeSpan.FromDays(30), EventFootage.Protection(share with { RetentionStrategy = RetentionStrategy.Days }));
        Assert.Equal(TimeSpan.FromDays(400), EventFootage.Protection(share with { RetentionStrategy = RetentionStrategy.Space }));
        Assert.Equal(TimeSpan.Zero, EventFootage.Protection(share with { RetentionStrategy = RetentionStrategy.Space, RetentionMaxDays = null }));
    }

    [Fact]
    public void In_events_only_the_event_log_keeps_a_kept_events_row_as_long_as_its_footage_can_be_there_whatever_the_event_mode()
    {
        // Without its row the footage would be regular footage, which Events only deletes at the hold window.
        EffectiveSettings settings = Plain with { Mode = RecordingMode.EventsOnly, RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 30, RetentionEventHqDays = 20, RetentionEventLqDays = 90, RetentionMaxDays = 400 };

        Assert.Equal(TimeSpan.FromDays(30), EventFootage.Protection(settings with { RetentionEventMode = RetentionEventMode.Off }));
        Assert.Equal(TimeSpan.FromDays(90), EventFootage.Protection(settings with { RetentionEventMode = RetentionEventMode.Days }));
        Assert.Equal(TimeSpan.FromDays(400), EventFootage.Protection(settings with { RetentionStrategy = RetentionStrategy.Space }));
        Assert.Null(EventFootage.Protection(settings with { RetentionStrategy = RetentionStrategy.Space, RetentionMaxDays = null }));
    }

    [Fact]
    public void Under_automatic_retention_a_regular_cap_keeps_a_days_mode_events_row_as_long_as_its_footage_can_be_there()
    {
        // No age limit, event days 7, regular HQ up to 12 h. The core's event cell has no age under automatic retention, so the event's
        // footage lives on; dropping its row at 7 days would make that footage regular, which the 12 h cap would then delete.
        EffectiveSettings settings = Plain with
        {
            RetentionStrategy = RetentionStrategy.Space,
            RetentionMaxDays = null,
            RetentionEventMode = RetentionEventMode.Days,
            RetentionEventHqDays = 7,
            RetentionEventLqDays = 7,
            RetentionCapRegularHq = 12,
        };

        Assert.Null(EventFootage.Protection(settings));
        Assert.Null(EventFootage.Protection(settings with { RetentionCapRegularHq = null, RetentionCapRegularLq = 12 }));
        Assert.Equal(TimeSpan.FromDays(400), EventFootage.Protection(settings with { RetentionMaxDays = 400 }));
        Assert.Equal(DateTimeOffset.MinValue, Bullseye.Control.Host.Events.EventLogPurge.KeptSince(settings, Now, oldestFootage: null));

        // Without a regular cap nothing ages that footage, so the row keeps its event days, as before.
        Assert.Equal(TimeSpan.FromDays(7), EventFootage.Protection(settings with { RetentionCapRegularHq = null }));

        // Under fixed days the event footage's life is the longer of its two cells, which the event days already bound.
        Assert.Equal(TimeSpan.FromDays(7), EventFootage.Protection(settings with { RetentionStrategy = RetentionStrategy.Days }));
    }
}
