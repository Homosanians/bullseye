using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Onvif;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The camera event watch against fake cameras, a clock the test moves and the real stores on a temporary directory. A loop runs on
/// its own tasks, so a test waits for what it expects (<see cref="Rig.UntilAsync"/>) and moves the clock in small steps
/// (<see cref="Rig.AdvanceAsync"/>); nothing sleeps for a fixed time.
/// </summary>
public sealed class CameraEventWatchTests
{
    private const string MotionTopic = "tns1:RuleEngine/CellMotionDetector/Motion";
    private const string PersonTopic = "tns1:RuleEngine/ObjectDetector/Person";
    private const string MotionSetting = "events.record.onvif_profile_t.motion";

    private const string InputSetting = "events.record.onvif_profile_t.io_input";

    private static SettingsLayer RecordMotion(bool on) =>
        new() { EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [MotionSetting] = on } };

    /// <summary>The input signal switched on globally: it starts off (DetectOffByDefault), and a test of the loop's shapes uses it.</summary>
    private static SettingsLayer RecordInput() =>
        new() { EventRecording = new Dictionary<string, bool>(StringComparer.Ordinal) { [InputSetting] = true } };

    private static SettingsLayer LongestEvent(int seconds) => new() { MaxEventDuration = TimeSpan.FromSeconds(seconds) };

    [Fact]
    public async Task An_input_signal_makes_no_event_by_default_and_one_once_the_global_layer_switches_it_on()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(Input(false, rig.Now, PropertyOperation.Initialized));
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Syncs >= 1 && camera.Queued == 0);

        camera.Send(Input(true, rig.Now));
        camera.Send(MotionAlarm(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        Assert.Equal(CameraEventKinds.Motion, Assert.Single(rig.Logs.Open.Open()).Kind);

        // No event, but the input is noted as seen, so the Event types tree lists it for the gate.
        Assert.DoesNotContain(rig.Events(), e => e.Kind == CameraEventKinds.IoInput);
        Assert.Contains((CameraEventSources.ProfileT, CameraEventKinds.IoInput, (string?)"gate"), rig.Seen.Kinds());

        Assert.True(rig.Settings.SaveGlobal(RecordInput()).IsSaved);
        camera.Send(Input(false, rig.Now));
        camera.Send(Input(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 2);
        Assert.Contains(rig.Logs.Open.Open(), e => e.Kind == CameraEventKinds.IoInput);
    }

    [Fact]
    public async Task A_kind_switched_off_globally_makes_no_event_and_the_other_kinds_still_do()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Front Gate", manufacturer: "CameraSim");
        Assert.True(rig.Settings.SaveGlobal(RecordMotion(false)).IsSaved);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Motion(true, rig.Now));
        camera.Send(Person(rig.Now, objectId: "1"));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        BoxEvent only = Assert.Single(rig.Events());
        Assert.Equal((CameraEventSources.ProfileM, CameraEventKinds.Person), (only.Source, only.Kind));
    }

    [Fact]
    public async Task A_camera_that_records_motion_against_a_global_off_makes_its_events_and_the_others_do_not()
    {
        using var rig = new Rig();
        FakeCamera gate = rig.AddCamera("gate", "Front Gate");
        FakeCamera yard = rig.AddCamera("yard", "Yard");
        Assert.True(rig.Settings.SaveGlobal(RecordMotion(false)).IsSaved);
        Assert.True(rig.Settings.SaveCamera("gate", RecordMotion(true)).IsSaved);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => gate.Subscribes == 1 && yard.Subscribes == 1);

        yard.Send(Motion(true, rig.Now));
        gate.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1 && rig.Paths.Find("yard")?.LastEventAt is not null);

        Assert.Equal("gate", Assert.Single(rig.Events()).CameraId);
    }

    [Fact]
    public async Task Switching_a_kind_off_applies_to_the_next_event_and_one_already_open_still_ends()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Front Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        Assert.True(rig.Settings.SaveCamera("gate", RecordMotion(false)).IsSaved);
        rig.Logs.Time.Advance(TimeSpan.FromSeconds(5));
        camera.Send(Motion(false, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);
        rig.Logs.Time.Advance(TimeSpan.FromSeconds(5));
        DateTimeOffset seen = rig.Now;
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.LastEventAt >= seen);

        BoxEvent ended = Assert.Single(rig.Events());
        Assert.NotNull(ended.EndUtc);
        Assert.Empty(rig.Logs.Open.Open());
    }

    [Fact]
    public async Task A_motion_start_and_stop_make_one_event_with_a_start_and_an_end()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Front Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        camera.Send(Motion(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        rig.Logs.Time.Advance(TimeSpan.FromSeconds(7));
        camera.Send(Motion(false, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);

        BoxEvent e = Assert.Single(rig.Events());
        Assert.Equal((CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", EventSeverity.Info), (e.Source, e.Kind, e.CameraId, e.Severity));
        Assert.Equal(start, e.StartUtc);
        Assert.Equal(start + TimeSpan.FromSeconds(7), e.EndUtc);
        Assert.Equal("Front Gate: motion", e.Message);
    }

    [Fact]
    public async Task The_event_is_dated_with_the_cameras_time_minus_the_offset()
    {
        using var rig = new Rig();
        rig.Offsets.Set("gate", TimeSpan.FromSeconds(12));
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset happened = rig.Now - TimeSpan.FromSeconds(3);
        camera.Send(Motion(true, happened + TimeSpan.FromSeconds(12)));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        BoxEvent e = Assert.Single(rig.Logs.Open.Open());
        Assert.Equal(happened, e.StartUtc);
        Assert.Equal("camera", e.Data[CameraEventData.TimeSource]);
    }

    [Fact]
    public async Task An_unknown_offset_dates_the_event_by_its_arrival_and_says_so_in_its_data()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset arrival = rig.Now;
        camera.Send(Motion(true, arrival + TimeSpan.FromSeconds(12)));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        BoxEvent e = Assert.Single(rig.Logs.Open.Open());
        Assert.Equal(arrival, e.StartUtc);
        Assert.Equal("arrival", e.Data[CameraEventData.TimeSource]);
    }

    [Fact]
    public async Task A_person_from_profile_m_and_motion_from_profile_t_are_two_events_of_two_sources()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Front Gate", manufacturer: "CameraSim");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Motion(true, rig.Now));
        camera.Send(Person(rig.Now, objectId: "1", confidence: "0.87", rule: "Dune"));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 2);

        IReadOnlyList<BoxEvent> open = rig.Logs.Open.Open();
        BoxEvent person = Assert.Single(open, e => e.Source == CameraEventSources.ProfileM);
        BoxEvent motion = Assert.Single(open, e => e.Source == CameraEventSources.ProfileT);
        Assert.Equal((CameraEventKinds.Person, "Front Gate: person"), (person.Kind, person.Message));
        Assert.Equal(CameraEventKinds.Motion, motion.Kind);
        Assert.Equal("person", person.Data[CameraEventData.ObjectClass]);
        Assert.Equal("0.87", person.Data[CameraEventData.Confidence]);
        Assert.Equal("Dune", person.Data[CameraEventData.Rule]);
    }

    [Fact]
    public async Task A_line_the_camera_saw_crossed_is_a_fact_of_its_event()
    {
        // The crossing is written with the event, once, and the "line crossed" condition reads it.
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate", manufacturer: "CameraSim");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        DateTimeOffset at = rig.Now;

        camera.Send(new CameraNotification("tns1:RuleEngine/LineDetector/Crossed", at, PropertyOperation.None,
            [new("VideoSourceConfigurationToken", "source"), new("Rule", "Fence")], [new("ObjectId", "7")]));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        BoxEvent e = Assert.Single(rig.Logs.Open.Open());
        Assert.Equal(CameraEventKinds.LineCross, e.Kind);
        LineFact crossing = Assert.Single(EventFacts.Lines(e.Data));
        Assert.Equal(new LineFact("Fence", LineCrossedCondition.FromCamera, null, e.StartUtc.ToUnixTimeMilliseconds()), crossing);
        var filterEvent = new FilterEvent(e.Id, e.CameraId, e.Source, e.Kind, e.StartUtc, [], e.Data);
        var context = new FilterContext([], TimeZoneInfo.Utc);
        Assert.True(new LineCrossedCondition(Pick.Only("Fence")).Passes(filterEvent, context));
        Assert.False(new LineCrossedCondition(Pick.Only("Fence"), LineCrossedCondition.AToB).Passes(filterEvent, context));
    }

    [Fact]
    public async Task A_line_crossing_that_names_no_line_keeps_no_crossing_fact()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate", manufacturer: "CameraSim");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(new CameraNotification("tns1:RuleEngine/LineDetector/Crossed", rig.Now, PropertyOperation.None,
            [new("VideoSourceConfigurationToken", "source")], [new("ObjectId", "7")]));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        BoxEvent e = Assert.Single(rig.Logs.Open.Open());
        Assert.Equal(CameraEventKinds.LineCross, e.Kind);
        Assert.False(e.Data.ContainsKey(EventFacts.LinesKey));
    }

    [Fact]
    public async Task A_busy_scene_is_one_event_and_it_ends_ten_seconds_after_its_last_pulse()
    {
        using var rig = new Rig();
        rig.Offsets.Set("gate", TimeSpan.Zero);
        FakeCamera camera = rig.AddCamera("gate", "Gate", manufacturer: "CameraSim");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        // Two hundred pulses in ten seconds, each for another tracked object, stamped by the camera.
        DateTimeOffset first = rig.Now;
        rig.Logs.Time.Advance(TimeSpan.FromSeconds(10));
        for (int i = 0; i < 200; i++)
        {
            camera.Send(Person(first + TimeSpan.FromMilliseconds(i * 50), objectId: i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        await Rig.UntilAsync(() => camera.Queued == 0 && rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(30));

        BoxEvent e = Assert.Single(rig.Events());
        Assert.Equal(first, e.StartUtc);
        Assert.Equal(first + TimeSpan.FromMilliseconds(199 * 50) + TimeSpan.FromSeconds(10), e.EndUtc);
    }

    [Fact]
    public async Task Two_zones_of_one_camera_are_two_events()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate", manufacturer: "CameraSim");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Person(rig.Now, objectId: "1", rule: "Dune"));
        camera.Send(Person(rig.Now, objectId: "2", rule: "Porch"));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 2);

        Assert.Equal(["Dune", "Porch"], rig.Logs.Open.Open().Select(e => e.Data[CameraEventData.Rule]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_vendor_topic_with_no_rule_is_stored_as_vendor_dot_topic()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(new CameraNotification("tns1:RuleEngine/tnsx:CellMotion", rig.Now, PropertyOperation.None, [], [new("Whatever", "1")]));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        BoxEvent e = Assert.Single(rig.Logs.Open.Open());
        Assert.Equal((CameraEventSources.ProfileT, "vendor.RuleEngine/CellMotion", "Gate: camera event"), (e.Source, e.Kind, e.Message));
    }

    [Fact]
    public async Task A_subscribe_burst_records_nothing_for_status_properties_and_one_event_for_motion_that_is_on()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(Motion(true, rig.Now - TimeSpan.FromMinutes(5), PropertyOperation.Initialized));
        camera.Send(Status("Monitoring/ProcessorUsage", "12", PropertyOperation.Initialized, rig.Now));
        camera.Send(Status("Device/Trigger/LastReset", "x", PropertyOperation.Initialized, rig.Now));
        DateTimeOffset arrival = rig.Now;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Syncs >= 1 && camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(30), step: TimeSpan.FromMilliseconds(500));

        // The camera says motion is on now: that is one event, from when the box heard it.
        BoxEvent motion = Assert.Single(rig.Events());
        Assert.Equal((CameraEventKinds.Motion, arrival, (DateTimeOffset?)null), (motion.Kind, motion.StartUtc, motion.EndUtc));

        camera.Send(Motion(true, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(2), step: TimeSpan.FromMilliseconds(500));
        camera.Send(Motion(false, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);
        Assert.Single(rig.Events());
    }

    [Fact]
    public async Task A_motion_alarm_before_the_rule_engine_motion_is_one_event_kept_open_until_both_end()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(MotionAlarm(false, rig.Now, PropertyOperation.Initialized));
        camera.Send(Motion(false, rig.Now, PropertyOperation.Initialized));
        await Rig.UntilAsync(() => camera.Queued == 0);

        DateTimeOffset start = rig.Now;
        camera.Send(MotionAlarm(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        BoxEvent opened = Assert.Single(rig.Logs.Open.Open());
        camera.Send(Motion(true, start));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(2), step: TimeSpan.FromMilliseconds(500));
        camera.Send(Motion(false, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(1), step: TimeSpan.FromMilliseconds(500));
        Assert.Equal(opened.Id, Assert.Single(rig.Logs.Open.Open()).Id);
        DateTimeOffset end = rig.Now;
        camera.Send(MotionAlarm(false, end));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);

        BoxEvent only = Assert.Single(rig.Events());
        Assert.Equal((start, (DateTimeOffset?)end), (only.StartUtc, only.EndUtc));
        Assert.Equal("VideoSource/MotionAlarm", only.Data[CameraEventData.Topic]);
    }

    [Fact]
    public async Task When_the_rule_engine_motion_stays_quiet_every_motion_alarm_is_still_recorded()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(Motion(false, rig.Now, PropertyOperation.Initialized));
        camera.Send(MotionAlarm(false, rig.Now, PropertyOperation.Initialized));
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Syncs >= 1 && camera.Queued == 0);

        for (int i = 0; i < 2; i++)
        {
            camera.Send(MotionAlarm(true, rig.Now));
            await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
            await rig.AdvanceAsync(TimeSpan.FromSeconds(3), step: TimeSpan.FromMilliseconds(500));
            camera.Send(MotionAlarm(false, rig.Now));
            await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);
        }

        Assert.Equal(2, rig.Events().Count);
        Assert.All(rig.Events(), e => Assert.Equal("VideoSource/MotionAlarm", e.Data[CameraEventData.Topic]));
    }

    [Theory]
    [InlineData("tns1:Device/Trigger/DigitalInput", "tns1:Device/IO/VirtualPort", "LogicalState", "LogicalState")]
    [InlineData("tns1:RuleEngine/TamperDetector/Tamper", "tns1:VideoSource/GlobalSceneChange/ImagingService", "IsTamper", "IsMotion")]
    public async Task Two_topics_of_one_kind_that_the_map_does_not_name_alternates_are_two_events(string first, string second, string firstProperty, string secondProperty)
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(RecordInput()).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(new CameraNotification(first, rig.Now, PropertyOperation.Initialized, [new("Token", "1")], [new(firstProperty, "false")]));
        camera.Send(new CameraNotification(second, rig.Now, PropertyOperation.Initialized, [new("Token", "1")], [new(secondProperty, "false")]));
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Syncs >= 1 && camera.Queued == 0);

        camera.Send(new CameraNotification(second, rig.Now, PropertyOperation.Changed, [new("Token", "1")], [new(secondProperty, "true")]));
        camera.Send(new CameraNotification(first, rig.Now, PropertyOperation.Changed, [new("Token", "1")], [new(firstProperty, "true")]));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 2);

        Assert.Single(rig.Logs.Open.Open().Select(e => e.Kind).Distinct());
    }

    [Fact]
    public async Task A_status_property_is_an_event_only_when_its_value_changes_and_its_deletion_opens_none()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(Status("Monitoring/ProcessorUsage", "12", PropertyOperation.Initialized, rig.Now));
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Syncs >= 1 && camera.Queued == 0);

        camera.Send(Status("Monitoring/ProcessorUsage", "12", PropertyOperation.Changed, rig.Now));
        camera.Send(Status("Monitoring/ProcessorUsage", "13", PropertyOperation.Changed, rig.Now));
        camera.Send(Status("Monitoring/ProcessorUsage", "13", PropertyOperation.Changed, rig.Now));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(15), step: TimeSpan.FromMilliseconds(500));
        camera.Send(Status("Monitoring/ProcessorUsage", "13", PropertyOperation.Deleted, rig.Now));
        camera.Send(Status("Device/Trigger/LastReset", "x", PropertyOperation.Deleted, rig.Now));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(15), step: TimeSpan.FromMilliseconds(500));

        BoxEvent only = Assert.Single(rig.Events());
        Assert.Equal("vendor.Monitoring/ProcessorUsage", only.Kind);
        Assert.Empty(rig.Logs.Open.Open());
    }

    [Fact]
    public async Task A_deleted_status_property_ends_the_event_it_opened_when_it_was_deleted()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Status("Monitoring/ProcessorUsage", "14", PropertyOperation.Changed, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(2), step: TimeSpan.FromMilliseconds(500));
        DateTimeOffset deleted = rig.Now;
        camera.Send(Status("Monitoring/ProcessorUsage", "14", PropertyOperation.Deleted, deleted));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);

        Assert.Equal(deleted, Assert.Single(rig.Events()).EndUtc);
    }

    [Fact]
    public async Task A_second_on_while_one_is_open_and_a_repeated_pulse_are_not_new_events()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        camera.Send(MotionAlarm(true, rig.Now));
        camera.Send(Person(rig.Now, "1"));
        camera.Send(Person(rig.Now + TimeSpan.FromMilliseconds(500), "1"));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(1), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(2, rig.Events().Count);
    }

    [Fact]
    public async Task A_resubscribe_after_a_drop_records_nothing_new()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(false, rig.Now, PropertyOperation.Initialized));
        camera.Send(new CameraNotification("tns1:Monitoring/ProcessorUsage", rig.Now, PropertyOperation.Initialized, [], [new("Value", "12")]));
        await Rig.UntilAsync(() => camera.Queued == 0);

        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(Motion(false, rig.Now, PropertyOperation.Initialized));
        camera.Send(new CameraNotification("tns1:Monitoring/ProcessorUsage", rig.Now, PropertyOperation.Initialized, [], [new("Value", "13")]));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(30), step: TimeSpan.FromMilliseconds(500));

        Assert.Empty(rig.Events());
    }

    [Fact]
    public async Task A_change_to_the_value_a_property_already_had_records_nothing()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(Motion(true, rig.Now, PropertyOperation.Initialized));
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Syncs >= 1 && camera.Queued == 0);

        camera.Send(Motion(true, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(30), step: TimeSpan.FromMilliseconds(500));
        Assert.Single(rig.Events());

        camera.Send(Motion(false, rig.Now));
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1 && rig.Events().Count == 2);
    }

    [Fact]
    public async Task A_message_that_cannot_be_read_is_dropped_and_counted_and_the_others_still_count()
    {
        using var rig = new Rig();
        using var readings = new MeterReadings(rig.Meter);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(new CameraNotification(MotionTopic, rig.Now, PropertyOperation.Changed, [], [new("IsMotion", "maybe")]), unreadable: 2);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        await Rig.UntilAsync(() => readings.Sum("bullseye.control.camera_events.dropped") >= 3);
        Assert.Equal(3, readings.Sum("bullseye.control.camera_events.dropped"));
    }

    [Fact]
    public async Task A_dropped_subscription_is_made_again_with_backoff_and_events_continue()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Break();
        // It never received, so a failure keeps it checking, with the reason; the ended session is the sign the failure was seen.
        await Rig.UntilAsync(() => camera.Unsubscribes == 1 && rig.Paths.Find("gate") is { State: "checking", Reason: not null });
        await rig.AdvanceAsync(TimeSpan.FromMilliseconds(500), step: TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, camera.Subscribes);
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));

        // Broken at once again, the wait is 2 s: the first second is not enough.
        camera.Break();
        await Rig.UntilAsync(() => camera.Unsubscribes == 2 && rig.Paths.Find("gate") is { State: "checking", Reason: not null });
        await rig.AdvanceAsync(TimeSpan.FromSeconds(1.2), step: TimeSpan.FromMilliseconds(100));
        Assert.Equal(2, camera.Subscribes);
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 3, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));

        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "receiving");
        Assert.Equal(2, camera.Unsubscribes);
    }

    [Fact]
    public async Task A_camera_that_never_answered_stays_checking_with_no_path_and_says_why_never_reconnecting()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ConnectFails = true;
        rig.Watch.Pass();

        await rig.AdvanceUntilAsync(() => camera.Connects >= 2, TimeSpan.FromMinutes(1), step: TimeSpan.FromMilliseconds(500));

        CameraEventPathModel path = rig.Paths.Find("gate")!;
        Assert.Equal((null, "checking"), (path.Path, path.State));
        Assert.NotNull(path.Reason);
    }

    [Fact]
    public async Task The_wait_between_attempts_grows_to_thirty_seconds_and_no_further()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ConnectFails = true;
        rig.Watch.Pass();

        await rig.AdvanceUntilAsync(() => camera.Connects >= 9, TimeSpan.FromMinutes(5), step: TimeSpan.FromMilliseconds(500));

        // The waits are measured on a clock the test moves while the loop is catching up, so each has room above its value, and none below.
        double[] gaps = [.. camera.ConnectTimes.Zip(camera.ConnectTimes.Skip(1), (a, b) => (b - a).TotalSeconds)];
        Assert.True(gaps.Length >= 8);
        Assert.InRange(gaps[0], 1, 3.5);
        Assert.InRange(gaps[1], 2, 5);
        Assert.InRange(gaps[2], 4, 7);
        Assert.InRange(gaps[3], 8, 11);
        Assert.InRange(gaps[4], 16, 19);
        Assert.All(gaps.Skip(5), gap => Assert.InRange(gap, 30, 33));
    }

    [Fact]
    public async Task The_onvif_profiles_a_camera_claims_are_kept_with_its_path_and_unread_ones_stay_null()
    {
        using var rig = new Rig();
        FakeCamera gate = rig.AddCamera("gate", "Gate");
        gate.Profiles = ["S", "T"];
        FakeCamera yard = rig.AddCamera("yard", "Yard");
        rig.Watch.Pass();

        await Rig.UntilAsync(() => gate.Subscribes == 1 && yard.Subscribes == 1);

        Assert.Equal(["S", "T"], rig.Paths.Find("gate")!.Profiles);
        Assert.Null(rig.Paths.Find("yard")!.Profiles);

        // A later read that fails keeps what the camera said before.
        rig.Paths.Profiles("gate", null);
        Assert.Equal(["S", "T"], rig.Paths.Find("gate")!.Profiles);
    }

    [Fact]
    public async Task A_camera_that_holds_every_empty_pull_longer_than_asked_is_not_given_up_and_not_subscribed_again()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.HoldAtLeast = TimeSpan.FromSeconds(25);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        await rig.AdvanceAsync(TimeSpan.FromSeconds(150), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(1, camera.Subscribes);
        Assert.Equal(1, camera.Connects);
        Assert.True(camera.Renews >= 2, "the subscription was renewed while the camera held its pulls");
        Assert.Equal("receiving", rig.Paths.Find("gate")?.State);
        camera.Send(Motion(true, rig.Now));
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 1, TimeSpan.FromSeconds(60), step: TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task A_camera_that_ends_unrenewed_subscriptions_holds_its_pulls_and_renews_slowly_keeps_one_subscription()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");

        // The worst the times allow: every pull held to a second short of the answer limit, every renewal answered a second short of the call limit.
        camera.ExpiresSubscriptions = true;
        camera.HoldAtLeast = TimeSpan.FromSeconds(29);
        camera.RenewTakes = TimeSpan.FromSeconds(14);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        await rig.AdvanceAsync(TimeSpan.FromSeconds(300), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(0, camera.Expired);
        Assert.Equal(1, camera.Subscribes);
        Assert.True(camera.Renews >= 4, "the subscription was renewed while the camera held its pulls");
        Assert.Equal("receiving", rig.Paths.Find("gate")?.State);

        // How long the camera really held its first pulls is written down, so a real server shows what a real camera does.
        Assert.Contains(rig.Logs.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Debug && line.Message.Contains("asked 20 s and answered in 29 s", StringComparison.Ordinal));
    }

    [Fact]
    public void The_default_times_leave_room_for_a_renewal_after_the_longest_pull_and_a_slow_answer()
    {
        var options = new CameraEventOptions();

        Assert.Equal(options.Termination - (options.RenewEvery + options.PullTimeout + options.PullMargin + options.CallLimit), options.RenewHeadroom);
        Assert.True(options.RenewHeadroom >= TimeSpan.FromSeconds(30), "a renewal lands well before the subscription ends");
    }

    [Fact]
    public void Times_that_leave_no_room_for_a_renewal_are_refused_when_the_watch_is_made()
    {
        Assert.Throws<ArgumentException>(() => new Rig(new CameraEventOptions { Termination = TimeSpan.FromSeconds(60), Jitter = 0, StartSpread = TimeSpan.Zero }).Dispose());
    }

    [Fact]
    public async Task The_subscription_is_renewed_before_it_ends()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        await rig.AdvanceUntilAsync(() => camera.Renews >= 1, TimeSpan.FromSeconds(59));

        Assert.True(rig.Now - start < TimeSpan.FromSeconds(59), "renewed before the 60 s of the subscription were over");
        Assert.Equal(1, camera.Subscribes);
        Assert.All(camera.PullTimeouts, timeout => Assert.True(timeout <= TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task A_camera_with_no_events_service_has_path_none_and_the_reason()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.HasService = false;
        rig.Watch.Pass();

        await Rig.UntilAsync(() => rig.Paths.Find("gate") is { Path: "none" });

        CameraEventPathModel path = rig.Paths.Find("gate")!;
        Assert.Equal(("none", "none", "This camera sends no events"), (path.Path, path.State, path.Reason));

        // Looked at again after six hours.
        Assert.Equal(1, camera.Connects);
        await rig.AdvanceUntilAsync(() => camera.Connects == 2, TimeSpan.FromHours(7), step: TimeSpan.FromMinutes(30));
    }

    [Fact]
    public async Task A_camera_that_refuses_pullpoint_and_never_had_one_has_path_none()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.RefusesPullPoint = true;
        rig.Watch.Pass();

        await Rig.UntilAsync(() => rig.Paths.Find("gate") is { Path: "none" });

        Assert.Equal("This camera does not offer PullPoint events", rig.Paths.Find("gate")!.Reason);
    }

    [Fact]
    public void A_camera_added_by_stream_addresses_has_path_none_and_no_loop()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate", deviceService: false);

        rig.Watch.Pass();

        Assert.Equal("none", rig.Paths.Find("gate")!.Path);
        Assert.Equal(0, rig.Watch.RunningLoops);
    }

    [Fact]
    public async Task A_deleted_camera_ends_its_loop_and_closes_its_open_events()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        rig.Cameras.Delete("gate");
        rig.Watch.Pass();
        await rig.Watch.RetiredAsync();

        Assert.Empty(rig.Logs.Open.Open());
        Assert.Equal(0, rig.Watch.RunningLoops);
        Assert.NotNull(Assert.Single(rig.Events()).EndUtc);
        Assert.Equal(1, camera.Unsubscribes);
        Assert.Null(rig.Paths.Find("gate"));
    }

    [Fact]
    public void A_camera_whose_login_cannot_be_opened_is_blocked_with_its_reason_never_none()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.AddCamera("yard", "Yard");
        rig.SpoilSecret("yard", from: "gate");

        rig.Watch.Pass();

        CameraEventPathModel yard = rig.Paths.Find("yard")!;
        Assert.Equal((null, "blocked", "The camera's login cannot be opened. Give it again in the camera's settings."), (yard.Path, yard.State, yard.Reason));
    }

    [Fact]
    public void A_camera_beyond_the_servers_limit_is_blocked_with_its_reason_never_none()
    {
        using var rig = new Rig(new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero, MaxLoops = 1 });
        rig.AddCamera("gate", "Gate");
        rig.AddCamera("yard", "Yard");

        rig.Watch.Pass();

        CameraEventPathModel yard = rig.Paths.Find("yard")!;
        Assert.Equal((null, "blocked", "This server takes events from a limited number of cameras, and this one is beyond it."), (yard.Path, yard.State, yard.Reason));
    }

    [Fact]
    public async Task A_camera_whose_login_changes_is_subscribed_to_again()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        rig.Cameras.ReplaceSecret("gate", new CameraSecret("other-user", "other-password", new Uri("rtsp://192.0.2.10/gate"), null));
        rig.Watch.Pass();
        await rig.Watch.RetiredAsync();

        await Rig.UntilAsync(() => camera.Subscribes == 2);
        Assert.Equal(1, camera.Unsubscribes);
    }

    [Fact]
    public async Task Events_left_open_by_a_restart_are_closed_at_the_first_notification_of_that_camera()
    {
        using var rig = new Rig();
        rig.Logs.Open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "RuleEngine/CellMotionDetector/Motion|VideoSourceConfigurationToken=source", EventSeverity.Info, "Gate: motion");
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        Assert.Single(rig.Logs.Open.Open());

        camera.Send(new CameraNotification("tns1:Something/Else", rig.Now, PropertyOperation.None, [], []));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().All(e => e.Kind != CameraEventKinds.Motion));

        Assert.Contains(rig.Events(), e => e.Kind == CameraEventKinds.Motion && e.EndUtc is not null);
    }

    [Fact]
    public async Task An_event_left_open_by_a_restart_ends_when_the_camera_was_last_heard_and_motion_still_on_is_one_fresh_event()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(RecordInput()).IsSaved);

        // The earlier run heard the camera last 90 s after the motion began; then the box was away for two hours.
        string key = CameraEventLoop.KeyOf(TopicMaps.Builtin().Resolve("generic", "tns1:Device/Trigger/DigitalInput"), Input(true, rig.Now));
        DateTimeOffset heard = rig.Now + TimeSpan.FromSeconds(90);
        BoxEvent left = rig.Logs.Open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.IoInput, "gate", key, EventSeverity.Info, "Gate: input", rig.Now, new Dictionary<string, string> { [CameraEventData.LastHeard] = heard.ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
        rig.Logs.Time.Advance(TimeSpan.FromHours(2));
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.Send(Input(true, rig.Now, PropertyOperation.Initialized));
        DateTimeOffset back = rig.Now;
        rig.Watch.Pass();

        await Rig.UntilAsync(() => rig.Events().Single(e => e.Id == left.Id).EndUtc is not null);
        Assert.Equal(heard, rig.Events().Single(e => e.Id == left.Id).EndUtc);
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        BoxEvent fresh = Assert.Single(rig.Logs.Open.Open());
        Assert.NotEqual(left.Id, fresh.Id);
        Assert.Equal(back, fresh.StartUtc);

        // A later "on" while the fresh one is open is the same event.
        camera.Send(Input(true, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(500));
        Assert.Equal(2, rig.Events().Count);
    }

    [Fact]
    public async Task The_time_the_camera_was_last_heard_is_kept_with_its_open_events_and_ends_them_after_a_restart()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(95), step: TimeSpan.FromMilliseconds(500));
        DateTimeOffset stopped = rig.Now;
        await rig.Watch.StopLoopsAsync();

        // What is in the log, as the next run reads it, says when the camera was last heard: no later than the stop, and long after the start.
        BoxEvent kept = Assert.Single(rig.Events());
        DateTimeOffset heard = DateTimeOffset.Parse(kept.Data[CameraEventData.LastHeard], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(heard, kept.StartUtc + TimeSpan.FromSeconds(60), stopped);
        Assert.Null(kept.EndUtc);
    }

    [Fact]
    public async Task An_event_the_camera_does_not_confirm_after_a_drop_ends_when_the_camera_was_last_heard()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        DateTimeOffset heard = rig.Now;

        // Ten seconds into a held pull, the subscription breaks and is made again; the camera does not say motion is still on.
        await rig.AdvanceAsync(TimeSpan.FromSeconds(10), step: TimeSpan.FromMilliseconds(500));
        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(new CameraNotification("tns1:Something/Else", rig.Now, PropertyOperation.None, [], []));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().All(e => e.Kind != CameraEventKinds.Motion));

        Assert.Equal(heard, rig.Events().Single(e => e.Kind == CameraEventKinds.Motion).EndUtc);
    }

    [Fact]
    public async Task A_camera_that_stays_away_is_warned_about_once_and_not_on_every_try()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ConnectFails = true;
        rig.Watch.Pass();

        await rig.AdvanceUntilAsync(() => camera.Connects >= 6, TimeSpan.FromMinutes(3), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(1, rig.Logs.Logs.Lines.Count(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning && line.Message.Contains("events failed", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Events_left_open_by_a_restart_are_closed_after_sixty_seconds_with_the_subscription_alive()
    {
        using var rig = new Rig();
        rig.Logs.Open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "RuleEngine/CellMotionDetector/Motion|VideoSourceConfigurationToken=source", EventSeverity.Info, "Gate: motion");
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        await rig.AdvanceAsync(TimeSpan.FromSeconds(50));
        Assert.Single(rig.Logs.Open.Open());
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(100));
    }

    [Fact]
    public async Task An_event_the_camera_confirms_when_the_subscription_is_made_again_goes_on_as_the_same_event()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        BoxEvent before = Assert.Single(rig.Logs.Open.Open());

        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(Motion(true, rig.Now, PropertyOperation.Initialized));
        camera.Send(new CameraNotification("tns1:Something/Else", rig.Now, PropertyOperation.None, [], []));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 2);

        Assert.Contains(rig.Logs.Open.Open(), e => e.Id == before.Id);
        Assert.Equal(2, rig.Events().Count);
    }

    [Fact]
    public async Task An_event_the_camera_does_not_confirm_when_the_subscription_is_made_again_is_ended()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(new CameraNotification("tns1:Something/Else", rig.Now, PropertyOperation.None, [], []));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().All(e => e.Kind != CameraEventKinds.Motion));

        Assert.Contains(rig.Events(), e => e.Kind == CameraEventKinds.Motion && e.EndUtc is not null);
    }

    [Fact]
    public async Task An_event_open_past_the_longest_event_limit_ends_at_its_start_plus_the_limit_and_says_so()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(LongestEvent(60)).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        camera.Send(Motion(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));

        BoxEvent cut = Assert.Single(rig.Events());
        Assert.Equal(start + TimeSpan.FromSeconds(60), cut.EndUtc);
        Assert.Equal(CameraEventData.EndedByLimit, cut.Data[CameraEventData.Ended]);
    }

    [Fact]
    public async Task A_camera_whose_clock_is_not_known_that_keeps_saying_on_after_the_cut_opens_no_new_event()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(RecordInput() with { MaxEventDuration = TimeSpan.FromSeconds(60) }).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Input(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));
        camera.Send(Input(true, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(10), step: TimeSpan.FromSeconds(2));
        await Rig.UntilAsync(() => camera.Queued == 0);
        camera.Send(Input(true, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(10), step: TimeSpan.FromSeconds(2));

        Assert.Equal(CameraEventKinds.IoInput, Assert.Single(rig.Events()).Kind);
        Assert.Empty(rig.Logs.Open.Open());
    }

    [Fact]
    public async Task After_the_cut_an_on_the_camera_dates_at_its_old_start_stays_quiet_and_one_it_dates_later_opens_a_new_event()
    {
        using var rig = new Rig();
        rig.Offsets.Set("gate", TimeSpan.Zero);
        Assert.True(rig.Settings.SaveGlobal(RecordInput() with { MaxEventDuration = TimeSpan.FromSeconds(10) }).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        camera.Send(Input(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(60), step: TimeSpan.FromSeconds(2));
        camera.Send(Input(true, start));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(10), step: TimeSpan.FromSeconds(2));
        await Rig.UntilAsync(() => camera.Queued == 0);
        Assert.Empty(rig.Logs.Open.Open());

        camera.Send(Input(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        Assert.Equal(2, rig.Events().Count);
        Assert.False(Assert.Single(rig.Logs.Open.Open()).Data.ContainsKey(CameraEventData.Ended));
    }

    [Fact]
    public async Task An_off_and_then_an_on_after_the_cut_open_a_new_event()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(RecordInput() with { MaxEventDuration = TimeSpan.FromSeconds(60) }).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        camera.Send(Input(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));
        camera.Send(Input(false, rig.Now));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(2));
        camera.Send(Input(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);

        Assert.Equal(2, rig.Events().Count);
        Assert.False(Assert.Single(rig.Logs.Open.Open()).Data.ContainsKey(CameraEventData.Ended));
    }

    [Fact]
    public async Task An_off_before_the_limit_ends_the_event_when_the_camera_said_and_marks_nothing()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(LongestEvent(60)).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        camera.Send(Motion(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(30), step: TimeSpan.FromSeconds(5));
        camera.Send(Motion(false, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);

        BoxEvent ended = Assert.Single(rig.Events());
        Assert.Equal(start + TimeSpan.FromSeconds(30), ended.EndUtc);
        Assert.False(ended.Data.ContainsKey(CameraEventData.Ended));
    }

    [Fact]
    public async Task A_cameras_own_longest_event_wins_over_the_global_one()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(LongestEvent(7200)).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        Assert.True(rig.Settings.SaveCamera("gate", LongestEvent(60)).IsSaved);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        camera.Send(Motion(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));

        Assert.Equal(start + TimeSpan.FromSeconds(60), Assert.Single(rig.Events()).EndUtc);
    }

    [Fact]
    public async Task Lowering_the_limit_ends_an_event_already_open_longer_at_the_next_tick()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        DateTimeOffset start = rig.Now;
        camera.Send(Motion(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(10));
        Assert.Single(rig.Logs.Open.Open());

        Assert.True(rig.Settings.SaveGlobal(LongestEvent(60)).IsSaved);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(30), step: TimeSpan.FromSeconds(2));

        BoxEvent cut = Assert.Single(rig.Events());
        Assert.Equal(start + TimeSpan.FromSeconds(60), cut.EndUtc);
        Assert.Equal(CameraEventData.EndedByLimit, cut.Data[CameraEventData.Ended]);
    }

    [Fact]
    public async Task A_group_of_alternates_is_cut_as_one_event_and_a_new_one_starts_only_after_every_member_is_off()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(LongestEvent(60)).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(MotionAlarm(false, rig.Now, PropertyOperation.Initialized));
        camera.Send(Motion(false, rig.Now, PropertyOperation.Initialized));
        await Rig.UntilAsync(() => camera.Queued == 0);

        DateTimeOffset start = rig.Now;
        camera.Send(MotionAlarm(true, start));
        camera.Send(Motion(true, start));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1 && camera.Queued == 0);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));
        Assert.Equal(start + TimeSpan.FromSeconds(60), Assert.Single(rig.Events()).EndUtc);

        // One member off and the other on again: the group is still on, and still cut.
        camera.Send(Motion(false, rig.Now));
        camera.Send(MotionAlarm(true, rig.Now));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(4), step: TimeSpan.FromSeconds(2));
        Assert.Single(rig.Events());

        // The last member off, then an on: a new event.
        camera.Send(MotionAlarm(false, rig.Now));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(2));
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        Assert.Equal(2, rig.Events().Count);
    }

    [Fact]
    public async Task An_on_the_camera_confirms_at_a_new_subscription_after_the_cut_stays_quiet()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(LongestEvent(60)).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));

        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(Motion(true, rig.Now, PropertyOperation.Initialized));
        camera.Send(new CameraNotification("tns1:Something/Else", rig.Now, PropertyOperation.None, [], []));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(70), step: TimeSpan.FromSeconds(5));
        camera.Send(Motion(true, rig.Now));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(4), step: TimeSpan.FromSeconds(2));

        Assert.Equal(CameraEventKinds.Motion, Assert.Single(rig.Events(), e => e.Kind == CameraEventKinds.Motion).Kind);
        Assert.DoesNotContain(rig.Logs.Open.Open(), e => e.Kind == CameraEventKinds.Motion);
    }

    [Fact]
    public async Task An_on_the_camera_does_not_confirm_at_a_new_subscription_after_the_cut_is_forgotten_and_the_next_on_is_a_new_event()
    {
        using var rig = new Rig();
        Assert.True(rig.Settings.SaveGlobal(LongestEvent(60)).IsSaved);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 0, TimeSpan.FromSeconds(120), step: TimeSpan.FromSeconds(5));

        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(new CameraNotification("tns1:Something/Else", rig.Now, PropertyOperation.None, [], []));
        await Rig.UntilAsync(() => camera.Queued == 0);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(2));
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Any(e => e.Kind == CameraEventKinds.Motion));

        Assert.Equal(2, rig.Events().Count(e => e.Kind == CameraEventKinds.Motion));
    }

    [Fact]
    public async Task Stopping_the_watch_lets_every_subscription_go()
    {
        using var rig = new Rig();
        FakeCamera one = rig.AddCamera("one", "One");
        FakeCamera two = rig.AddCamera("two", "Two");
        await rig.Watch.StartAsync(CancellationToken.None);
        await Rig.UntilAsync(() => one.Subscribes == 1 && two.Subscribes == 1);

        await rig.Watch.StopAsync(CancellationToken.None);

        Assert.Equal((1, 1), (one.Unsubscribes, two.Unsubscribes));
        Assert.Equal(0, rig.Watch.RunningLoops);
    }

    [Fact]
    public async Task A_renewal_the_camera_refuses_as_an_unknown_subscription_ends_it_at_once_and_a_new_one_is_made()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        DateTimeOffset start = rig.Now;
        camera.RenewFailsOnce = true;
        camera.RenewFaultCode = "wsrf-rw:ResourceUnknownFault";

        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(80), step: TimeSpan.FromMilliseconds(500));

        // Made again right after the refused renewal at 30 s, not when the subscription would have run out.
        Assert.True(rig.Now - start < TimeSpan.FromSeconds(40), "a new subscription right after the fault");
        Assert.Equal(1, camera.Renews);
        Assert.Equal(1, camera.Unsubscribes);
        Assert.Contains(rig.Logs.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning && line.Message.Contains("wsrf-rw:ResourceUnknownFault", StringComparison.Ordinal));
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
    }

    [Fact]
    public async Task One_renewal_the_camera_does_not_answer_keeps_the_subscription_and_the_next_tick_renews_it()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ExpiresSubscriptions = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.SilentRenewals = 1;

        // The renewal at 30 s has no answer by 45 s, with about 75 s of the subscription left; the one at 60 s is answered.
        await rig.AdvanceUntilAsync(() => camera.Renews >= 2 && camera.SilentRenewals == 0 && camera.RenewsAnswered >= 1, TimeSpan.FromSeconds(80), step: TimeSpan.FromMilliseconds(500));
        await rig.AdvanceAsync(TimeSpan.FromSeconds(60), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(1, camera.Subscribes);
        Assert.Equal(0, camera.Unsubscribes);
        Assert.Equal(0, camera.Expired);
        Assert.Equal("receiving", rig.Paths.Find("gate")?.State);
        Assert.Empty(rig.Paths.Failing());
        Assert.Contains(rig.Logs.Logs.Lines, line => line.Message.Contains("had no answer in 15 s", StringComparison.Ordinal) && line.Message.Contains("tried again", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Logs.Logs.Lines, line => line.Message.Contains("events failed", StringComparison.Ordinal));
        camera.Send(Motion(true, rig.Now));
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Count == 1, TimeSpan.FromSeconds(30), step: TimeSpan.FromMilliseconds(500));
    }

    [Fact]
    public async Task Renewals_that_go_unanswered_until_the_subscription_ends_lead_to_a_new_subscription_then_and_not_before()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ExpiresSubscriptions = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        DateTimeOffset start = rig.Now;
        camera.SilentRenewals = int.MaxValue;

        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(150), step: TimeSpan.FromMilliseconds(500));

        // The subscription the camera gave 120 s is kept to its end, and the loop's own clock, not a fault of the camera, ends it.
        Assert.True(rig.Now - start >= TimeSpan.FromSeconds(119), "kept until the subscription ran out");
        Assert.True(camera.Renews >= 3, "the renewal was tried again while the subscription lived");
        Assert.Equal(0, camera.Expired);
        Assert.Contains(rig.Logs.Logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning && line.Message.Contains("events failed while renewing", StringComparison.Ordinal) && line.Message.Contains("ran out", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_time_a_subscription_is_kept_without_an_answered_renewal_is_the_life_the_camera_gave_it()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ExpiresSubscriptions = true;
        camera.GrantedLife = TimeSpan.FromSeconds(60);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        DateTimeOffset start = rig.Now;
        camera.SilentRenewals = int.MaxValue;

        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(150), step: TimeSpan.FromMilliseconds(500));

        // Asked for 120 s and given 60 s: the subscription is given up at 60 s, not 120 s.
        TimeSpan kept = rig.Now - start;
        Assert.True(kept >= TimeSpan.FromSeconds(59) && kept < TimeSpan.FromSeconds(75), $"kept {kept.TotalSeconds} s");
        Assert.Equal(0, camera.Expired);
    }

    [Fact]
    public async Task The_last_renewal_try_leaves_room_for_a_pull_held_to_its_limit_and_a_slow_answer()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");

        // Every pull held a second short of the answer limit (30 s), every answered renewal a second short of the call limit (15 s).
        camera.ExpiresSubscriptions = true;
        camera.HoldAtLeast = TimeSpan.FromSeconds(29);
        camera.RenewTakes = TimeSpan.FromSeconds(14);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        await rig.AdvanceUntilAsync(() => camera.RenewsAnswered == 1, TimeSpan.FromSeconds(90), step: TimeSpan.FromMilliseconds(500));

        // The next two renewals go unanswered. The last try must come before a held pull would carry it past the subscription's end.
        camera.SilentRenewals = 2;
        await rig.AdvanceAsync(TimeSpan.FromSeconds(200), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(0, camera.SilentRenewals);
        Assert.True(camera.RenewsAnswered >= 2, "the last try was made and answered");
        Assert.Equal(0, camera.Expired);
        Assert.Equal(1, camera.Subscribes);
    }

    [Fact]
    public async Task A_renewal_answer_that_does_not_say_the_life_keeps_the_life_last_known()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ExpiresSubscriptions = true;
        camera.GrantedLife = TimeSpan.FromSeconds(60);
        camera.RenewSaysNothing = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        await rig.AdvanceUntilAsync(() => camera.RenewsAnswered == 1, TimeSpan.FromSeconds(40), step: TimeSpan.FromMilliseconds(500));
        DateTimeOffset renewed = camera.RenewTimes[^1];
        camera.SilentRenewals = int.MaxValue;

        await rig.AdvanceUntilAsync(() => camera.Subscribes == 2, TimeSpan.FromSeconds(150), step: TimeSpan.FromMilliseconds(500));

        // Given up 60 s after the answered renewal, the life the camera gave at first, not the 120 s asked.
        TimeSpan kept = rig.Now - renewed;
        Assert.True(kept >= TimeSpan.FromSeconds(59) && kept < TimeSpan.FromSeconds(75), $"kept {kept.TotalSeconds} s");
        Assert.Equal(0, camera.Expired);
    }

    [Fact]
    public async Task A_renewal_answer_that_says_the_subscription_ends_now_has_it_renewed_at_once()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.RenewSaysZeroOnce = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        await rig.AdvanceUntilAsync(() => camera.Renews >= 2, TimeSpan.FromSeconds(60), step: TimeSpan.FromMilliseconds(500));

        Assert.True(camera.RenewTimes[1] - camera.RenewTimes[0] <= TimeSpan.FromSeconds(3), "renewed again at once");
        Assert.Equal(1, camera.Subscribes);
    }

    [Fact]
    public async Task A_step_of_the_clock_that_comes_while_the_camera_takes_a_pull_does_not_hold_the_test_up()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        var stepped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        camera.BeforeNextHold = () =>
        {
            rig.Logs.Time.Advance(TimeSpan.FromMilliseconds(500));
            stepped.SetResult();
        };
        rig.Watch.Pass();
        await stepped.Task.WaitAsync(TimeSpan.FromSeconds(30));

        await rig.AdvanceAsync(TimeSpan.FromSeconds(30), step: TimeSpan.FromMilliseconds(500));

        Assert.True(camera.PullTimeouts.Count >= 2, "the pull was answered and the next one made");
        Assert.Equal(1, camera.Subscribes);
    }

    [Fact]
    public async Task A_subscription_the_camera_gives_a_short_life_is_renewed_at_half_of_it_and_kept()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ExpiresSubscriptions = true;
        camera.GrantedLife = TimeSpan.FromSeconds(20);
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        await rig.AdvanceAsync(TimeSpan.FromSeconds(150), step: TimeSpan.FromMilliseconds(500));

        Assert.Equal(1, camera.Subscribes);
        Assert.Equal(0, camera.Expired);
        Assert.True(camera.RenewsAnswered >= 10, "renewed about every 10 s");
    }

    [Fact]
    public async Task A_camera_that_goes_silent_raises_the_alert_five_minutes_after_its_events_fail_as_before()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "receiving");
        await rig.AdvanceAsync(TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(500));

        // Gone: a pull is held unanswered, a renewal too, and a new connection fails.
        DateTimeOffset silent = rig.Now;
        camera.Silent = true;
        camera.ConnectFails = true;
        await rig.AdvanceUntilAsync(() => rig.Paths.Find("gate")?.State == "failing", TimeSpan.FromSeconds(60), step: TimeSpan.FromMilliseconds(500));

        // A pull unanswered by its limit (20 s asked + 10 s margin) tells the failure, at worst after one renewal (15 s) waited for in vain:
        // up to about 30 s later than when a missed renewal failed at once. The alert follows five minutes after it.
        DateTimeOffset failed = rig.Now;
        Assert.True(failed - silent <= TimeSpan.FromSeconds(46), $"failing after {(failed - silent).TotalSeconds} s");
        await rig.AdvanceAsync(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(50), step: TimeSpan.FromSeconds(5));
        Assert.Empty(rig.Paths.Failing());

        await rig.AdvanceAsync(TimeSpan.FromSeconds(15), step: TimeSpan.FromSeconds(5));
        Assert.Equal(["gate"], rig.Paths.Failing().Select(item => item.CameraId));
    }

    [Fact]
    public async Task Why_a_new_subscription_failed_is_logged_with_the_camera_fault_code_and_no_address_or_login()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);
        camera.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "receiving");

        camera.RefusesPullPoint = true;
        camera.RefusalCode = "ter:TooManySubscriptions";
        camera.Break();
        await rig.AdvanceUntilAsync(
            () => rig.Logs.Logs.Lines.Any(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Information && line.Message.Contains("ter:TooManySubscriptions", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(30),
            step: TimeSpan.FromMilliseconds(500));

        string line = rig.Logs.Logs.Lines.First(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Information && line.Message.Contains("ter:TooManySubscriptions", StringComparison.Ordinal)).Message;
        Assert.Contains("The camera refused a subscription.", line, StringComparison.Ordinal);
        Assert.Contains("failed again while subscribing", line, StringComparison.Ordinal);

        // A try that cannot even connect says so, not that a subscription failed.
        camera.ConnectFails = true;
        await rig.AdvanceUntilAsync(
            () => rig.Logs.Logs.Lines.Any(line => line.Level == Microsoft.Extensions.Logging.LogLevel.Information && line.Message.Contains("failed again while connecting", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(90),
            step: TimeSpan.FromMilliseconds(500));
        foreach (string secret in new[] { Rig.Host, Rig.User, Rig.Password })
        {
            Assert.DoesNotContain(secret, rig.Logs.Logs.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Events_an_earlier_run_left_open_end_when_the_camera_turns_out_to_send_none()
    {
        using var rig = new Rig();
        rig.Logs.Open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "left", EventSeverity.Info, "Gate: motion");
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.HasService = false;

        rig.Watch.Pass();

        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);
        Assert.NotNull(Assert.Single(rig.Events()).EndUtc);
    }

    [Fact]
    public async Task Events_an_earlier_run_left_open_end_at_the_first_failure_of_the_run()
    {
        using var rig = new Rig();
        rig.Logs.Open.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "left", EventSeverity.Info, "Gate: motion");
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ConnectFails = true;

        rig.Watch.Pass();

        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 0);
        Assert.NotNull(Assert.Single(rig.Events()).EndUtc);
    }

    [Fact]
    public async Task The_wait_before_a_new_try_is_spread_by_a_fifth_either_way_and_a_new_loop_starts_after_a_random_wait()
    {
        using var rig = new Rig(new CameraEventOptions { StartSpread = TimeSpan.FromSeconds(5) });
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ConnectFails = true;
        rig.Watch.Pass();
        await Task.Delay(100);
        Assert.Equal(0, camera.Connects);

        await rig.AdvanceUntilAsync(() => camera.Connects >= 6, TimeSpan.FromMinutes(5), step: TimeSpan.FromMilliseconds(250));

        double[] gaps = [.. camera.ConnectTimes.Zip(camera.ConnectTimes.Skip(1), (a, b) => (b - a).TotalSeconds)];
        // Below: never less than four fifths of the wait. Above: room for the loop to be scheduled late on a loaded machine, as the clock is
        // moved by the test meanwhile.
        Assert.InRange(gaps[0], 0.8, 15);
        Assert.InRange(gaps[1], 1.6, 20);
        Assert.InRange(gaps[2], 3.2, 25);
        Assert.InRange(gaps[3], 6.4, 30);
        Assert.InRange(gaps[4], 12.8, 40);
    }

    [Fact]
    public async Task Pulses_that_could_not_be_folded_because_too_many_keys_are_open_are_counted()
    {
        using var rig = new Rig();
        using var readings = new MeterReadings(rig.Meter);
        FakeCamera camera = rig.AddCamera("gate", "Gate", manufacturer: "CameraSim");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        for (int i = 0; i < PulseFolder.MaxOpen + 3; i++)
        {
            camera.Send(Person(rig.Now, objectId: "1", rule: $"zone {i}"));
        }

        await Rig.UntilAsync(() => readings.Sum("bullseye.control.camera_events.dropped") >= 3);
        Assert.Equal(3, readings.Sum("bullseye.control.camera_events.dropped"));
        Assert.Equal(PulseFolder.MaxOpen, rig.Logs.Open.Open().Count);
    }

    [Fact]
    public async Task Camera_events_keep_arriving_while_the_recorder_is_unreachable()
    {
        using var rig = new Rig();
        rig.Media.Down = true;
        var system = new SystemEventWatch(rig.Link, rig.Cameras, rig.Settings, rig.Logs.Open, new OutageRecorder(rig.Link, rig.Logs.Events, rig.Logs.Open, rig.Logs.Time, rig.Logs.Loggers), new Bullseye.Control.Host.Health.CameraHealthPass(new Bullseye.Control.Host.Health.StreamFactsTracker(rig.Logs.Time), rig.Logs.Open, rig.Logs.Time, rig.Logs.Loggers), rig.Logs.Time, rig.Logs.Loggers);
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        rig.Watch.Pass();
        await Rig.UntilAsync(() => camera.Subscribes == 1);

        for (int i = 0; i < 4; i++)
        {
            await rig.Link.SyncOnceAsync(CancellationToken.None);
            rig.Logs.Time.Advance(TimeSpan.FromSeconds(20));
            system.Pass();
        }

        Assert.Contains(rig.Logs.Open.Open(), e => e.Kind == SystemEventKinds.RecorderUnreachable);
        // The loop may be between pulls, waiting on the fake clock for the rest of a second: the clock is driven while the test waits, so
        // what the test waits for never depends on how soon the loop's task was scheduled. The real-time cap is only an upper bound.
        camera.Send(Motion(true, rig.Now));
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().Any(e => e.Kind == CameraEventKinds.Motion), TimeSpan.FromMinutes(5), step: TimeSpan.FromMilliseconds(250));
        camera.Send(Motion(false, rig.Now));
        await rig.AdvanceUntilAsync(() => rig.Logs.Open.Open().All(e => e.Kind != CameraEventKinds.Motion), TimeSpan.FromMinutes(5), step: TimeSpan.FromMilliseconds(250));

        Assert.Single(rig.Events(), e => e.Source == CameraEventSources.ProfileT && e.EndUtc is not null);
    }

    [Fact]
    public async Task A_failing_camera_raises_the_alert_only_after_five_minutes_and_only_if_it_had_worked()
    {
        using var rig = new Rig();
        FakeCamera worked = rig.AddCamera("worked", "Worked");
        FakeCamera never = rig.AddCamera("never", "Never");
        never.ConnectFails = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => worked.Subscribes == 1);
        worked.Send(Motion(true, rig.Now));
        await Rig.UntilAsync(() => rig.Paths.Find("worked")?.State == "receiving");

        worked.ConnectFails = true;
        worked.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("worked")?.State == "failing");
        await rig.AdvanceAsync(TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(30), step: TimeSpan.FromSeconds(10));
        Assert.Empty(rig.Paths.Failing());

        await rig.AdvanceAsync(TimeSpan.FromSeconds(40), step: TimeSpan.FromSeconds(10));
        (string id, _) = Assert.Single(rig.Paths.Failing());
        Assert.Equal("worked", id);

        await rig.AdvanceAsync(TimeSpan.FromMinutes(5), step: TimeSpan.FromSeconds(10));
        Assert.Equal(["worked"], rig.Paths.Failing().Select(item => item.CameraId));

        // The next good pull clears it.
        worked.ConnectFails = false;
        worked.Send(Motion(false, rig.Now));
        await rig.AdvanceUntilAsync(() => rig.Paths.Find("worked")?.State == "receiving", TimeSpan.FromSeconds(60), step: TimeSpan.FromSeconds(2));
        Assert.Empty(rig.Paths.Failing());
        Assert.False(rig.Paths.EverWorked("never"));
    }

    [Fact]
    public void At_most_64_loops_run()
    {
        using var rig = new Rig();
        for (int i = 0; i < 70; i++)
        {
            rig.AddCamera($"cam{i:00}", $"Camera {i}");
        }

        rig.Watch.Pass();
        rig.Watch.Pass();

        Assert.Equal(64, rig.Watch.RunningLoops);
        Assert.Equal(6, Enumerable.Range(0, 70).Count(i => rig.Paths.Find($"cam{i:00}") is { Path: null, State: "blocked" }));
        Assert.Contains("limited number", rig.Paths.Find("cam69")!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_camera_has_one_subscription_however_often_the_cameras_are_looked_at()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");

        for (int i = 0; i < 5; i++)
        {
            rig.Watch.Pass();
        }

        await Rig.UntilAsync(() => camera.Subscribes == 1);
        await rig.AdvanceAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, camera.Subscribes);
        Assert.Equal(1, camera.Connects);
    }

    [Fact]
    public async Task No_log_line_holds_an_address_a_login_or_a_notification_body()
    {
        using var rig = new Rig();
        FakeCamera camera = rig.AddCamera("gate", "Gate");
        camera.ConnectFailureText = $"Could not reach http://{Rig.Host}/onvif/device_service as {Rig.User}:{Rig.Password}";
        camera.ConnectFails = true;
        rig.Watch.Pass();
        await Rig.UntilAsync(() => rig.Paths.Find("gate") is { State: "checking", Reason: not null });

        camera.ConnectFails = false;
        await rig.AdvanceUntilAsync(() => camera.Subscribes == 1, TimeSpan.FromSeconds(5), step: TimeSpan.FromMilliseconds(100));
        camera.Send(new CameraNotification($"tns1:{Rig.TopicMarker}/Thing", rig.Now, PropertyOperation.None, [new("Token", Rig.Marker)], [new("Body", Rig.Marker)]));
        camera.Send(new CameraNotification(MotionTopic, rig.Now, PropertyOperation.Changed, [], [new("IsMotion", Rig.Marker)]), unreadable: 1);
        await Rig.UntilAsync(() => rig.Logs.Open.Open().Count == 1);
        camera.ConnectFails = true;
        camera.Break();
        await Rig.UntilAsync(() => rig.Paths.Find("gate")?.State == "failing");

        string everything = rig.Logs.Logs.Text + string.Join('\n', rig.Events().Select(e => e.Message));
        foreach (string secret in new[] { Rig.Host, Rig.User, Rig.Password, Rig.Marker, Rig.TopicMarker })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.Ordinal);
        }

        Assert.All(rig.Events(), e => Assert.DoesNotContain(e.Data.Values, value => value.Contains(Rig.Marker, StringComparison.Ordinal) || value.Contains(Rig.TopicMarker, StringComparison.Ordinal)));
        Assert.NotEmpty(rig.Logs.Logs.Lines);
    }

    private static CameraNotification Motion(bool on, DateTimeOffset at, PropertyOperation operation = PropertyOperation.Changed) =>
        new(MotionTopic, at, operation, [new("VideoSourceConfigurationToken", "source")], [new("IsMotion", on ? "true" : "false")]);

    private static CameraNotification MotionAlarm(bool on, DateTimeOffset at, PropertyOperation operation = PropertyOperation.Changed) =>
        new("tns1:VideoSource/MotionAlarm", at, operation, [new("Source", "source")], [new("State", on ? "true" : "false")]);

    private static CameraNotification Input(bool on, DateTimeOffset at, PropertyOperation operation = PropertyOperation.Changed) =>
        new("tns1:Device/Trigger/DigitalInput", at, operation, [new("InputToken", "1")], [new("LogicalState", on ? "true" : "false")]);

    private static CameraNotification Status(string topic, string value, PropertyOperation operation, DateTimeOffset at) =>
        new("tns1:" + topic, at, operation, [], [new("Value", value)]);

    private static CameraNotification Person(DateTimeOffset at, string objectId, string? confidence = null, string? rule = null)
    {
        List<KeyValuePair<string, string>> source = [new("VideoSourceConfigurationToken", "source"), new("VideoAnalyticsConfigurationToken", "analytics")];
        if (rule is not null)
        {
            source.Add(new("Rule", rule));
        }

        List<KeyValuePair<string, string>> data = [new("ObjectId", objectId)];
        if (confidence is not null)
        {
            data.Add(new("Likelihood", confidence));
        }

        return new CameraNotification(PersonTopic, at, PropertyOperation.None, source, data);
    }

    /// <summary>What the clock watch will say of a camera's clock, set by hand.</summary>
    private sealed class Offsets : ICameraClockOffsets
    {
        private readonly Dictionary<string, TimeSpan> _offsets = [];

        public void Set(string cameraId, TimeSpan offset) => _offsets[cameraId] = offset;

        public TimeSpan? OffsetOf(string cameraId) => _offsets.TryGetValue(cameraId, out TimeSpan offset) ? offset : null;
    }

    /// <summary>A camera that is not there: it hands out sessions and pull points that answer as the test says.</summary>
    private sealed class FakeCamera(ManualTimeProvider time, string manufacturer)
    {
        private readonly Lock _gate = new();
        private readonly List<CameraNotification> _queue = [];
        private int _unreadable;
        private bool _break;
        private DateTimeOffset _expires = DateTimeOffset.MaxValue;
        private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The pulls and renewals the camera has not yet answered, and the subscriptions the loop has not yet made a first call on.
        private readonly List<Call> _calls = [];

        // In hand from a subscription to the first call on it: the loop is on its way there, and the clock waits for it.
        private readonly Call _firstCall = new();

        public string Manufacturer { get; } = manufacturer;

        public TimeProvider Clock => time;

        public bool HasService { get; set; } = true;

        /// <summary>The ONVIF profiles the camera claims in its scopes; null when it would not say.</summary>
        public IReadOnlyList<string>? Profiles { get; set; }

        public bool RefusesPullPoint { get; set; }

        public bool ConnectFails { get; set; }

        /// <summary>The least a pull is held when nothing comes, whatever timeout it asked for, as some Hikvision firmware does.</summary>
        public TimeSpan HoldAtLeast { get; set; }

        /// <summary>The next renewal fails once, as it does when the camera has dropped the subscription.</summary>
        public bool RenewFailsOnce { get; set; }

        /// <summary>A subscription that is not renewed by its termination time is gone: a pull or a renewal after it is a fault.</summary>
        public bool ExpiresSubscriptions { get; set; }

        /// <summary>How long the camera takes over a renewal; it is done (and the subscription's time checked) at the end of it.</summary>
        public TimeSpan RenewTakes { get; set; }

        /// <summary>The fault code of the renewal <see cref="RenewFailsOnce"/> fails with; null for a fault with none.</summary>
        public string? RenewFaultCode { get; set; }

        /// <summary>How many of the next renewals the camera holds unanswered, as a camera that misses one does.</summary>
        public int SilentRenewals { get; set; }

        /// <summary>How long the camera says each subscription lives, whatever it was asked; null to say nothing and keep what was asked.</summary>
        public TimeSpan? GrantedLife { get; set; }

        /// <summary>The fault code the camera refuses a subscription with (<see cref="RefusesPullPoint"/>).</summary>
        public string? RefusalCode { get; set; }

        /// <summary>The camera answers nothing: a pull and a renewal are held until they are given up.</summary>
        public bool Silent { get; set; }

        /// <summary>The camera's answer to a renewal does not say how long the subscription lives (it still lives <see cref="GrantedLife"/>).</summary>
        public bool RenewSaysNothing { get; set; }

        /// <summary>The next answered renewal says the subscription ends now (a life of zero), once.</summary>
        public bool RenewSaysZeroOnce { get; set; }

        /// <summary>Runs once, when the next pull has been asked for and the camera is about to begin holding it: what else happens at that moment.</summary>
        public Action? BeforeNextHold { get; set; }

        /// <summary>When each renewal was asked for.</summary>
        public List<DateTimeOffset> RenewTimes { get; } = [];

        /// <summary>How many renewals the camera answered.</summary>
        public int RenewsAnswered { get; private set; }

        /// <summary>How many calls came after their subscription had ended.</summary>
        public int Expired { get; private set; }

        public string ConnectFailureText { get; set; } = "Could not reach the camera.";

        public int Connects { get; private set; }

        public List<DateTimeOffset> ConnectTimes { get; } = [];

        public int Subscribes { get; private set; }

        public int Renews { get; private set; }

        public int Unsubscribes { get; private set; }

        public int Syncs { get; private set; }

        public List<string> Calls { get; } = [];

        public List<TimeSpan> PullTimeouts { get; } = [];

        public int Queued
        {
            get
            {
                lock (_gate)
                {
                    return _queue.Count;
                }
            }
        }

        public void Send(CameraNotification notification, int unreadable = 0)
        {
            lock (_gate)
            {
                _queue.Add(notification);
                _unreadable += unreadable;
                _signal.TrySetResult();
            }
        }

        /// <summary>The next pull fails, as one does when the subscription is gone.</summary>
        public void Break()
        {
            lock (_gate)
            {
                _break = true;
                _signal.TrySetResult();
            }
        }

        /// <summary>
        /// True when every pull and renewal in hand is being held by the camera: every answer that fell due has reached the loop, and the loop
        /// has run on with it until it waits again (<see cref="Rig.AdvanceAsync"/> waits for this before the first step and after each one).
        /// </summary>
        public bool Settled
        {
            get
            {
                lock (_gate)
                {
                    return _calls.TrueForAll(call => call.Held);
                }
            }
        }

        /// <summary>
        /// Runs a pull or a renewal, and keeps it as in hand until its answer has been given to the loop. The loop's own await runs on inside the hand-over, so by the time the call leaves <see cref="_calls"/> the loop has taken the
        /// answer (read the time it came, say) and gone on to its next wait.
        /// </summary>
        private Task<T> Answer<T>(Func<Call, Task<T>> call)
        {
            var held = new Call();
            lock (_gate)
            {
                _calls.Add(held);
                _calls.Remove(_firstCall);
            }

            Task<T> inner = call(held);
            var answer = new TaskCompletionSource<T>();
            inner.ContinueWith(
                done =>
                {
                    try
                    {
                        answer.TrySetResult(done.GetAwaiter().GetResult());
                    }
                    catch (OperationCanceledException canceled)
                    {
                        answer.TrySetCanceled(canceled.CancellationToken);
                    }
#pragma warning disable CA1031 // The camera's fault is handed to the loop as it was thrown.
                    catch (Exception error)
#pragma warning restore CA1031
                    {
                        answer.TrySetException(error);
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _calls.Remove(held);
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return answer.Task;
        }

        public Task<ICameraEventSession?> ConnectAsync(CameraEventTarget target, CancellationToken cancellation)
        {
            Connects++;
            ConnectTimes.Add(time.GetUtcNow());
            if (ConnectFails)
            {
                throw new OnvifException(ConnectFailureText) { Failure = OnvifFailure.Unreachable };
            }

            return Task.FromResult<ICameraEventSession?>(HasService ? new Session(this) : null);
        }

        private async Task<PullMessagesResult> PullAsync(Call call, TimeSpan timeout, int limit, CancellationToken cancellation)
        {
            lock (_gate)
            {
                PullTimeouts.Add(timeout);
            }

            if (Silent)
            {
                await call.HoldAsync(Task.Delay(Timeout.InfiniteTimeSpan, time, cancellation)).ConfigureAwait(false);
            }

            while (true)
            {
                Task signal;
                lock (_gate)
                {
                    if (ExpiresSubscriptions && time.GetUtcNow() >= _expires)
                    {
                        Expired++;
                        throw new OnvifException("The subscription has ended.") { Failure = OnvifFailure.Fault };
                    }

                    if (_break)
                    {
                        _break = false;
                        throw new OnvifException("The subscription is gone.") { Failure = OnvifFailure.Fault };
                    }

                    if (_queue.Count > 0 || _unreadable > 0)
                    {
                        List<CameraNotification> taken = [.. _queue.Take(limit)];
                        _queue.RemoveRange(0, taken.Count);
                        int unreadable = _unreadable;
                        _unreadable = 0;
                        return new PullMessagesResult(taken, unreadable);
                    }

                    _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    signal = _signal.Task;
                }

                Action? before = BeforeNextHold;
                BeforeNextHold = null;
                before?.Invoke();
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                Task delay = Task.Delay(timeout > HoldAtLeast ? timeout : HoldAtLeast, time, stop.Token);
                Task done = await call.HoldAsync(signal, delay).ConfigureAwait(false);
                await stop.CancelAsync().ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (done == delay)
                {
                    return new PullMessagesResult([], 0);
                }
            }
        }

        private sealed class Session(FakeCamera camera) : ICameraEventSession
        {
            public string Manufacturer => camera.Manufacturer;

            public IReadOnlyList<string>? Profiles => camera.Profiles;

            public string? RefusalCode => camera.RefusalCode;

            public Task<IEventPullPoint?> SubscribeAsync(TimeSpan termination, CancellationToken cancellation)
            {
                if (camera.RefusesPullPoint)
                {
                    return Task.FromResult<IEventPullPoint?>(null);
                }

                lock (camera._gate)
                {
                    camera._calls.Add(camera._firstCall);
                }

                camera._expires = camera.Clock.GetUtcNow() + (camera.GrantedLife ?? termination);
                camera.Subscribes++;
                return Task.FromResult<IEventPullPoint?>(new Point(camera));
            }

            public void Dispose()
            {
            }
        }

        private sealed class Point(FakeCamera camera) : IEventPullPoint
        {
            public Task<PullMessagesResult> PullAsync(TimeSpan timeout, int limit, CancellationToken cancellation) =>
                camera.Answer(call => camera.PullAsync(call, timeout, limit, cancellation));

            public TimeSpan? Life => camera.GrantedLife;

            public Task<TimeSpan?> RenewAsync(TimeSpan termination, CancellationToken cancellation) =>
                camera.Answer(call => RenewCoreAsync(call, termination, cancellation));

            private async Task<TimeSpan?> RenewCoreAsync(Call call, TimeSpan termination, CancellationToken cancellation)
            {
                camera.Renews++;
                camera.Calls.Add("Renew");
                camera.RenewTimes.Add(camera.Clock.GetUtcNow());
                if (camera.Silent || camera.SilentRenewals > 0)
                {
                    if (camera.SilentRenewals is > 0 and < int.MaxValue)
                    {
                        camera.SilentRenewals--;
                    }

                    await call.HoldAsync(Task.Delay(Timeout.InfiniteTimeSpan, camera.Clock, cancellation)).ConfigureAwait(false);
                }

                if (camera.RenewTakes > TimeSpan.Zero)
                {
                    await call.HoldAsync(Task.Delay(camera.RenewTakes, camera.Clock, cancellation)).ConfigureAwait(false);
                }

                if (camera.RenewFailsOnce)
                {
                    camera.RenewFailsOnce = false;
                    throw new OnvifException("The subscription is gone.") { Failure = OnvifFailure.Fault, FaultCode = camera.RenewFaultCode };
                }

                DateTimeOffset now = camera.Clock.GetUtcNow();
                if (camera.ExpiresSubscriptions && now >= camera._expires)
                {
                    camera.Expired++;
                    throw new OnvifException("The subscription has ended.") { Failure = OnvifFailure.Fault };
                }

                camera._expires = now + (camera.GrantedLife ?? termination);
                camera.RenewsAnswered++;
                if (camera.RenewSaysZeroOnce)
                {
                    camera.RenewSaysZeroOnce = false;
                    return TimeSpan.Zero;
                }

                return camera.RenewSaysNothing ? null : camera.GrantedLife;
            }

            public Task SynchronizeAsync(CancellationToken cancellation)
            {
                camera.Syncs++;
                return Task.CompletedTask;
            }

            public Task UnsubscribeAsync(CancellationToken cancellation)
            {
                lock (camera._gate)
                {
                    camera._calls.Remove(camera._firstCall);
                }

                camera.Unsubscribes++;
                camera.Calls.Add("Unsubscribe");
                return Task.CompletedTask;
            }
        }

        /// <summary>
        /// A call in hand. Whether its answer is due is read from the very waits that hold it, not from a time worked out beside them: a step of
        /// the clock between working out that time and starting the wait would leave an answer due that no wait gives before the next step.
        /// </summary>
        private sealed class Call
        {
            private volatile Task[] _waits = [];

            /// <summary>The camera holds the call: it waits, and nothing it waits for has come yet.</summary>
            public bool Held => _waits is { Length: > 0 } waits && !Array.Exists(waits, wait => wait.IsCompleted);

            public async Task<Task> HoldAsync(params Task[] waits)
            {
                _waits = waits;
                Task done = await Task.WhenAny(waits).ConfigureAwait(false);
                if (done.IsCanceled)
                {
                    await done.ConfigureAwait(false);
                }

                return done;
            }
        }
    }

    private sealed class Rig : IDisposable
    {
        public const string Host = "192.0.2.10";
        public const string User = "userb-the-installer";
        public const string Password = "Zx81-kettle-drum";
        public const string Marker = "MARKER-3f9a1c";
        public const string TopicMarker = "TOPIC-7d2e04";

        private readonly ControlDatabase _control;
        private readonly Dictionary<string, FakeCamera> _fakes = new(StringComparer.Ordinal);

        public Rig(CameraEventOptions? options = null)
        {
            Logs = new LogsHarness();
            Meter = new Meter("Bullseye.Control.CameraEventTests." + Guid.NewGuid().ToString("N"));
            _control = ControlDatabase.Open(Path.Combine(Logs.Directory.Path, ControlDatabase.FileName));
            Cameras = new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), Logs.Time);
            Settings = new SettingsStore(_control, Logs.Time, Meter);
            Media = new FakeMediaCore();
            Link = new MediaLink(Media, _control, Cameras, Settings, Logs.Time, Logs.Loggers, Meter);
            Paths = new CameraEventPaths(Logs.Time);
            Offsets = new Offsets();
            Seen = new SeenKindStore(Logs.Database, Logs.Time);
            Watch = new CameraEventWatch(
                Cameras,
                Logs.Open,
                (target, cancellation) => _fakes[IdOf(target)].ConnectAsync(target, cancellation),
                TopicMaps.Builtin(),
                Offsets,
                Paths,
                options ?? new CameraEventOptions { Jitter = 0, StartSpread = TimeSpan.Zero },
                Logs.Time,
                Logs.Loggers,
                Meter,
                Settings,
                Seen);
        }

        public LogsHarness Logs { get; }

        public Meter Meter { get; }

        public CameraStore Cameras { get; }

        public SettingsStore Settings { get; }

        public SeenKindStore Seen { get; }

        public FakeMediaCore Media { get; }

        public MediaLink Link { get; }

        public CameraEventPaths Paths { get; }

        public Offsets Offsets { get; }

        public CameraEventWatch Watch { get; }

        public DateTimeOffset Now => Logs.Time.GetUtcNow();

        public FakeCamera AddCamera(string id, string name, string manufacturer = "Acme", bool deviceService = true)
        {
            var fake = new FakeCamera(Logs.Time, manufacturer);
            _fakes[id] = fake;
            Cameras.Add(
                new CameraRecord(id, name, manufacturer, "Dome", Host, deviceService ? new Uri($"http://{Host}/onvif/{id}") : null, null, null, Now),
                new CameraSecret(User, Password, new Uri($"rtsp://{Host}/{id}"), null));
            return fake;
        }

        /// <summary>Copies another camera's sealed login onto this camera's row, so this one's login no longer opens.</summary>
        public void SpoilSecret(string id, string from)
        {
            using Microsoft.Data.Sqlite.SqliteConnection connection = _control.Connect();
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE cameras SET secret = (SELECT secret FROM cameras WHERE id = $from) WHERE id = $id;";
            command.Parameters.AddWithValue("$from", from);
            command.Parameters.AddWithValue("$id", id);
            command.ExecuteNonQuery();
        }

        public IReadOnlyList<BoxEvent> Events() => Logs.Events.List(new EventQuery(null, null, null, null, null, null, 1000));

        /// <summary>The camera a target was made for: the path of its device service names it.</summary>
        private static string IdOf(CameraEventTarget target) => target.DeviceService.Segments[^1];

        /// <summary>Waits, in real time and a few milliseconds at a time, until the condition holds; fails after thirty seconds.</summary>
        public static async Task UntilAsync(Func<bool> condition)
        {
            for (int waited = 0; waited < 6000; waited++)
            {
                if (condition())
                {
                    return;
                }

                await Task.Delay(5);
            }

            Assert.True(condition(), "What the test waited for did not happen.");
        }

        /// <summary>
        /// Moves the clock by <paramref name="total"/> in steps, letting the loops run before and between the steps: each step waits until every camera
        /// answer it made due has reached its loop and the loop has gone on to wait again (<see cref="SettleAsync"/>), so a busy machine
        /// cannot have the clock run past an answer the loop has not yet taken.
        /// </summary>
        public async Task AdvanceAsync(TimeSpan total, TimeSpan? step = null)
        {
            await AnsweredAsync();
            TimeSpan each = step ?? TimeSpan.FromSeconds(1);
            for (TimeSpan done = TimeSpan.Zero; done < total; done += each)
            {
                Logs.Time.Advance(each <= total - done ? each : total - done);
                await SettleAsync();
            }
        }

        /// <summary>Moves the clock in steps until the condition holds, at most <paramref name="atMost"/> in all; fails if it never does.</summary>
        public async Task AdvanceUntilAsync(Func<bool> condition, TimeSpan atMost, TimeSpan? step = null)
        {
            await AnsweredAsync();
            TimeSpan each = step ?? TimeSpan.FromSeconds(1);
            for (TimeSpan done = TimeSpan.Zero; done < atMost && !condition(); done += each)
            {
                Logs.Time.Advance(each);
                await SettleAsync();
            }

            await UntilAsync(condition);
        }

        /// <summary>
        /// After a step of the clock: a short yield for the work no camera call stands for (writing events, scanning the list), then a wait,
        /// at most two minutes, until every camera only holds what is not due yet (<see cref="FakeCamera.Settled"/>).
        /// </summary>
        private async Task SettleAsync()
        {
            await Task.Delay(25);
            await AnsweredAsync();
        }

        private async Task AnsweredAsync()
        {
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); !_fakes.Values.All(fake => fake.Settled); await Task.Delay(1))
            {
                Assert.True(waited.Elapsed < TimeSpan.FromMinutes(2), "A camera's answer due by the clock did not reach its loop within two minutes.");
            }
        }

        public void Dispose()
        {
            Watch.StopLoopsAsync().GetAwaiter().GetResult();
            Link.Dispose();
            _control.Dispose();
            Meter.Dispose();
            Logs.Dispose();
        }
    }
}
