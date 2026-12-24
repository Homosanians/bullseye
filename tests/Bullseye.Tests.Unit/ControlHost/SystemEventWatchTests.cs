using System.Diagnostics.Metrics;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The watch against a real media link on a <see cref="FakeMediaCore"/>, a clock the test moves and the real stores on a
/// temporary directory. A pass is run by hand (<see cref="Rig.PassAsync"/>), so nothing races the test.
/// </summary>
public sealed class SystemEventWatchTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_camera_that_sends_nothing_for_the_offline_delay_starts_one_offline_event_dated_when_it_was_last_seen()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();
        DateTimeOffset lastSeen = rig.Now;

        rig.Receiving();
        rig.Advance(TimeSpan.FromSeconds(15));
        await rig.PassAsync();
        Assert.Empty(rig.Open());
        rig.Advance(TimeSpan.FromSeconds(15));
        await rig.PassAsync();
        rig.Advance(TimeSpan.FromSeconds(5));
        await rig.PassAsync();

        BoxEvent offline = Assert.Single(rig.Open());
        Assert.Equal((EventSources.System, SystemEventKinds.CameraOffline, "gate", EventSeverity.Error), (offline.Source, offline.Kind, offline.CameraId, offline.Severity));
        Assert.Equal(lastSeen, offline.StartUtc);
        Assert.Equal("Gate stopped sending video.", offline.Message);
        Assert.Null(offline.EndUtc);
    }

    [Fact]
    public async Task A_camera_that_drops_for_less_than_the_delay_starts_nothing()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();

        rig.Receiving();
        await rig.ForAsync(TimeSpan.FromSeconds(25));
        rig.Receiving("gate");
        await rig.ForAsync(MediaLink.Interval);
        rig.Receiving();
        await rig.ForAsync(TimeSpan.FromSeconds(25));

        Assert.Empty(rig.Open());
        Assert.Empty(rig.Logs.Events.List(new EventQuery(null, null, null, null, null, null, 100)));
    }

    [Fact]
    public async Task A_camera_that_comes_back_ends_its_offline_event_where_it_came_back_once_it_stays_back()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();
        rig.Receiving();
        await rig.ForAsync(Delay);
        Assert.Single(rig.Open());

        await rig.ForAsync(TimeSpan.FromSeconds(15));
        rig.Advance(MediaLink.Interval);
        rig.Receiving("gate");
        await rig.PassAsync();
        DateTimeOffset back = rig.Now;

        // Still open while it may come back within health.merge_within (5 min), then ended where it came back.
        Assert.Single(rig.Open());
        await rig.ForAsync(TimeSpan.FromMinutes(5));

        Assert.Empty(rig.Open());
        BoxEvent ended = Assert.Single(rig.Logs.Events.List(new EventQuery(null, null, null, null, null, null, 100)));
        Assert.Equal(back, ended.EndUtc);
    }

    [Fact]
    public async Task A_camera_override_of_the_delay_is_used_for_that_camera()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.AddCamera("yard", "Yard");
        Assert.True(rig.Settings.UpdateCamera("gate", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "health.stream_down_after": 15 }""")!).IsSaved);
        rig.Receiving("gate", "yard");
        await rig.PassAsync();

        rig.Receiving();
        await rig.ForAsync(TimeSpan.FromSeconds(20));

        BoxEvent offline = Assert.Single(rig.Open());
        Assert.Equal("gate", offline.CameraId);

        // The global delay applies to the yard, whose own is not set.
        await rig.ForAsync(TimeSpan.FromSeconds(40));
        Assert.Equal(["gate", "yard"], rig.Open().Select(e => e.CameraId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task When_the_recorder_does_not_answer_one_event_is_raised_not_one_per_camera()
    {
        using var rig = new Rig();
        foreach (string id in new[] { "gate", "yard", "shed" })
        {
            rig.AddCamera(id, id);
        }

        rig.Receiving("gate", "yard", "shed");
        await rig.PassAsync();

        rig.Media.Down = true;
        for (int pass = 0; pass < 60; pass++)
        {
            rig.Advance(TimeSpan.FromSeconds(5));
            await rig.PassAsync();
        }

        BoxEvent only = Assert.Single(rig.Open());
        Assert.Equal((SystemEventKinds.RecorderUnreachable, (string?)null, EventSeverity.Error), (only.Kind, only.CameraId, only.Severity));
        Assert.Equal("The recorder process does not answer.", only.Message);
    }

    [Fact]
    public async Task The_recorder_event_waits_for_a_minute_of_silence()
    {
        using var rig = new Rig();
        rig.Receiving();
        await rig.PassAsync();

        rig.Media.Down = true;
        await rig.PassAsync();
        rig.Advance(TimeSpan.FromSeconds(45));
        await rig.PassAsync();
        Assert.Empty(rig.Open());

        rig.Advance(TimeSpan.FromSeconds(20));
        await rig.PassAsync();
        Assert.Single(rig.Open());

        rig.Media.Down = false;
        await rig.PassAsync();
        Assert.Empty(rig.Open());
    }

    [Fact]
    public async Task A_start_whose_recorder_takes_65_s_to_answer_records_the_event_quiet_and_notifies_nobody()
    {
        // Found on the box, 2026-11-05: after an update the recorder takes about 65 s to answer. A planned restart of our own processes is
        // recorded, marked quiet, and told to no one (as a quiet bullseye_offline).
        using var rig = new Rig();
        rig.Media.Down = true;
        for (int pass = 0; pass < 13; pass++)
        {
            await rig.PassAsync();
            rig.Advance(TimeSpan.FromSeconds(5));
        }

        BoxEvent started = Assert.Single(rig.Open());
        Assert.Equal(SystemEventKinds.RecorderUnreachable, started.Kind);
        Assert.Equal("true", started.Data.GetValueOrDefault(OutageData.Quiet));
        Assert.Null(Bullseye.Control.Domain.Notifications.NotificationRules.TriggerOf(new EventChange(started, EventPhase.Started)));

        rig.Media.Down = false;
        await rig.PassAsync();
        Assert.Empty(rig.Open());
    }

    [Fact]
    public async Task A_start_whose_recorder_never_answers_is_told_once_the_planned_start_is_past()
    {
        using var rig = new Rig();
        rig.Media.Down = true;
        while (rig.Now - rig.Started < SystemEventWatch.PlannedStartLimit + TimeSpan.FromSeconds(10))
        {
            await rig.PassAsync();
            rig.Advance(TimeSpan.FromSeconds(5));
        }

        BoxEvent loud = Assert.Single(rig.Open());
        Assert.Equal(SystemEventKinds.RecorderUnreachable, loud.Kind);
        Assert.False(loud.Data.ContainsKey(OutageData.Quiet));
        Assert.Equal(Bullseye.Control.Domain.Notifications.NotificationTriggers.RecorderUnreachable,
            Bullseye.Control.Domain.Notifications.NotificationRules.TriggerOf(new EventChange(loud, EventPhase.Started)));
        BoxEvent quiet = Assert.Single(rig.Logs.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.RecorderUnreachable, null, null, 10)),
            e => e.Data.ContainsKey(OutageData.Quiet));
        Assert.NotNull(quiet.EndUtc);
    }

    [Fact]
    public async Task A_wall_clock_stepped_back_at_boot_does_not_stretch_the_planned_start()
    {
        // The planned start is timed on the monotonic clock, so an NTP step back right after boot cannot keep the recorder quiet.
        using var rig = new Rig();
        rig.Logs.Time.StepWallClock(TimeSpan.FromHours(-1));
        rig.Media.Down = true;
        TimeSpan waited = TimeSpan.Zero;
        while (waited < SystemEventWatch.PlannedStartLimit + TimeSpan.FromSeconds(10))
        {
            await rig.PassAsync();
            rig.Advance(TimeSpan.FromSeconds(5));
            waited += TimeSpan.FromSeconds(5);
        }

        BoxEvent loud = Assert.Single(rig.Open());
        Assert.False(loud.Data.ContainsKey(OutageData.Quiet));
    }

    [Fact]
    public async Task A_recorder_that_stops_answering_after_it_answered_once_is_told_as_before()
    {
        using var rig = new Rig();
        rig.Receiving();
        await rig.PassAsync();
        rig.Media.Down = true;
        for (int pass = 0; pass < 14; pass++)
        {
            rig.Advance(TimeSpan.FromSeconds(5));
            await rig.PassAsync();
        }

        BoxEvent loud = Assert.Single(rig.Open());
        Assert.False(loud.Data.ContainsKey(OutageData.Quiet));
    }

    [Fact]
    public async Task After_the_recorder_comes_back_cameras_get_a_fresh_delay_before_counting_as_offline()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.AddCamera("yard", "Yard");
        rig.Receiving("gate", "yard");
        await rig.PassAsync();
        await rig.ForAsync(TimeSpan.FromSeconds(10));

        // The recorder goes away for 5 minutes, and no frame is counted meanwhile.
        rig.Receiving();
        rig.Media.Down = true;
        await rig.PassAsync();
        rig.Advance(TimeSpan.FromMinutes(5));
        await rig.PassAsync();
        Assert.Single(rig.Open());

        // It answers again, but its streams are still connecting.
        rig.Media.Down = false;
        rig.Receiving();
        await rig.PassAsync();
        Assert.Empty(rig.Open());
        await rig.ForAsync(TimeSpan.FromSeconds(25));
        Assert.Empty(rig.Open());

        await rig.ForAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["gate", "yard"], rig.Open().Select(e => e.CameraId).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task No_camera_is_judged_while_the_recorder_is_silent_even_before_its_event_is_raised()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        Assert.True(rig.Settings.UpdateCamera("gate", JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "health.stream_down_after": 10 }""")!).IsSaved);
        rig.Receiving("gate");
        await rig.PassAsync();

        // What the media core last said was "receiving"; the silence is shorter than the grace but longer than the camera's delay.
        rig.Media.Down = true;
        rig.Receiving();
        for (int pass = 0; pass < 8; pass++)
        {
            rig.Advance(TimeSpan.FromSeconds(5));
            await rig.PassAsync();
        }

        Assert.Empty(rig.Open());
    }

    [Fact]
    public async Task A_fixed_size_over_the_disk_when_saved_opens_no_storage_problem_and_one_that_fit_does()
    {
        // The warning is for a saved size the disk later cannot hold, not one that was over when saved.
        using var rig = new Rig();
        rig.Settings.UpdateGlobal(new Dictionary<string, JsonElement> { [SettingPaths.SpaceLimitBytes] = JsonSerializer.SerializeToElement(512_000_000_000L) });
        rig.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 508_700_000_000, UsedBytes = 508_700_000_000, FilesystemBytes = 508_700_000_000, LimitCapped = true };
        rig.Media.Status.Alerts.Add(new Wire.Alert { Kind = AlertKinds.RetentionLimitUnreachable, Severity = Wire.AlertSeverity.Warning, Message = "Over when saved." });
        await rig.PassAsync();
        Assert.Empty(rig.Open());

        rig.Settings.UpdateGlobal(new Dictionary<string, JsonElement> { [SettingPaths.SpaceLimitBytes] = JsonSerializer.SerializeToElement(500_000_000_000L) }, spaceLimitHolds: 508_700_000_000);
        rig.Media.Status.Storage.FilesystemBytes = 450_000_000_000;
        await rig.PassAsync();

        BoxEvent problem = Assert.Single(rig.Open());
        Assert.Equal((SystemEventKinds.StorageProblem, "Over when saved."), (problem.Kind, problem.Message));
    }

    [Fact]
    public async Task A_media_core_storage_alert_opens_a_storage_problem_and_its_end_closes_it()
    {
        using var rig = new Rig();
        rig.Media.Status.Alerts.Add(new Wire.Alert { Kind = "disk-too-slow", Severity = Wire.AlertSeverity.Warning, Message = "The disk is too slow for the cameras." });
        rig.Media.Status.Alerts.Add(new Wire.Alert { Kind = "retention-short-history", Severity = Wire.AlertSeverity.Warning, Message = "Not a storage problem." });
        await rig.PassAsync();

        BoxEvent problem = Assert.Single(rig.Open());
        Assert.Equal((SystemEventKinds.StorageProblem, (string?)null, EventSeverity.Warning, "The disk is too slow for the cameras."), (problem.Kind, problem.CameraId, problem.Severity, problem.Message));

        rig.Media.Status.Alerts[0].Severity = Wire.AlertSeverity.Error;
        await rig.PassAsync();
        Assert.Equal(EventSeverity.Error, Assert.Single(rig.Open()).Severity);

        rig.Media.Status.Alerts.Clear();
        await rig.PassAsync();
        Assert.Empty(rig.Open());
        Assert.NotNull(Assert.Single(rig.Logs.Events.List(new EventQuery(null, null, null, null, null, null, 100))).EndUtc);
    }

    [Fact]
    public async Task An_offline_event_left_open_by_a_restart_is_closed_when_the_camera_is_seen()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();
        rig.Receiving();
        await rig.ForAsync(Delay);
        Assert.Single(rig.Open());

        // A new process: the open events are read back from the log, and the cameras are all "seen now".
        using Rig restarted = rig.Restart();
        Assert.Single(restarted.Open());
        restarted.Receiving();
        await restarted.PassAsync();
        Assert.Single(restarted.Open());
        restarted.Receiving("gate");
        await restarted.PassAsync();
        await restarted.PassAsync();
        await restarted.ForAsync(TimeSpan.FromMinutes(5));

        Assert.Empty(restarted.Open());
        Assert.NotNull(Assert.Single(restarted.Logs.Events.List(new EventQuery(null, null, null, null, null, null, 100))).EndUtc);
    }

    [Fact]
    public async Task A_deleted_camera_has_its_open_event_closed()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();
        rig.Receiving();
        await rig.ForAsync(Delay);
        Assert.Single(rig.Open());

        rig.Cameras.Delete("gate");
        await rig.PassAsync();

        Assert.Empty(rig.Open());
    }

    [Fact]
    public async Task A_renamed_camera_updates_the_message_of_its_open_event()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();
        rig.Receiving();
        await rig.ForAsync(Delay);

        Assert.True(rig.Cameras.Rename("gate", "Front gate"));
        await rig.PassAsync();

        Assert.Equal("Front gate stopped sending video.", Assert.Single(rig.Open()).Message);
    }

    [Fact]
    public async Task No_event_message_holds_an_address()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.PassAsync();
        rig.Receiving();
        await rig.ForAsync(Delay);
        rig.Media.Down = true;
        rig.Advance(TimeSpan.FromMinutes(2));
        await rig.PassAsync();
        rig.Advance(TimeSpan.FromMinutes(2));
        await rig.PassAsync();

        Assert.NotEmpty(rig.Open());
        Assert.All(rig.Logs.Events.List(new EventQuery(null, null, null, null, null, null, 100)), e => Assert.DoesNotContain("192.0.2.", e.Message, StringComparison.Ordinal));
        Assert.DoesNotContain("192.0.2.", rig.Logs.Logs.Text, StringComparison.Ordinal);
    }

    private static readonly string[] Seven = ["c1", "c2", "c3", "c4", "c5", "c6", "c7"];

    /// <summary>Seven cameras, each receiving, past the start's settling time so cameras that go down together may make a group.</summary>
    private static async Task<Rig> SevenSettledAsync()
    {
        var rig = new Rig();
        foreach (string id in Seven)
        {
            rig.AddCamera(id, id.ToUpperInvariant());
        }

        rig.Receiving(Seven);
        await rig.ForAsync(SystemEventWatch.PlannedStartLimit + TimeSpan.FromMinutes(1));
        Assert.Empty(rig.Open());
        return rig;
    }

    private static IReadOnlyList<BoxEvent> Ever(Rig rig, string kind) =>
        [.. rig.Logs.Events.List(new EventQuery(null, null, null, null, null, null, 500)).Where(e => e.Kind == kind)];

    [Fact]
    public async Task A_stalled_media_link_that_keeps_an_old_status_makes_no_camera_offline_and_no_group()
    {
        // Production, 2026-11-29: the server stalled; the media link's pass did not publish a new status for some 40 s while the
        // recorder kept every stream's frames rising. The watch kept judging the old status, and all seven cameras went "offline".
        using Rig rig = await SevenSettledAsync();
        for (int pass = 0; pass < 8; pass++)
        {
            rig.Advance(MediaLink.Interval);
            rig.Watch.Pass();
        }

        await rig.ForAsync(TimeSpan.FromMinutes(2));

        Assert.Empty(Ever(rig, SystemEventKinds.CameraOffline));
        Assert.Empty(Ever(rig, SystemEventKinds.CamerasDownTogether));
        Assert.Contains("no fresh status from the recorder", rig.Logs.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_status_that_stays_stale_past_the_recorder_grace_raises_one_recorder_event_and_no_camera_offline()
    {
        // Seven cameras really stop, and the media link never publishes a new status: health may not stay silent for good.
        using Rig rig = await SevenSettledAsync();
        rig.Receiving();
        for (TimeSpan spent = TimeSpan.Zero; spent < TimeSpan.FromMinutes(10); spent += MediaLink.Interval)
        {
            rig.Advance(MediaLink.Interval);
            rig.Watch.Pass();
        }

        BoxEvent recorder = Assert.Single(rig.Open());
        Assert.Equal(SystemEventKinds.RecorderUnreachable, recorder.Kind);
        Assert.Empty(Ever(rig, SystemEventKinds.CameraOffline));

        // The link publishes again: the recorder event ends, and the cameras get a fresh delay before they count as offline.
        await rig.ForAsync(TimeSpan.FromSeconds(25));
        Assert.Empty(Ever(rig, SystemEventKinds.CameraOffline));
        Assert.Empty(rig.Open());
        await rig.ForAsync(TimeSpan.FromMinutes(2));
        Assert.Equal(7, rig.Open().Count(e => e.Kind == SystemEventKinds.CameraOffline));
    }

    [Fact]
    public async Task A_watch_that_wakes_from_a_freeze_gives_the_link_a_tick_before_it_calls_the_recorder_silent()
    {
        // The whole process froze for 70 s: the watch's pass runs before the media link's read returns. Its own freeze is not the recorder's.
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.ForAsync(TimeSpan.FromMinutes(1));

        rig.Advance(TimeSpan.FromSeconds(70));
        rig.Watch.Pass();
        Assert.Empty(rig.Open());

        await rig.ForAsync(TimeSpan.FromMinutes(1));
        Assert.Empty(rig.Open());
        Assert.Empty(Ever(rig, SystemEventKinds.RecorderUnreachable));
    }

    [Fact]
    public async Task A_status_stale_past_the_grace_says_so_in_its_own_words()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.ForAsync(TimeSpan.FromMinutes(1));
        for (TimeSpan spent = TimeSpan.Zero; spent < TimeSpan.FromMinutes(3); spent += MediaLink.Interval)
        {
            rig.Advance(MediaLink.Interval);
            rig.Watch.Pass();
        }

        BoxEvent recorder = Assert.Single(rig.Open());
        Assert.Equal((SystemEventKinds.RecorderUnreachable, "The recorder has given no fresh status for over a minute."), (recorder.Kind, recorder.Message));
    }

    [Fact]
    public async Task A_camera_that_really_dies_during_a_stall_still_goes_offline_after_it()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.ForAsync(TimeSpan.FromSeconds(20));

        // It dies as the link stalls for 40 s; nothing is judged meanwhile.
        rig.Receiving();
        for (int pass = 0; pass < 8; pass++)
        {
            rig.Advance(MediaLink.Interval);
            rig.Watch.Pass();
        }

        Assert.Empty(rig.Open());
        await rig.ForAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(SystemEventKinds.CameraOffline, Assert.Single(rig.Open()).Kind);
    }

    [Fact]
    public async Task Lost_footage_of_an_open_problem_keeps_counting_while_the_status_is_stale()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.ForAsync(TimeSpan.FromSeconds(20));
        rig.Receiving();
        await rig.ForAsync(Delay);
        DateTimeOffset opened = rig.Now;
        Assert.Single(rig.Open());

        await rig.ForAsync(TimeSpan.FromMinutes(1));
        for (int pass = 0; pass < 8; pass++)
        {
            rig.Advance(MediaLink.Interval);
            rig.Watch.Pass();
        }

        await rig.ForAsync(TimeSpan.FromMinutes(1));
        DateTimeOffset lastDark = rig.Now;

        // Back: clearing writes what it lost, the stale 40 s included.
        rig.Receiving("gate");
        await rig.ForAsync(MediaLink.Interval);
        long lost = long.Parse(Assert.Single(rig.Open()).Data[HealthData.LostSeconds], System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(lost >= (lastDark - opened).TotalSeconds - 10, $"lost {lost} s of {(lastDark - opened).TotalSeconds} s dark");
    }

    [Fact]
    public async Task A_late_health_pass_is_logged_once_as_it_starts_and_once_as_it_clears()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.ForAsync(TimeSpan.FromSeconds(20));
        for (int pass = 0; pass < 3; pass++)
        {
            rig.Advance(TimeSpan.FromSeconds(20));
            await rig.PassAsync();
        }

        await rig.ForAsync(TimeSpan.FromSeconds(20));

        // One log line each (a line holds its message twice: as said and as its format).
        string[] lines = rig.Logs.Logs.Text.Split('\n');
        Assert.Single(lines, line => line.Contains("The health pass ran late", StringComparison.Ordinal));
        Assert.Single(lines, line => line.Contains("The health pass runs on time again", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Guard_a_stream_whose_counters_stop_while_status_reads_are_fresh_goes_down_at_the_delay()
    {
        using var rig = new Rig();
        rig.AddCamera("gate", "Gate");
        rig.Receiving("gate");
        await rig.ForAsync(TimeSpan.FromSeconds(20));

        rig.Receiving();
        await rig.ForAsync(Delay - MediaLink.Interval);
        Assert.Empty(rig.Open());
        await rig.ForAsync(MediaLink.Interval);

        Assert.Equal(SystemEventKinds.CameraOffline, Assert.Single(rig.Open()).Kind);
    }

    [Fact]
    public async Task Guard_cameras_that_really_go_down_together_while_status_reads_are_fresh_still_make_one_group()
    {
        using Rig rig = await SevenSettledAsync();
        rig.Receiving();
        await rig.ForAsync(TimeSpan.FromMinutes(2));

        BoxEvent group = Assert.Single(Ever(rig, SystemEventKinds.CamerasDownTogether));
        Assert.Null(group.EndUtc);
        Assert.Equal(string.Join(",", Seven), group.Data[HealthData.Members]);
        Assert.Equal(7, Ever(rig, SystemEventKinds.CameraOffline).Count);
        Assert.All(Ever(rig, SystemEventKinds.CameraOffline), offline => Assert.False(offline.Data.ContainsKey(HealthData.Told)));
    }

    [Fact]
    public async Task The_host_runs_the_watch_on_its_own_every_five_seconds_of_the_clock()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddHostedService<LogServices>());
        MediaLinkTests.AddCamera(host, "gate");
        OpenEvents open = host.Services.GetRequiredService<OpenEvents>();

        // Its streams never receive: after the delay the host's own watch says so, with nobody calling it. Each five seconds of the
        // clock is one pass of the watch, and the test goes on when that pass is over and the media core's own read has kept up with
        // the clock: a clock that runs ahead of the reads makes it a media core that does not answer.
        SystemEventWatch watch = host.Services.GetRequiredService<SystemEventWatch>();
        await ClockRig.UntilAsync(() => host.Link.Snapshot is { Reachable: true, Status: not null });
        for (int pass = 0; pass < 40 && open.Open().Count == 0; pass++)
        {
            var passed = new TaskCompletionSource();
            watch.Passed = () => passed.TrySetResult();
            host.Time.Advance(MediaLink.Interval);
            await passed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await ClockRig.UntilAsync(() => host.Time.GetElapsedTime(host.Link.Snapshot.StatusReadAt) <= MediaLink.Interval);
        }

        BoxEvent offline = Assert.Single(open.Open());
        Assert.Equal((SystemEventKinds.CameraOffline, "gate"), (offline.Kind, offline.CameraId));
        Assert.Contains("gate", offline.Message, StringComparison.Ordinal);
    }

    /// <summary>The control side and the log side of a box with a fake media core, on one temporary directory.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly Meter _meter = new("Bullseye.Control");
        private readonly ControlDatabase _control;
        private readonly bool _ownsLogs;

        public Rig()
        {
            Logs = new LogsHarness();
            _ownsLogs = true;
            _control = ControlDatabase.Open(Path.Combine(Logs.Directory.Path, ControlDatabase.FileName));
            Cameras = new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), Logs.Time);
            Settings = new SettingsStore(_control, Logs.Time, _meter);
            Media = new FakeMediaCore();
            Link = new MediaLink(Media, _control, Cameras, Settings, Logs.Time, Logs.Loggers, _meter);
            Watch = new SystemEventWatch(Link, Cameras, Settings, Logs.Open, new OutageRecorder(Link, Logs.Events, Logs.Open, Logs.Time, Logs.Loggers), new CameraHealthPass(new StreamFactsTracker(Logs.Time), Logs.Open, Logs.Time, Logs.Loggers), Logs.Time, Logs.Loggers);
            Started = Logs.Time.GetUtcNow();
        }

        private Rig(Rig before)
        {
            // The same directory and databases, a new process: nothing is carried over in memory but the files.
            Logs = before.Logs;
            _ownsLogs = false;
            _control = before._control;
            Cameras = before.Cameras;
            Settings = before.Settings;
            Media = before.Media;
            Link = before.Link;
            var reopened = new OpenEvents(Logs.Events, Logs.Bus, Logs.Time, Logs.Loggers);
            Reopened = reopened;
            Watch = new SystemEventWatch(Link, Cameras, Settings, reopened, new OutageRecorder(Link, Logs.Events, reopened, Logs.Time, Logs.Loggers), new CameraHealthPass(new StreamFactsTracker(Logs.Time), reopened, Logs.Time, Logs.Loggers), Logs.Time, Logs.Loggers);
            Started = Logs.Time.GetUtcNow();
        }

        public LogsHarness Logs { get; }

        public CameraStore Cameras { get; }

        public SettingsStore Settings { get; }

        public FakeMediaCore Media { get; }

        public MediaLink Link { get; }

        public SystemEventWatch Watch { get; }

        public DateTimeOffset Now => Logs.Time.GetUtcNow();

        /// <summary>When this process (the watch) started.</summary>
        public DateTimeOffset Started { get; }

        private OpenEvents? Reopened { get; }

        public Rig Restart() => new(this);

        public IReadOnlyList<BoxEvent> Open() => (Reopened ?? Logs.Open).Open();

        public void AddCamera(string id, string name) =>
            Cameras.Add(
                new CameraRecord(id, name, "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, Now),
                new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://192.0.2.10/{id}"), null));

        /// <summary>
        /// The streams the media core says are receiving: exactly these cameras', and the rest are connecting. A receiving stream has
        /// frames arriving: its counter rises before every pass, and the others' stay as they were.
        /// </summary>
        public void Receiving(params string[] receiving)
        {
            Dictionary<string, long> frames = Media.Status.Streams.ToDictionary(stream => stream.CameraId, stream => stream.FramesReceived, StringComparer.Ordinal);
            Media.Status.Streams.Clear();
            foreach (CameraRecord camera in Cameras.List())
            {
                Media.Status.Streams.Add(new Wire.StreamStatus
                {
                    CameraId = camera.Id,
                    Role = Wire.StreamRole.Main,
                    State = receiving.Contains(camera.Id) ? Wire.StreamStatusState.Receiving : Wire.StreamStatusState.Connecting,
                    FramesReceived = frames.GetValueOrDefault(camera.Id, 100),
                });
            }
        }

        public void Advance(TimeSpan by) => Logs.Time.Advance(by);

        /// <summary>A pass every 5 s for <paramref name="span"/>.</summary>
        public async Task ForAsync(TimeSpan span)
        {
            for (TimeSpan spent = TimeSpan.Zero; spent < span; spent += MediaLink.Interval)
            {
                Advance(MediaLink.Interval);
                await PassAsync();
            }
        }

        public async Task PassAsync()
        {
            foreach (Wire.StreamStatus stream in Media.Status.Streams.Where(stream => stream.State == Wire.StreamStatusState.Receiving))
            {
                stream.FramesReceived += 125;
            }

            await Link.SyncOnceAsync(CancellationToken.None);
            Watch.Pass();
        }

        public void Dispose()
        {
            if (_ownsLogs)
            {
                Link.Dispose();
                _control.Dispose();
                _meter.Dispose();
                Logs.Dispose();
            }
        }
    }
}
