using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Time;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Time;
using Bullseye.Tools.CameraSim.Onvif;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The watch over the cameras' clocks, against simulated cameras that keep the time of the host's clock, so the 30 s window of their
/// digest login is really in play. A pass is run by hand; the clock services are not running.
/// </summary>
public sealed class CameraClockWatchTests
{
    private const int Port = 8581;
    private const string Berlin = "Europe/Berlin";

    private static readonly SettingsLayer InBerlin = new() { TimeZone = Berlin };

    private static SimulatedCamera Behind(int seconds, bool refuses = false) =>
        SimulatedCamera.Cam1 with { ClockOffset = TimeSpan.FromSeconds(seconds), RefuseClockSet = refuses };

    /// <summary>An offline that opens at <paramref name="at"/>; its video was last seen <paramref name="lastSeen"/>, by default the default <c>health.stream_down_after</c> (60 s) before.</summary>
    private static EventChange OfflineStarted(string camera, DateTimeOffset at, DateTimeOffset? lastSeen = null) => new(
        new BoxEvent("e1", EventSources.System, SystemEventKinds.CameraOffline, camera, EventSeverity.Warning, lastSeen ?? at.AddMinutes(-1), null, "Gate stopped sending video.", new Dictionary<string, string>()),
        EventPhase.Started);

    /// <summary>Past the window after a write that read back: the default <c>health.stream_down_after</c> (60 s) and the slack.</summary>
    private static readonly TimeSpan PastWindow = TimeSpan.FromSeconds(61) + CameraClockWatch.OfflineSlack;

    private static EventChange OfflineEnded(string camera, DateTimeOffset at) => new(
        new BoxEvent("e1", EventSources.System, SystemEventKinds.CameraOffline, camera, EventSeverity.Warning, at.AddMinutes(-3), at, "Gate stopped sending video.", new Dictionary<string, string>()),
        EventPhase.Ended);

    [Fact]
    public async Task A_new_camera_is_set_from_the_box_at_adoption_and_read_back()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(InBerlin);
        OnvifResponder sim = rig.Simulate(Behind(12), Port);

