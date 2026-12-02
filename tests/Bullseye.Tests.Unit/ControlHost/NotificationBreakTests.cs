using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The break between pushes about one camera (<c>notifications.break_time</c>): after a push about a camera reaches a user, the next about it
/// waits for the break, whatever its trigger, and says how many were held. Tamper and the box's own notices are never held.
/// </summary>
public sealed partial class NotificationBreakTests
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>A host with a push channel, a camera "gate" named Gate and "yard" named Yard. The dispatcher is driven by the test.</summary>
    private static async Task<(ControlHostFixture Host, FakeNotificationChannel Push)> HostAsync()
    {
        var push = new FakeNotificationChannel("push");
        // Per-kind matrix rows of the camera's events, as until the camera alarms conversion: held back here.
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            CountedBox.Held(services);
            services.AddSingleton<INotificationChannel>(push);
        });
        foreach ((string id, string name) in new[] { ("gate", "Gate"), ("yard", "Yard") })
        {
            host.Services.GetRequiredService<CameraStore>().Add(
                new CameraRecord(id, name, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
                new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));
        }

        return (host, push);
    }

    private static NotificationDispatcher Dispatcher(ControlHostFixture host) => host.Services.GetRequiredService<NotificationDispatcher>();

    private static async Task<BoxEvent> RaiseAsync(ControlHostFixture host, string source, string kind, string camera)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        var e = new BoxEvent(EventIds.New(now, Random), source, kind, camera, EventSeverity.Info, now, null, "A camera event.", kind == SystemEventKinds.CameraOffline ? new Dictionary<string, string> { [HealthData.Told] = HealthData.Yes } : new Dictionary<string, string>());
        host.Events.Insert(e);
        await Dispatcher(host).HandleAsync(kind == SystemEventKinds.CameraOffline ? new EventChange(e, EventPhase.Updated) { NewFacts = [HealthData.Told] } : new EventChange(e, EventPhase.Started), CancellationToken.None);
        return e;
    }

    private static Task<BoxEvent> PersonAsync(ControlHostFixture host, string camera = "gate") => RaiseAsync(host, CameraEventSources.ProfileM, CameraEventKinds.Person, camera);

    private static Task<BoxEvent> LineCrossAsync(ControlHostFixture host, string camera = "gate") => RaiseAsync(host, CameraEventSources.ProfileM, CameraEventKinds.LineCross, camera);

    private static void SaveGlobal(ControlHostFixture host, SettingsLayer layer) =>
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(layer).IsSaved);

    private static void SaveCamera(ControlHostFixture host, string camera, SettingsLayer layer) =>
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveCamera(camera, layer).IsSaved);

    private static string Admin(ControlHostFixture host) =>
        host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;

    [Fact]
    public void The_break_starts_at_sixty_seconds_and_may_be_set_globally_and_on_a_camera_but_not_by_a_mode()
    {
        Assert.Equal(TimeSpan.FromSeconds(60), BuiltInDefaults.Settings.NotificationBreakTime);
        SettingInfo info = SettingCatalog.All.Single(info => info.Path == SettingPaths.NotificationBreakTime);
        Assert.Equal("notifications.break_time", info.Path);
        Assert.True(info.AllowedAt(SettingLayer.Global));
        Assert.True(info.AllowedAt(SettingLayer.Camera));
        Assert.False(info.AllowedAt(SettingLayer.Mode));

        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { NotificationBreakTime = TimeSpan.Zero }, SettingLayer.Camera));
        Assert.Empty(SettingsValidator.Validate(new SettingsLayer { NotificationBreakTime = SettingLimits.MaxNotificationBreak }, SettingLayer.Global));
        Assert.Contains(
            SettingsValidator.Validate(new SettingsLayer { NotificationBreakTime = SettingLimits.MaxNotificationBreak + TimeSpan.FromSeconds(1) }, SettingLayer.Global),
            problem => problem.Path == SettingPaths.NotificationBreakTime);
        Assert.Contains(
            SettingsValidator.Validate(new SettingsLayer { NotificationBreakTime = TimeSpan.FromSeconds(-1) }, SettingLayer.Global),
            problem => problem.Path == SettingPaths.NotificationBreakTime);
    }

    [Fact]
    public async Task A_second_trigger_about_the_same_camera_inside_the_break_is_held_and_counted()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;

        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        BoxEvent line = await LineCrossAsync(host);

        Assert.Equal(["onvif_profile_m.person"], push.Calls.Select(call => call.Notice.Trigger));
        // Held, not lost: the event is in the log, and its delivery row says it was skipped.
        Assert.NotNull(host.Events.Find(line.Id));
        Assert.Equal(DeliveryStates.Skipped, host.Services.GetRequiredService<NotificationStore>().StateOf(line.Id, "started", Admin(host), "push"));
    }

    [Fact]
    public async Task The_next_push_about_the_camera_names_how_many_were_held()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;

        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await LineCrossAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await RaiseAsync(host, CameraEventSources.ProfileM, CameraEventKinds.Intrusion, "gate");
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await RaiseAsync(host, CameraEventSources.ProfileM, CameraEventKinds.Vehicle, "gate");
        Assert.Single(push.Calls);

        // The break ends sixty seconds after the push: the next one about the camera carries the three it held.
        host.Time.Advance(TimeSpan.FromSeconds(45));
        await RaiseAsync(host, CameraEventSources.ProfileM, CameraEventKinds.Plate, "gate");

        Assert.Equal(2, push.Calls.Count);
        Assert.Equal("Gate: licence plate (and 3 more on Gate)", push.Calls[1].Notice.Title);
    }

    [Fact]
    public async Task Tamper_and_camera_offline_are_never_held()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;

        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await RaiseAsync(host, CameraEventSources.ProfileT, CameraEventKinds.Tamper, "gate");
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await RaiseAsync(host, EventSources.System, SystemEventKinds.CameraOffline, "gate");

        Assert.Equal(["onvif_profile_m.person", "onvif_profile_t.tamper", "camera_offline"], push.Calls.Select(call => call.Notice.Trigger));
        // Neither carries the break's count nor starts a break of its own: the person's break still runs, from the person's push.
        Assert.DoesNotContain("more", push.Calls[1].Notice.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("more", push.Calls[2].Notice.Title, StringComparison.Ordinal);
        host.Time.Advance(TimeSpan.FromSeconds(50));
        await LineCrossAsync(host);
        Assert.Equal(4, push.Calls.Count);
    }

    [Fact]
    public async Task A_break_of_zero_holds_nothing()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;
        SaveGlobal(host, new SettingsLayer { NotificationBreakTime = TimeSpan.Zero });

        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(1));
        await LineCrossAsync(host);

        Assert.Equal(["Gate: person", "Gate: line crossed"], push.Calls.Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task The_camera_override_wins_over_the_global_break()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;
        SaveGlobal(host, new SettingsLayer { NotificationBreakTime = TimeSpan.Zero });
        SaveCamera(host, "gate", new SettingsLayer { NotificationBreakTime = TimeSpan.FromSeconds(120) });

        await PersonAsync(host);
        await PersonAsync(host, "yard");
        host.Time.Advance(TimeSpan.FromSeconds(90));
        await LineCrossAsync(host);
        await LineCrossAsync(host, "yard");

        // The gate's two minutes hold its line crossing; the yard follows the global zero.
        Assert.Equal(["Gate: person", "Yard: person", "Yard: line crossed"], push.Calls.Select(call => call.Notice.Title));
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await RaiseAsync(host, CameraEventSources.ProfileM, CameraEventKinds.Intrusion, "gate");
        Assert.Equal("Gate: someone in a protected area (and 1 more on Gate)", push.Calls[^1].Notice.Title);
    }

    [Fact]
    public async Task Another_camera_is_not_held_by_this_camera_s_break()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;

        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(2));
        await LineCrossAsync(host, "yard");

        Assert.Equal(["Gate: person", "Yard: line crossed"], push.Calls.Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task The_break_is_per_user_so_another_user_s_push_does_not_hold_mine()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;
        UserRecord userf = host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser(
            "Userf", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        var store = host.Services.GetRequiredService<NotificationStore>();

        // Only the admin wants people; only Userf wants line crossings.
        store.Save(userf.Id, [new RuleSetting("onvif_profile_m.person", Push: false, Email: false)], CameraScope.All);
        store.Save(Admin(host), [new RuleSetting("onvif_profile_m.line_cross", Push: false, Email: false)], CameraScope.All);
        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(5));
        await LineCrossAsync(host);

        Assert.Equal([(Admin(host), "Gate: person"), (userf.Id, "Gate: line crossed")], push.Calls.Select(call => (call.UserId, call.Notice.Title)));
    }

    [Fact]
    public async Task Every_event_held_by_the_break_or_the_window_is_counted_into_a_later_push_exactly_once()
    {
        (ControlHostFixture host, FakeNotificationChannel push) = await HostAsync();
        await using ControlHostFixture _ = host;

        // Two triggers on one camera, every 20 seconds for twelve minutes, alternating: some fall in the break, some in a trigger's five minutes.
        int raised = 0;
        for (int step = 0; step < 36; step++)
        {
            await (step % 2 == 0 ? PersonAsync(host) : LineCrossAsync(host));
            raised++;
            host.Time.Advance(TimeSpan.FromSeconds(20));
        }

        // Then quiet long enough for both windows to open, and one of each to collect what is still held.
        host.Time.Advance(TimeSpan.FromMinutes(10));
        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromMinutes(10));
        await LineCrossAsync(host);
        raised += 2;

        int counted = push.Calls.Sum(call => HeldIn(call.Notice.Title));
        Assert.Equal(raised, push.Calls.Count + counted);
    }

    [Fact]
    public void A_break_as_long_as_the_maximum_is_not_forgotten_by_the_sweep_before_it_ends()
    {
        Assert.Equal(SettingLimits.MaxNotificationBreak, NoticeCoalescer.LongestBreak);
        var coalescer = new NoticeCoalescer();
        TimeSpan longest = SettingLimits.MaxNotificationBreak;
        var start = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        const string person = "onvif_profile_m.person";

        // The first sweep runs a second before the gate's push; the next runs at the first offer an hour or more after it.
        Assert.True(coalescer.Offer("userf", person, "yard", start - TimeSpan.FromSeconds(1), longest).Send);
        Assert.True(coalescer.Offer("userf", person, "gate", start, longest).Send);

        // A second before the gate's break ends, the sweep runs (an offer about the yard), and the gate's break is still held.
        DateTimeOffset late = start + longest - TimeSpan.FromSeconds(1);
        Assert.True(longest >= TimeSpan.FromHours(1), "the sweep runs at most once an hour");
        Assert.True(coalescer.Offer("userf", person, "yard", late, longest).Send);
        Assert.False(coalescer.Offer("userf", "onvif_profile_m.line_cross", "gate", late, longest).Send);

        CoalesceDecision after = coalescer.Offer("userf", "onvif_profile_m.vehicle", "gate", start + longest, longest);
        Assert.True(after.Send);
        Assert.Equal(1, after.HeldInBreak);
    }

    [Fact]
    public async Task A_filter_s_motion_after_a_camera_alarm_s_push_waits_for_the_camera_s_break_unless_its_subscription_has_a_break_of_its_own()
    {
        // The notifications end-to-end walk (AccessAndNoticesTests), on a box after the camera alarms conversion: the person's push (Camera alarms) starts the camera's
        // break, so the admin's own motion filter is held by it and logged as held by the break; with a break of its own of 0 it goes.
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<INotificationChannel>(push));
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));
        await host.SignInAsync();
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/filters", new
        {
            name = "Gate motion",
            visibility = "private",
            conditions = new
            {
                version = 1,
                all = new object[]
                {
                    new { kind = "source", include = new[] { CameraEventSources.ProfileT }, leaveOut = Array.Empty<string>() },
                    new { kind = "kind", include = new[] { CameraEventKinds.Motion }, leaveOut = Array.Empty<string>() },
                },
            },
        });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        string filter = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        string[] byPush = ["push"];
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{filter}/subscription", new { channels = byPush, level = "normal" })).EnsureSuccessStatusCode();

        await PersonAsync(host);
        host.Time.Advance(TimeSpan.FromSeconds(6));
        BoxEvent held = await RaiseAsync(host, CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate");

        Assert.Equal(["onvif_profile_m.person"], push.Calls.Select(call => call.Notice.Trigger));
        NoticeLogRow row = host.Services.GetRequiredService<NoticeLogStore>().Find(held.Id, "started", Admin(host), "push")!;
        Assert.Equal((DeliveryStates.Skipped, NoticeReasons.Break, (int?)60), (row.Result, row.Reason?.Code, row.Reason?.Limit));

        (await host.Client.PutAsJsonAsync($"api/v1/filters/{filter}/subscription", new { channels = byPush, level = "normal", breakSeconds = 0 })).EnsureSuccessStatusCode();
        host.Time.Advance(TimeSpan.FromSeconds(6));
        await RaiseAsync(host, CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate");

        Assert.Equal(["onvif_profile_m.person", "onvif_profile_t.motion"], push.Calls.Select(call => call.Notice.Trigger));
    }

    private static int HeldIn(string title) =>
        HeldCount().Match(title) is { Success: true } match ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

    [GeneratedRegex(@"\(and (\d+) more")]
    private static partial Regex HeldCount();
}