        // The first set happens before the camera is stored, as the adoption does it.
        await rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        rig.AddCamera("gate", "Gate", Behind(12), Port);

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockSyncMode.Box, ClockState.InSync, (TimeSpan?)TimeSpan.Zero, "posix-rule"), (status.Mode, status.State, status.Offset, status.ZoneTakenAs));
        Assert.Equal(rig.Time.GetUtcNow(), status.LastSetAt);
        Assert.Equal(TimeSpan.Zero, sim.CameraClock.Offset);
        Assert.Equal(("Manual", "CET-1CEST,M3.5.0,M10.5.0/3", true), (sim.CameraClock.DateTimeType, sim.CameraClock.TimeZone, sim.CameraClock.DaylightSavings));
        Assert.Single(rig.Writes);

        // The next pass finds nothing due: the camera was set a moment ago.
        await rig.PassAsync();
        Assert.Single(rig.Writes);
    }

    [Fact]
    public async Task A_change_of_clock_sync_made_before_the_first_pass_after_adoption_is_measured_at_that_pass()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        OnvifResponder sim = rig.Simulate(Behind(12), Port);
        await rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        Assert.Equal(ClockState.InSync, rig.Watch.StatusOf("gate")!.State);

        // The camera goes out and the mode is set to off before the watch's first tick has seen the camera.
        sim.CameraClock.Offset = TimeSpan.FromSeconds(12);
        rig.SetCamera("gate", new SettingsLayer { ClockSync = ClockSyncMode.Off });
        await rig.PassAsync();

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockSyncMode.Off, ClockState.Drifting, (TimeSpan?)TimeSpan.FromSeconds(12)), (status.Mode, status.State, status.Offset));
        Assert.Single(rig.Writes);
    }

    [Fact]
    public async Task A_new_camera_in_mode_off_is_read_at_adoption_and_nothing_is_written_to_it()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        OnvifResponder sim = rig.Simulate(Behind(12), Port);

        await rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        rig.AddCamera("gate", "Gate", Behind(12), Port);

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Empty(rig.Writes);
        Assert.Equal(TimeSpan.FromSeconds(12), sim.CameraClock.Offset);
        Assert.Equal((ClockSyncMode.Off, ClockState.Drifting, (DateTimeOffset?)null), (status.Mode, status.State, status.LastSetAt));
    }

    [Fact]
    public async Task A_camera_that_refuses_at_adoption_does_not_stop_it_and_the_alert_follows()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        rig.Simulate(Behind(12, refuses: true), Port);

        await rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        rig.AddCamera("gate", "Gate", Behind(12, refuses: true), Port);

        Assert.Equal(ClockState.Refused, rig.Watch.StatusOf("gate")!.State);
        Assert.Single(await rig.AlertsAsync("camera-clock-refused"));
    }

    [Fact]
    public async Task A_camera_that_does_not_answer_at_adoption_is_adopted_and_the_wait_is_bounded()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.Simulate(Behind(0), Port);
        rig.Silence(Port);

        await rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        rig.AddCamera("gate", "Gate", Behind(0), Port);

        Assert.Equal(ClockState.Unknown, rig.Watch.StatusOf("gate")!.State);
        Assert.Empty(rig.Writes);
    }

    [Fact]
    public async Task The_set_repeats_every_hour_and_not_more_often()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(0), Port);

        await rig.PassAsync();
        Assert.Single(rig.Writes);

        for (int minute = 10; minute < 60; minute += 10)
        {
            rig.Time.Advance(TimeSpan.FromMinutes(10));
            await rig.PassAsync();
        }

        Assert.Single(rig.Writes);

        rig.Time.Advance(TimeSpan.FromMinutes(10));
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);

        rig.Time.Advance(TimeSpan.FromMinutes(10));
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);
    }

    [Fact]
    public async Task A_camera_coming_back_from_offline_is_set_again_five_seconds_later()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(0), Port);
        await rig.PassAsync();
        Assert.Single(rig.Writes);

        // The camera lost its time while it was away.
        sim.CameraClock.Offset = TimeSpan.FromSeconds(7);
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);

        await rig.PassAsync();
        rig.Time.Advance(TimeSpan.FromSeconds(4));
        await rig.PassAsync();
        Assert.Single(rig.Writes);

        rig.Time.Advance(TimeSpan.FromSeconds(1));
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);
        Assert.Equal(TimeSpan.Zero, sim.CameraClock.Offset);
    }

    [Fact]
    public async Task A_camera_12_seconds_out_raises_one_drift_alert_and_a_sync_clears_it()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.SetCamera("gate", new SettingsLayer { ClockSync = ClockSyncMode.Off });

        await rig.PassAsync();
        rig.Time.Advance(TimeSpan.FromMinutes(10));
        await rig.PassAsync();

        CameraClockStatus drifting = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.Drifting, (TimeSpan?)TimeSpan.FromSeconds(12)), (drifting.State, drifting.Offset));
        JsonElement alert = Assert.Single(await rig.AlertsAsync("camera-clock-drift"));
        Assert.Equal("gate", alert.GetProperty("cameraId").GetString());
        Assert.Equal("warning", alert.GetProperty("severity").GetString());
        Assert.Contains("Gate", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("12 seconds ahead of the server's", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Empty(rig.Writes);

        rig.SetCamera("gate", new SettingsLayer { ClockSync = ClockSyncMode.Box });
        await rig.PassAsync();

        Assert.Equal(ClockState.InSync, rig.Watch.StatusOf("gate")!.State);
        Assert.Empty(await rig.AlertsAsync("camera-clock-drift", "camera-clock-refused"));
    }

    [Fact]
    public async Task A_clock_exactly_five_seconds_out_raises_nothing_and_six_seconds_does()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(5), Port);

        await rig.PassAsync();
        Assert.Equal(ClockState.InSync, rig.Watch.StatusOf("gate")!.State);
        Assert.Empty(await rig.AlertsAsync("camera-clock-drift"));

        sim.CameraClock.Offset = TimeSpan.FromSeconds(-6);
        rig.Time.Advance(TimeSpan.FromMinutes(10));
        await rig.PassAsync();

        Assert.Equal(ClockState.Drifting, rig.Watch.StatusOf("gate")!.State);
        JsonElement alert = Assert.Single(await rig.AlertsAsync("camera-clock-drift"));
        Assert.Contains("6 seconds behind the server's", alert.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_that_refuses_raises_one_refused_alert_naming_the_reason_in_fixed_words()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(12, refuses: true), Port);

        await rig.PassAsync();
        rig.Time.Advance(TimeSpan.FromMinutes(10));
        await rig.PassAsync();

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.Refused, ClockProblems.LoginNotAllowed), (status.State, status.Problem));
        JsonElement alert = Assert.Single(await rig.AlertsAsync("camera-clock-refused"));
        string message = alert.GetProperty("message").GetString()!;
        Assert.Contains("Gate", message, StringComparison.Ordinal);
        Assert.Contains(ClockProblems.LoginNotAllowed, message, StringComparison.Ordinal);

        // The camera's own words ("The camera does not take a new time", "NotAuthorized") are never repeated.
        Assert.DoesNotContain("does not take", message, StringComparison.Ordinal);
        Assert.DoesNotContain("NotAuthorized", message, StringComparison.Ordinal);
        Assert.Empty(await rig.AlertsAsync("camera-clock-drift"));

        // Taking the next set, it is right and the alert goes.
        sim.CameraClock.RefuseSet = false;
        rig.Time.Advance(TimeSpan.FromHours(1));
        await rig.PassAsync();
        Assert.Equal(ClockState.InSync, rig.Watch.StatusOf("gate")!.State);
        Assert.Empty(await rig.AlertsAsync("camera-clock-refused"));
    }

    [Fact]
    public async Task A_camera_that_refuses_the_rule_gets_a_fixed_offset_and_the_status_says_so()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(InBerlin);
        OnvifResponder sim = rig.AddCamera("gate", "Gate", SimulatedCamera.EventsDrifting, Port);

        await rig.PassAsync();

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.InSync, "fixed-offset"), (status.State, status.ZoneTakenAs));
        Assert.Equal("UTC-2", sim.CameraClock.TimeZone);
        Assert.Equal(2, rig.Writes.Count);
        Assert.Contains("CET-1CEST,M3.5.0,M10.5.0/3", rig.Writes[0], StringComparison.Ordinal);
        Assert.Contains("UTC-2", rig.Writes[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mode_off_measures_and_never_writes()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        rig.AddCamera("gate", "Gate", Behind(40), Port);

        // Not measured yet: unmanaged.
        Assert.Equal((ClockSyncMode.Off, ClockState.Unmanaged), (rig.Watch.StatusOf("gate")!.Mode, rig.Watch.StatusOf("gate")!.State));

        for (int look = 0; look < 8; look++)
        {
            await rig.PassAsync();
            rig.Time.Advance(TimeSpan.FromMinutes(10));
        }

        CameraClockStatus synced = (await rig.Watch.SyncNowAsync("gate", CancellationToken.None))!;
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        await rig.PassAsync();

        Assert.Empty(rig.Writes);
        Assert.Equal((ClockState.Drifting, (TimeSpan?)TimeSpan.FromSeconds(40), (DateTimeOffset?)null), (synced.State, synced.Offset, synced.LastSetAt));
        Assert.Equal(TimeSpan.FromSeconds(40), rig.Camera(Port).CameraClock.Offset);
    }

    [Fact]
    public async Task Mode_ntp_points_the_camera_at_the_server_and_does_not_set_the_time_itself_first()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Ntp, ClockNtpServer = "ntp.example.com", TimeZone = Berlin });
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(12), Port);

        await rig.PassAsync();

        Assert.Equal(2, rig.Writes.Count);
        Assert.Contains("<SetNTP", rig.Writes[0], StringComparison.Ordinal);
        Assert.Contains("<SetSystemDateAndTime", rig.Writes[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Manual", rig.Writes[1], StringComparison.Ordinal);
        Assert.Equal(("NTP", false), (sim.CameraClock.DateTimeType, sim.CameraClock.Ntp.FromDhcp));
        Assert.Equal([("DNS", "ntp.example.com")], sim.CameraClock.Ntp.Servers);

        // The camera follows its server: the box set no time, and the camera is as far off as it was until it catches up.
        Assert.Equal(TimeSpan.FromSeconds(12), sim.CameraClock.Offset);
        Assert.Equal(ClockState.Drifting, rig.Watch.StatusOf("gate")!.State);
    }

    [Fact]
    public async Task Mode_ntp_with_no_server_set_behaves_as_off_and_says_so()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Ntp });
        rig.AddCamera("gate", "Gate", Behind(0), Port);

        await rig.PassAsync();
        rig.Time.Advance(TimeSpan.FromHours(2));
        await rig.PassAsync();

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Empty(rig.Writes);
        Assert.Equal((ClockSyncMode.Ntp, ClockState.InSync, "No NTP server is set."), (status.Mode, status.State, status.Problem));
    }

    [Fact]
    public async Task A_per_camera_override_wins_over_the_global_mode()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        OnvifResponder a = rig.AddCamera("a", "Gate A", Behind(12), Port);
        OnvifResponder b = rig.AddCamera("b", "Gate B", Behind(12), Port + 1);
        rig.SetCamera("a", new SettingsLayer { ClockSync = ClockSyncMode.Box });

        await rig.PassAsync();

        Assert.Equal(ClockState.InSync, rig.Watch.StatusOf("a")!.State);
        Assert.Equal(ClockState.Drifting, rig.Watch.StatusOf("b")!.State);
        Assert.Equal(TimeSpan.Zero, a.CameraClock.Offset);
        Assert.Equal(TimeSpan.FromSeconds(12), b.CameraClock.Offset);
        Assert.Single(rig.Writes);
    }

    [Fact]
    public async Task One_hung_camera_does_not_delay_another_cameras_set_after_a_reconnect()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("a", "Gate A", Behind(0), Port);
        rig.AddCamera("b", "Gate B", Behind(0), Port + 1);
        rig.Hang(Port);

        await rig.StartPassAsync();
        await ClockRig.UntilAsync(() => rig.Writes.Count == 1);

        // B comes back from offline while A's look is still hanging: B is set five seconds later all the same.
        await rig.Watch.OnEventAsync(OfflineEnded("b", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(TimeSpan.FromSeconds(5));
        await rig.StartPassAsync();
        await ClockRig.UntilAsync(() => rig.Writes.Count == 2);

        // The look at A is cut off at its limit, and A is unknown.
        rig.Time.Advance(CameraClockWatch.OperationLimit);
        await rig.Watch.WhenIdleAsync();
        Assert.Equal((ClockState.Unknown, ClockState.InSync), (rig.Watch.StatusOf("a")!.State, rig.Watch.StatusOf("b")!.State));
    }

    [Fact]
    public async Task Stopping_the_watch_ends_the_looks_under_way_and_none_changes_a_status_or_logs_after_it()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.Hang(Port);
        await rig.Watch.StartAsync(CancellationToken.None);
        await ClockRig.UntilAsync(() => rig.Hangs == 1);

        Task stopping = rig.Watch.StopAsync(CancellationToken.None);
        await stopping.WaitAsync(TimeSpan.FromSeconds(20));
        string logged = rig.Host.Logs.Text;

        // The look was cut off with the loop; it left no reading, and it said nothing on its way out.
        Assert.Equal(ClockState.Unknown, rig.Watch.StatusOf("gate")!.State);
        await rig.Watch.WhenIdleAsync();
        Assert.Equal(logged, rig.Host.Logs.Text);
        Assert.DoesNotContain("looking at the clock failed", rig.Host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_schedule_of_each_camera_is_put_off_by_a_jitter_so_they_are_not_all_set_on_the_hour_together()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.Watch.Jitter = () => TimeSpan.FromSeconds(45);
        rig.AddCamera("gate", "Gate", Behind(0), Port);
        await rig.PassAsync();
        Assert.Single(rig.Writes);

        rig.Time.Advance(TimeSpan.FromHours(1));
        await rig.PassAsync();
        Assert.Single(rig.Writes);

        rig.Time.Advance(TimeSpan.FromSeconds(45));
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);
        Assert.InRange(CameraClockWatch.MaxJitter.TotalSeconds, 60, 60);
    }

    [Fact]
    public async Task A_drifting_camera_that_stops_answering_keeps_its_alert_until_a_reading_says_otherwise()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        rig.SetGlobal(new SettingsLayer { ClockSync = ClockSyncMode.Off });
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(12), Port);
        await rig.PassAsync();
        Assert.Single(await rig.AlertsAsync("camera-clock-drift"));

        rig.Silence(Port);
        rig.Time.Advance(CameraClockWatch.MeasureEvery);
        await rig.PassAsync();

        CameraClockStatus away = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.Drifting, ClockProblems.NotAnswering), (away.State, away.Problem));
        Assert.Single(await rig.AlertsAsync("camera-clock-drift"));

        sim.CameraClock.Offset = TimeSpan.Zero;
        rig.Silence(Port, silent: false);
        rig.Time.Advance(CameraClockWatch.RetryUnanswered);
        await rig.PassAsync();

        Assert.Equal((ClockState.InSync, (string?)null), (rig.Watch.StatusOf("gate")!.State, rig.Watch.StatusOf("gate")!.Problem));
        Assert.Empty(await rig.AlertsAsync("camera-clock-drift"));
    }

    [Fact]
    public async Task A_camera_that_does_not_answer_is_unknown_and_raises_no_drift_alert()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.Silence(Port);

        await rig.PassAsync();

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.Unknown, (TimeSpan?)null, (string?)null), (status.State, status.Offset, status.Problem));
        Assert.Empty(await rig.AlertsAsync("camera-clock-drift", "camera-clock-refused"));
        Assert.Empty(rig.Writes);

        // It is asked again soon, and answers: the box does not wait ten minutes for a camera that was only starting.
        rig.Silence(Port, silent: false);
        rig.Time.Advance(CameraClockWatch.RetryUnanswered);
        await rig.PassAsync();
        Assert.Equal(ClockState.InSync, rig.Watch.StatusOf("gate")!.State);
    }

    [Fact]
    public async Task A_status_is_unknown_after_a_restart_until_the_first_look_and_a_camera_without_onvif_says_why()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(0), Port);
        rig.Cameras.Add(
            new CameraRecord("porch", "Porch", "CameraSim", "H264 Dual", "192.0.2.11", null, null, null, rig.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.11/main"), null));

        CameraClockStatus before = rig.Watch.StatusOf("gate")!;
        CameraClockStatus porch = rig.Watch.StatusOf("porch")!;
        await rig.PassAsync();

        Assert.Equal((ClockState.Unknown, (TimeSpan?)null), (before.State, before.Offset));
        Assert.Equal((ClockState.Unknown, ClockProblems.NoOnvif), (porch.State, porch.Problem));
        Assert.Null(rig.Watch.StatusOf("nobody"));
        Assert.Null(rig.Watch.OffsetOf("porch"));
        Assert.Equal(TimeSpan.Zero, rig.Watch.OffsetOf("gate"));
    }

    [Fact]
    public async Task A_camera_far_out_of_the_logins_window_is_put_right_and_signed_for_with_the_corrected_time()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(7200), Port);

        await rig.PassAsync();
        Assert.Equal((ClockState.InSync, TimeSpan.Zero), (rig.Watch.StatusOf("gate")!.State, sim.CameraClock.Offset));

        // A second set, now that the camera's clock has moved by two hours, is signed with the new time.
        sim.CameraClock.Offset = TimeSpan.FromSeconds(-3600);
        CameraClockStatus again = (await rig.Watch.SyncNowAsync("gate", CancellationToken.None))!;

        Assert.Equal((ClockState.InSync, TimeSpan.Zero), (again.State, sim.CameraClock.Offset));
        Assert.Equal(2, rig.Writes.Count);
    }

    [Fact]
    public async Task No_log_line_or_alert_holds_an_address_or_a_login()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        await rig.Host.SignInAsync();
        rig.SetGlobal(InBerlin);
        rig.AddCamera("gate", "Gate", Behind(12, refuses: true), Port);
        rig.AddCamera("yard", "Yard", SimulatedCamera.EventsDrifting, Port + 1);
        rig.AddCamera("dock", "Dock", Behind(30), Port + 2);
        rig.Silence(Port + 2);

        await rig.PassAsync();
        rig.Time.Advance(TimeSpan.FromMinutes(10));
        await rig.PassAsync();
        await rig.Watch.SyncNewAsync("new", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);

        string alerts = string.Join("\n", (await rig.AlertsAsync("camera-clock-drift", "camera-clock-refused")).Select(alert => alert.GetRawText()));
        string statuses = JsonSerializer.Serialize(rig.Watch.Statuses());
        string everything = alerts + statuses + rig.Host.Logs.Text;
        Assert.Contains("camera-clock-refused", alerts, StringComparison.Ordinal);
        foreach (string secret in new[] { "192.0.2.77", ClockRig.Password, ClockRig.Login, ":8581" })
        {
            int at = everything.IndexOf(secret, StringComparison.Ordinal);
            Assert.True(at < 0, at < 0 ? string.Empty : $"found '{secret}' in: {everything[Math.Max(0, at - 120)..Math.Min(everything.Length, at + 120)]}");
        }
    }

    [Fact]
    public async Task A_camera_that_is_deleted_is_forgotten()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(0), Port);
        await rig.PassAsync();
        Assert.NotNull(rig.Watch.OffsetOf("gate"));

        rig.Cameras.Delete("gate");
        await rig.PassAsync();

        Assert.Null(rig.Watch.StatusOf("gate"));
        Assert.Null(rig.Watch.OffsetOf("gate"));
    }

    [Fact]
    public async Task A_camera_that_goes_quiet_after_each_set_is_not_set_again_after_the_second()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.Simulate(Behind(12), Port);
        rig.RestartOnSet(Port);

        // The adoption's set is the first that loses the camera.
        await rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        Assert.Single(rig.Writes);
        Assert.Null(rig.Watch.StatusOf("gate")!.Problem);

        // It comes back, and the set five seconds later loses it again: the second in a row.
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);
        Assert.Equal(ClockProblems.SetRestartsCamera, rig.Watch.StatusOf("gate")!.Problem);

        // From now on it is only read: not when it comes back, and not on the hour.
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        rig.Time.Advance(CameraClockWatch.SetEvery + TimeSpan.FromMinutes(1));
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);

        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.Refused, ClockProblems.SetRestartsCamera), (status.State, status.Problem));
        await rig.Host.SignInAsync();
        Assert.Contains(await rig.AlertsAsync("camera-clock-refused"), alert => alert.GetProperty("message").GetString()!.Contains(ClockProblems.SetRestartsCamera, StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_set_that_loses_the_camera_does_not_stop_the_sets()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.RestartOnSet(Port);
        await rig.PassAsync();
        Assert.Single(rig.Writes);

        // The next set goes through and reads back, so the camera was only unlucky.
        rig.RestartOnSet(Port, restarts: false);
        rig.Time.Advance(CameraClockWatch.RetryUnanswered);
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);

        // No offline follows it within the window, so it clears the count.
        rig.Time.Advance(PastWindow);
        await rig.PassAsync();

        rig.RestartOnSet(Port);
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        Assert.Equal(3, rig.Writes.Count);
        Assert.Null(rig.Watch.StatusOf("gate")!.Problem);
    }

    [Fact]
    public async Task Sync_now_and_a_change_of_the_clock_settings_try_a_stopped_camera_again()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        OnvifResponder sim = rig.AddCamera("gate", "Gate", Behind(12), Port);
        rig.RestartOnSet(Port);
        await rig.PassAsync();
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        Assert.Equal(ClockProblems.SetRestartsCamera, rig.Watch.StatusOf("gate")!.Problem);

        // Sync now is the user's own try: it writes, and a set that reads back ends the stop.
        rig.RestartOnSet(Port, restarts: false);
        CameraClockStatus synced = (await rig.Watch.SyncNowAsync("gate", CancellationToken.None))!;
        Assert.Equal(3, rig.Writes.Count);
        Assert.Equal((ClockState.InSync, (string?)null), (synced.State, synced.Problem));
        Assert.Equal(TimeSpan.Zero, sim.CameraClock.Offset);
        rig.Time.Advance(PastWindow);
        await rig.PassAsync();

        // Stopped again, a change of the time zone sets it at the next pass.
        rig.RestartOnSet(Port);
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        Assert.Equal(5, rig.Writes.Count);
        Assert.Equal(ClockProblems.SetRestartsCamera, rig.Watch.StatusOf("gate")!.Problem);

        rig.SetGlobal(InBerlin);
        await rig.PassAsync();
        Assert.Equal(6, rig.Writes.Count);
    }

    [Fact]
    public async Task A_camera_that_takes_the_set_and_goes_offline_soon_after_is_not_set_again_after_the_second()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        await rig.PassAsync();
        Assert.Single(rig.Writes);

        // It read back, then stopped sending video: its offline starts within the window, and the set counts as one that lost it.
        rig.Time.Advance(TimeSpan.FromSeconds(60));
        await rig.Watch.OnEventAsync(OfflineStarted("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        Assert.Null(rig.Watch.StatusOf("gate")!.Problem);

        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);
        rig.Time.Advance(TimeSpan.FromSeconds(60));
        await rig.Watch.OnEventAsync(OfflineStarted("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        Assert.Equal(ClockProblems.SetRestartsCamera, rig.Watch.StatusOf("gate")!.Problem);

        // Back again, it is only read.
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.PassAsync();
        Assert.Equal(2, rig.Writes.Count);
        CameraClockStatus status = rig.Watch.StatusOf("gate")!;
        Assert.Equal((ClockState.Refused, ClockProblems.SetRestartsCamera), (status.State, status.Problem));
    }

    [Fact]
    public async Task An_offline_that_starts_after_the_window_does_not_count_against_the_set()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        await rig.PassAsync();

        for (int round = 0; round < 2; round++)
        {
            rig.Time.Advance(PastWindow);
            await rig.Watch.OnEventAsync(OfflineStarted("gate", rig.Time.GetUtcNow()), CancellationToken.None);
            await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
            rig.Time.Advance(CameraClockWatch.AfterOffline);
            await rig.PassAsync();
        }

        Assert.Equal(3, rig.Writes.Count);
        Assert.Null(rig.Watch.StatusOf("gate")!.Problem);
    }

    [Fact]
    public async Task A_camera_that_hangs_on_the_adoption_set_counts_it_as_a_set_that_lost_it()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.Simulate(Behind(12), Port);
        rig.HangOnSet(Port);

        // The adoption's bound cuts the look off after the write went out; the adoption still goes on.
        Task adopting = rig.Watch.SyncNewAsync("gate", ClockRig.DeviceService(Port), ClockRig.Login, ClockRig.Password, TimeSpan.FromSeconds(10), CancellationToken.None);
        await ClockRig.UntilAsync(() => rig.Hangs == 1);
        rig.Time.Advance(TimeSpan.FromSeconds(4));
        await rig.PassAsync();
        rig.Time.Advance(TimeSpan.FromSeconds(6));
        await adopting.WaitAsync(TimeSpan.FromSeconds(20));

        // Passes run while the camera is not stored yet, during the look and before the adoption stores it: they keep its entry.
        await rig.PassAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);
        Assert.Single(rig.Writes);
        Assert.Null(rig.Watch.StatusOf("gate")!.Problem);

        // Stored, it is not set at once as a camera never seen: it waits for its retry. The set five seconds after it comes back hangs too,
        // and is cut off at the look's limit: the second in a row.
        await rig.StartPassAsync();
        await rig.Watch.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(rig.Writes);
        await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
        rig.Time.Advance(CameraClockWatch.AfterOffline);
        await rig.StartPassAsync();
        await ClockRig.UntilAsync(() => rig.Hangs == 2);
        rig.Time.Advance(CameraClockWatch.OperationLimit);
        await rig.Watch.WhenIdleAsync();
        Assert.Equal(2, rig.Writes.Count);
        Assert.Equal(ClockProblems.SetRestartsCamera, rig.Watch.StatusOf("gate")!.Problem);
    }

    [Fact]
    public async Task An_offline_whose_video_stopped_before_the_set_does_not_count_against_it()
    {
        await using ClockRig rig = await ClockRig.StartAsync();
        rig.AddCamera("gate", "Gate", Behind(12), Port);

        for (int round = 0; round < 2; round++)
        {
            // Video stopped 50 s before the set; the set still reads back, and the offline opens 10 s after it, inside the window.
            DateTimeOffset videoStopped = rig.Time.GetUtcNow() - TimeSpan.FromSeconds(50);
            await rig.PassAsync();
            rig.Time.Advance(TimeSpan.FromSeconds(10));
            await rig.Watch.OnEventAsync(OfflineStarted("gate", rig.Time.GetUtcNow(), videoStopped), CancellationToken.None);
            await rig.Watch.OnEventAsync(OfflineEnded("gate", rig.Time.GetUtcNow()), CancellationToken.None);
            rig.Time.Advance(CameraClockWatch.AfterOffline);
        }

        await rig.PassAsync();
        Assert.Equal(3, rig.Writes.Count);
        Assert.Null(rig.Watch.StatusOf("gate")!.Problem);
    }
}
