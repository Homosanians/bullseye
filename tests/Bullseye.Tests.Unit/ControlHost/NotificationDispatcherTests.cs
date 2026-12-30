using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class NotificationDispatcherTests
{
    private const string SecretMarker = "marker-9f3a-do-not-log";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>A host with the given channels registered, a camera "gate" named Gate, and "yard" named Yard. The dispatcher is not started: the tests drive it.</summary>
    private static async Task<ControlHostFixture> HostAsync(params INotificationChannel[] channels)
    {
        // The counted gate as it was until the camera alarms conversion: held back here; CameraAlarmsTests has the filters' path.
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            CountedBox.Held(services);
            foreach (INotificationChannel channel in channels)
            {
                services.AddSingleton(channel);
            }
        });
        AddCamera(host, "gate", "Gate");
        AddCamera(host, "yard", "Yard");
        return host;
    }

    private static void AddCamera(ControlHostFixture host, string id, string name) =>
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord(id, name, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));

    private static UserRecord AddUser(ControlHostFixture host, string name, Role role, CameraScope view, Permissions? permissions = null, bool activate = true) =>
        host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser(
            name,
            null,
            role,
            permissions ?? PermissionRules.DefaultFor(role),
            view,
            CameraScope.None,
            activate ? "a-long-enough-password" : null));

    private static string AdminId(ControlHostFixture host) =>
        host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;

    private static NotificationDispatcher NewDispatcher(ControlHostFixture host, IStillReadiness? stills = null) => new(
        host.Services.GetRequiredService<IEventBus>(),
        host.Services.GetRequiredService<NotificationStore>(),
        host.Services.GetRequiredService<AccountStore>(),
        host.Services.GetRequiredService<CameraStore>(),
        host.Services.GetRequiredService<SettingsStore>(),
        host.Services.GetRequiredService<EventStore>(),
        host.Services.GetServices<INotificationChannel>(),
        host.Services.GetRequiredService<TimeProvider>(),
        host.Services.GetRequiredService<ILoggerFactory>(),
        host.Services.GetRequiredService<Meter>(),
        stills,
        path: NotificationPath.Matrix);

    /// <summary>An event that started now, in the log (a retry reads it from there).</summary>
    private static BoxEvent Raise(ControlHostFixture host, string kind, string? camera, string message = "Something happened.")
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        // A camera offline is told once the health pass marks it told: it is raised as told, and handed in as that update.
        var data = kind == SystemEventKinds.CameraOffline ? new Dictionary<string, string> { [HealthData.Told] = HealthData.Yes } : new Dictionary<string, string>();
        var e = new BoxEvent(EventIds.New(now, Random), EventSources.System, kind, camera, EventSeverity.Warning, now, null, message, data);
        host.Events.Insert(e);
        return e;
    }

    /// <summary>The update that tells a camera offline: the health pass marking it told.</summary>
    private static EventChange OfflineTold(BoxEvent e) =>
        new(e.Data.ContainsKey(HealthData.Told) ? e : e with { Data = new Dictionary<string, string>(e.Data) { [HealthData.Told] = HealthData.Yes } }, EventPhase.Updated)
        {
            NewFacts = [HealthData.Told],
        };

    private static EventChange Ended(ControlHostFixture host, BoxEvent e)
    {
        BoxEvent ended = e with { EndUtc = host.Time.GetUtcNow() };
        host.Events.Update(ended);
        return new EventChange(ended, EventPhase.Ended);
    }

    private static Task HandleAsync(NotificationDispatcher dispatcher, BoxEvent e, EventPhase phase = EventPhase.Started) =>
        dispatcher.HandleAsync(e.Kind == SystemEventKinds.CameraOffline && phase == EventPhase.Started ? OfflineTold(e) : new EventChange(e, phase), CancellationToken.None);

    [Fact]
    public async Task A_camera_going_offline_is_delivered_by_each_channel_the_users_matrix_turns_on()
    {
        var push = new FakeNotificationChannel("push");
        var email = new FakeNotificationChannel("email");
        await using ControlHostFixture host = await HostAsync(push, email);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        string admin = AdminId(host);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), Raise(host, SystemEventKinds.CameraOffline, "gate"));

        // The admin's matrix has push and e-mail on; the viewer's has push only.
        Assert.Equal(new[] { admin, userf.Id }.Order(StringComparer.Ordinal), push.Calls.Select(call => call.UserId).Order(StringComparer.Ordinal));
        Assert.Equal([admin], email.Calls.Select(call => call.UserId));
        Notice notice = email.Calls.Single().Notice;
        Assert.Equal("Gate is offline", notice.Title);
        Assert.StartsWith("No video since ", notice.Body, StringComparison.Ordinal);
        Assert.Equal("#/devices/gate", notice.Path);
        Assert.Equal("camera_offline", notice.Trigger);
    }

    /// <summary>A switched box (subscriptions), its admin on the camera offline system filter by default, and a camera offline that started now.</summary>
    private static async Task<(ControlHostFixture Host, FakeNotificationChannel Push, NotificationDispatcher Dispatcher, BoxEvent Offline)> SubscribedAsync()
    {
        var push = new FakeNotificationChannel("push");
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<INotificationChannel>(push));
        AddCamera(host, "gate", "Gate");
        Assert.Equal(NotificationPath.Subscriptions, host.Services.GetRequiredService<FilterPaths>().Notifications);
        Assert.NotNull(host.Services.GetRequiredService<SubscriptionStore>().Of(AdminId(host), SystemFilters.IdOf(NotificationTriggers.CameraOffline)));
        DateTimeOffset now = host.Time.GetUtcNow();
        var offline = new BoxEvent(EventIds.New(now, Random), EventSources.System, SystemEventKinds.CameraOffline, "gate", EventSeverity.Error, now, null, "Gate stopped sending video.",
            new Dictionary<string, string> { [HealthData.Count] = "1" });
        host.Events.Insert(offline);
        return (host, push, host.Services.GetRequiredService<NotificationDispatcher>(), offline);
    }

    [Fact]
    public async Task ToldUpdateDeliversOnce()
    {
        (ControlHostFixture host, FakeNotificationChannel push, NotificationDispatcher dispatcher, BoxEvent offline) = await SubscribedAsync();
        await using ControlHostFixture owned = host;

        await dispatcher.HandleAsync(new EventChange(offline, EventPhase.Started), CancellationToken.None);
        Assert.Empty(push.Calls);

        BoxEvent told = offline with { Data = new Dictionary<string, string>(offline.Data) { [HealthData.Told] = HealthData.Yes } };
        await dispatcher.HandleAsync(new EventChange(told, EventPhase.Updated) { NewFacts = [HealthData.Told] }, CancellationToken.None);
        host.Time.Advance(TimeSpan.FromMinutes(10));
        BoxEvent counted = told with { Data = new Dictionary<string, string>(told.Data) { [HealthData.Count] = "2" } };
        await dispatcher.HandleAsync(new EventChange(counted, EventPhase.Updated) { NewFacts = [HealthData.Count] }, CancellationToken.None);

        FakeNotificationChannel.Call call = Assert.Single(push.Calls);
        Assert.Equal(("updated", "camera_offline", "Gate is offline"), (call.Notice.Phase, call.Notice.Trigger, call.Notice.Title));
    }

    [Fact]
    public async Task A_viewer_told_of_camera_offline_hears_of_cameras_down_together_only_by_the_cameras_they_may_see()
    {
        (ControlHostFixture host, FakeNotificationChannel push, NotificationDispatcher dispatcher, _) = await SubscribedAsync();
        await using ControlHostFixture owned = host;
        AddCamera(host, "yard", "Yard");
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.NoneExcept("gate"));
        UserRecord userd = AddUser(host, "Userd", Role.Viewer, CameraScope.NoneExcept("door"));
        DateTimeOffset now = host.Time.GetUtcNow();
        var group = new BoxEvent(EventIds.New(now, Random), EventSources.System, SystemEventKinds.CamerasDownTogether, null, EventSeverity.Error, now, null,
            "2 cameras lost their streams at once.", new Dictionary<string, string> { [HealthData.Members] = "gate,yard", [HealthData.Count] = "1" });
        host.Events.Insert(group);

        await dispatcher.HandleAsync(new EventChange(group, EventPhase.Started), CancellationToken.None);
        host.Time.Advance(TimeSpan.FromMinutes(90));
        BoxEvent ended = group with
        {
            EndUtc = host.Time.GetUtcNow(),
            Data = new Dictionary<string, string>(group.Data) { [HealthData.MemberLost] = "gate:5280,yard:240" },
        };
        host.Events.Update(ended);
        await dispatcher.HandleAsync(new EventChange(ended, EventPhase.Ended), CancellationToken.None);

        // The viewer, through their camera offline subscription: the start and the end, naming only the Gate.
        var hers = push.Calls.Where(call => call.UserId == userf.Id).Select(call => (call.Notice.Title, call.Notice.Body)).ToList();
        Assert.Equal(
            [("Gate lost its stream", "The network between the server and the cameras is the likely cause."), ("Gate is back", "Gate lost 1 h 28 min.")],
            hers);

        // The admin, through the group's own row; a viewer who may see none of its cameras, nothing.
        Assert.Contains(push.Calls, call => call.UserId == AdminId(host) && call.Notice.Title == "2 cameras lost their streams at once");
        Assert.DoesNotContain(push.Calls, call => call.UserId == userd.Id);
        Assert.Single(push.Calls, call => call.UserId == AdminId(host) && call.Notice.Phase == "started");
    }

    /// <summary>A group of the Gate and the Yard, in the log, started now.</summary>
    private static BoxEvent Group(ControlHostFixture host, string members = "gate,yard")
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        var group = new BoxEvent(EventIds.New(now, Random), EventSources.System, SystemEventKinds.CamerasDownTogether, null, EventSeverity.Error, now, null,
            "Cameras lost their streams at once.", new Dictionary<string, string> { [HealthData.Members] = members, [HealthData.Count] = "1" });
        host.Events.Insert(group);
        return group;
    }

    [Fact]
    public async Task A_viewer_whose_cameras_are_all_still_down_hears_of_no_cameras_back()
    {
        (ControlHostFixture host, FakeNotificationChannel push, NotificationDispatcher dispatcher, _) = await SubscribedAsync();
        await using ControlHostFixture owned = host;
        AddCamera(host, "yard", "Yard");
        UserRecord yan = AddUser(host, "Yan", Role.Viewer, CameraScope.NoneExcept("yard"));
        BoxEvent group = Group(host);
        await dispatcher.HandleAsync(new EventChange(group, EventPhase.Started), CancellationToken.None);

        // Only the Gate came back; the Yard, still down, was told on its own as the group cleared.
        BoxEvent ended = group with
        {
            EndUtc = host.Time.GetUtcNow(),
            Data = new Dictionary<string, string>(group.Data) { [HealthData.MemberLost] = "gate:600" },
        };
        host.Events.Update(ended);
        await dispatcher.HandleAsync(new EventChange(ended, EventPhase.Ended), CancellationToken.None);

        Assert.Equal(["Yard lost its stream"], push.Calls.Where(call => call.UserId == yan.Id).Select(call => call.Notice.Title));
        Assert.Contains(push.Calls, call => call.UserId == AdminId(host) && call.Notice.Title == "Gate is back");
    }

    [Fact]
    public async Task An_admin_who_turned_the_group_row_off_hears_of_it_through_camera_offline()
    {
        (ControlHostFixture host, FakeNotificationChannel push, NotificationDispatcher dispatcher, _) = await SubscribedAsync();
        await using ControlHostFixture owned = host;
        AddCamera(host, "yard", "Yard");
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        Subscription row = subscriptions.Of(AdminId(host), SystemFilters.IdOf(NotificationTriggers.CamerasDownTogether))!;
        Assert.True(subscriptions.Remove(row.Id));

        await dispatcher.HandleAsync(new EventChange(Group(host), EventPhase.Started), CancellationToken.None);

        FakeNotificationChannel.Call call = Assert.Single(push.Calls);
        Assert.Equal((AdminId(host), "2 cameras lost their streams at once"), (call.UserId, call.Notice.Title));
    }

    [Fact]
    public async Task A_viewer_hears_of_a_group_as_their_camera_joins_it()
    {
        (ControlHostFixture host, FakeNotificationChannel push, NotificationDispatcher dispatcher, _) = await SubscribedAsync();
        await using ControlHostFixture owned = host;
        AddCamera(host, "yard", "Yard");
        AddCamera(host, "door", "Door");
        UserRecord dora = AddUser(host, "Dora", Role.Viewer, CameraScope.NoneExcept("door"));
        BoxEvent group = Group(host);
        await dispatcher.HandleAsync(new EventChange(group, EventPhase.Started), CancellationToken.None);
        Assert.DoesNotContain(push.Calls, call => call.UserId == dora.Id);

        BoxEvent joined = group with { Data = new Dictionary<string, string>(group.Data) { [HealthData.Members] = "gate,yard,door" } };
        host.Events.Update(joined);
        await dispatcher.HandleAsync(new EventChange(joined, EventPhase.Updated) { NewFacts = [HealthData.Members] }, CancellationToken.None);
        await dispatcher.HandleAsync(new EventChange(joined, EventPhase.Updated) { NewFacts = [HealthData.Members] }, CancellationToken.None);

        Assert.Equal(["Door lost its stream"], push.Calls.Where(call => call.UserId == dora.Id).Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task CountUpdateDeliversNothing()
    {
        (ControlHostFixture host, FakeNotificationChannel push, NotificationDispatcher dispatcher, BoxEvent offline) = await SubscribedAsync();
        await using ControlHostFixture owned = host;

        BoxEvent counted = offline with { Data = new Dictionary<string, string>(offline.Data) { [HealthData.Count] = "2" } };
        await dispatcher.HandleAsync(new EventChange(counted, EventPhase.Updated) { NewFacts = [HealthData.Count] }, CancellationToken.None);

        Assert.Empty(push.Calls);
    }

    [Fact]
    public async Task A_change_is_delivered_once_per_user_and_channel_even_after_a_restart()
    {
        var push = new FakeNotificationChannel("push");
        var email = new FakeNotificationChannel("email");
        await using ControlHostFixture host = await HostAsync(push, email);
        NotificationDispatcher first = host.Services.GetRequiredService<NotificationDispatcher>();
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(first, offline);
        Assert.Single(push.Calls);
        Assert.Single(email.Calls);

        // The same change again, in this run and then in a run of its own with an empty coalescer, long after the first.
        host.Time.Advance(TimeSpan.FromMinutes(30));
        await HandleAsync(first, offline);
        NotificationDispatcher restarted = NewDispatcher(host);
        host.Services.GetRequiredService<NotificationStore>().SettleAtStart(host.Time.GetUtcNow());
        await HandleAsync(restarted, offline);

        Assert.Single(push.Calls);
        Assert.Single(email.Calls);
        Assert.Equal(DeliveryStates.Sent, host.Services.GetRequiredService<NotificationStore>().StateOf(offline.Id, "updated", AdminId(host), "push"));
    }

    [Fact]
    public async Task A_flapping_camera_sends_at_most_one_notice_in_five_minutes()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        string admin = AdminId(host);

        // Offline, back, offline, back, offline: five changes in a minute, each its own event.
        BoxEvent first = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(dispatcher, first);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await dispatcher.HandleAsync(Ended(host, first), CancellationToken.None);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        BoxEvent second = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(dispatcher, second);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        await dispatcher.HandleAsync(Ended(host, second), CancellationToken.None);
        host.Time.Advance(TimeSpan.FromSeconds(10));
        BoxEvent third = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(dispatcher, third);

        Assert.Equal(["camera_offline", "camera_online"], push.Calls.Select(call => call.Notice.Trigger));
        Assert.Equal(DeliveryStates.Skipped, host.Services.GetRequiredService<NotificationStore>().StateOf(second.Id, "updated", admin, "push"));

        // Five minutes after the first notice the next goes out, and says how many it stands for.
        host.Time.Advance(TimeSpan.FromMinutes(5));
        BoxEvent fourth = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(dispatcher, fourth);

        Assert.Equal("Gate is offline (and 2 more)", push.Calls[^1].Notice.Title);
        Assert.Equal(3, push.Calls.Count);
    }

    [Fact]
    public async Task A_channel_that_asks_to_retry_is_tried_again_after_one_minute_then_five_then_fifteen_and_then_given_up()
    {
        var push = new FakeNotificationChannel("push") { Outcome = _ => DeliveryOutcome.Retry };
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        var store = host.Services.GetRequiredService<NotificationStore>();
        string admin = AdminId(host);
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        string State() => store.StateOf(offline.Id, "updated", admin, "push")!;
        async Task Wait(TimeSpan span)
        {
            host.Time.Advance(span);
            await dispatcher.DeliverDueAsync(CancellationToken.None);
        }

        await HandleAsync(dispatcher, offline);
        Assert.Single(push.Calls);
        Assert.Equal(DeliveryStates.Pending, State());

        // The first retry: not before a minute.
        await Wait(TimeSpan.FromSeconds(59));
        Assert.Single(push.Calls);
        await Wait(TimeSpan.FromSeconds(1));
        Assert.Equal(2, push.Calls.Count);

        // The second: five minutes after the first retry, not four minutes and fifty-nine seconds.
        await Wait(TimeSpan.FromMinutes(4).Add(TimeSpan.FromSeconds(59)));
        Assert.Equal(2, push.Calls.Count);
        await Wait(TimeSpan.FromSeconds(1));
        Assert.Equal(3, push.Calls.Count);

        // The third: fifteen minutes later, and the fourth send is the last.
        await Wait(TimeSpan.FromMinutes(14).Add(TimeSpan.FromSeconds(59)));
        Assert.Equal(3, push.Calls.Count);
        await Wait(TimeSpan.FromSeconds(1));
        Assert.Equal(4, push.Calls.Count);
        Assert.Equal(DeliveryStates.Failed, State());

        await Wait(TimeSpan.FromHours(2));
        Assert.Equal(4, push.Calls.Count);

        // A retry carries the same words as the first notice.
        Assert.All(push.Calls, call => Assert.Equal("Gate is offline", call.Notice.Title));
    }

    [Fact]
    public async Task A_retry_that_is_due_goes_out_after_a_restart()
    {
        var push = new FakeNotificationChannel("push") { Outcome = number => number == 1 ? DeliveryOutcome.Retry : DeliveryOutcome.Sent };
        await using ControlHostFixture host = await HostAsync(push);
        var store = host.Services.GetRequiredService<NotificationStore>();
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), offline);

        host.Time.Advance(TimeSpan.FromMinutes(2));
        NotificationDispatcher restarted = NewDispatcher(host);
        Assert.Equal(0, store.SettleAtStart(host.Time.GetUtcNow()));
        await restarted.DeliverDueAsync(CancellationToken.None);

        Assert.Equal(2, push.Calls.Count);
        Assert.Equal(DeliveryStates.Sent, store.StateOf(offline.Id, "updated", AdminId(host), "push"));
    }

    [Fact]
    public async Task A_retry_waits_for_as_long_as_the_service_asked_up_to_an_hour()
    {
        var push = new FakeNotificationChannel("push") { Outcome = number => number <= 2 ? DeliveryOutcome.Retry : DeliveryOutcome.Sent, RetryAfter = TimeSpan.FromMinutes(10) };
        await using ControlHostFixture host = await HostAsync(push);
        var store = host.Services.GetRequiredService<NotificationStore>();
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), offline);

        // The table says a minute; the service said ten.
        host.Time.Advance(TimeSpan.FromMinutes(2));
        await host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.Single(push.Calls);

        host.Time.Advance(TimeSpan.FromMinutes(9));
        await host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.Equal(2, push.Calls.Count);

        // The second asks for ten again; the table says five, so ten it is.
        host.Time.Advance(TimeSpan.FromMinutes(6));
        await host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.Equal(2, push.Calls.Count);
        host.Time.Advance(TimeSpan.FromMinutes(5));
        await host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.Equal(3, push.Calls.Count);
        Assert.Equal(DeliveryStates.Sent, store.StateOf(offline.Id, "updated", AdminId(host), "push"));
    }

    [Fact]
    public async Task A_service_that_asks_for_three_hours_is_waited_for_one()
    {
        var push = new FakeNotificationChannel("push") { Outcome = number => number == 1 ? DeliveryOutcome.Retry : DeliveryOutcome.Sent, RetryAfter = TimeSpan.FromHours(3) };
        await using ControlHostFixture host = await HostAsync(push);
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), offline);

        host.Time.Advance(TimeSpan.FromMinutes(59));
        await host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.Single(push.Calls);

        host.Time.Advance(TimeSpan.FromMinutes(2));
        await host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.Equal(2, push.Calls.Count);
    }

    [Fact]
    public async Task A_retry_over_an_hour_old_and_a_send_that_was_cut_off_are_set_aside_at_start()
    {
        var push = new FakeNotificationChannel("push") { Outcome = _ => DeliveryOutcome.Retry };
        await using ControlHostFixture host = await HostAsync(push);
        var store = host.Services.GetRequiredService<NotificationStore>();
        string admin = AdminId(host);
        BoxEvent stale = Raise(host, SystemEventKinds.CameraOffline, "gate");
        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), stale);

        // A send that began and never finished (the process died in it).
        BoxEvent cutOff = Raise(host, SystemEventKinds.CameraOffline, "yard");
        Assert.True(store.TryBeginDelivery(cutOff.Id, "updated", admin, "push", host.Time.GetUtcNow()));

        host.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(2, store.SettleAtStart(host.Time.GetUtcNow()));
        await NewDispatcher(host).DeliverDueAsync(CancellationToken.None);

        Assert.Single(push.Calls);
        Assert.Equal(DeliveryStates.Skipped, store.StateOf(stale.Id, "updated", admin, "push"));
        Assert.Equal(DeliveryStates.Skipped, store.StateOf(cutOff.Id, "updated", admin, "push"));
    }

    [Fact]
    public async Task A_user_whose_camera_filter_leaves_the_camera_out_gets_nothing()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        UserRecord wendy = AddUser(host, "Wendy", Role.Viewer, CameraScope.All);
        var store = host.Services.GetRequiredService<NotificationStore>();
        store.Save(userf.Id, store.Rules(userf.Id, isAdmin: false), CameraScope.NoneExcept("yard"));
        store.Save(wendy.Id, store.Rules(wendy.Id, isAdmin: false), CameraScope.AllExcept("yard"));

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), Raise(host, SystemEventKinds.CameraOffline, "gate"));

        Assert.DoesNotContain(userf.Id, push.Calls.Select(call => call.UserId));
        Assert.Contains(wendy.Id, push.Calls.Select(call => call.UserId));
    }

    [Fact]
    public async Task A_notification_filter_can_only_narrow_what_a_user_may_watch_never_widen_it()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord yardOnly = AddUser(host, "Yvonne", Role.Viewer, CameraScope.NoneExcept("yard"));
        UserRecord noLive = AddUser(host, "Nolan", Role.Viewer, CameraScope.All, Permissions.Playback);
        var store = host.Services.GetRequiredService<NotificationStore>();

        // Both ask to hear about every camera.
        store.Save(yardOnly.Id, store.Rules(yardOnly.Id, isAdmin: false), CameraScope.All);
        store.Save(noLive.Id, store.Rules(noLive.Id, isAdmin: false), CameraScope.All);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), Raise(host, SystemEventKinds.CameraOffline, "gate"));

        Assert.DoesNotContain(yardOnly.Id, push.Calls.Select(call => call.UserId));
        Assert.DoesNotContain(noLive.Id, push.Calls.Select(call => call.UserId));
        Assert.Single(push.Calls);
    }

    [Fact]
    public async Task A_disabled_or_invited_user_gets_nothing()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord disabled = AddUser(host, "Dora", Role.Viewer, CameraScope.All);
        host.Services.GetRequiredService<AccountStore>().UpdateUser(disabled.Id, new UserChange(null, null, false, null, null, null, null, true));
        UserRecord invited = AddUser(host, "Userb", Role.Viewer, CameraScope.All, activate: false);
        Assert.Equal(UserStatus.Invited, invited.Status);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), Raise(host, SystemEventKinds.CameraOffline, "gate"));

        Assert.Equal([AdminId(host)], push.Calls.Select(call => call.UserId));
    }

    [Fact]
    public async Task The_filter_lets_a_non_admins_stored_recorder_rule_through_but_never_a_storage_one()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.NoneExcept("yard"));
        var store = host.Services.GetRequiredService<NotificationStore>();
        store.Save(userf.Id, [new RuleSetting("recorder_unreachable", true, false), new RuleSetting("storage_problem", true, false)], CameraScope.All);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();

        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.StorageProblem, null, "The disk is slow."));
        Assert.Equal([AdminId(host)], push.Calls.Select(call => call.UserId));
        Assert.Equal("Storage needs attention", push.Calls[0].Notice.Title);
        Assert.Equal("The disk is slow.", push.Calls[0].Notice.Body);
        Assert.Equal("#/settings/storage", push.Calls[0].Notice.Path);

        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.RecorderUnreachable, null));
        FakeNotificationChannel.Call[] recorder = [.. push.Calls.Skip(1)];
        Assert.Equal(new[] { AdminId(host), userf.Id }.Order(StringComparer.Ordinal), recorder.Select(call => call.UserId).Order(StringComparer.Ordinal));
        Assert.All(recorder, call => Assert.Equal("The recorder is not answering", call.Notice.Title));
        Assert.All(recorder, call => Assert.Equal("#/live", call.Notice.Path));
    }

    [Fact]
    public async Task A_user_who_cannot_get_a_channel_has_no_delivery_for_it()
    {
        var push = new FakeNotificationChannel("push") { Unavailable = "No device is set up for push." };
        await using ControlHostFixture host = await HostAsync(push);
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), offline);

        Assert.Empty(push.Calls);
        Assert.Null(host.Services.GetRequiredService<NotificationStore>().StateOf(offline.Id, "updated", AdminId(host), "push"));
    }

    [Fact]
    public async Task A_channel_that_throws_counts_as_a_retry_and_its_message_reaches_no_notice_and_no_log()
    {
        var push = new FakeNotificationChannel("push") { Throws = new InvalidOperationException(SecretMarker) };
        await using ControlHostFixture host = await HostAsync(push);
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), offline);

        Assert.Equal(DeliveryStates.Pending, host.Services.GetRequiredService<NotificationStore>().StateOf(offline.Id, "updated", AdminId(host), "push"));
        Assert.DoesNotContain(SecretMarker, host.Logs.Text, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretMarker, push.Calls.Single().Notice.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_camera_coming_back_says_how_long_the_problem_lasted()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        host.Time.Advance(TimeSpan.FromMinutes(125));

        await host.Services.GetRequiredService<NotificationDispatcher>().HandleAsync(Ended(host, offline), CancellationToken.None);

        Notice notice = push.Calls.Single().Notice;
        Assert.Equal("Gate is recording again", notice.Title);
        Assert.Equal("The problem lasted 2 h 5 min, no footage lost.", notice.Body);
        Assert.Equal("ended", notice.Phase);
    }

    [Fact]
    public async Task The_dispatcher_listens_to_the_bus_once_started()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        var bus = host.Services.GetRequiredService<IEventBus>();

        await dispatcher.StartAsync(CancellationToken.None);
        try
        {
            bus.Publish(OfflineTold(Raise(host, SystemEventKinds.CameraOffline, "gate")));
            await push.WaitForCallsAsync(1);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }

        Assert.Equal("Gate is offline", push.Calls.Single().Notice.Title);
    }

    [Fact]
    public async Task A_burst_of_changes_is_kept_up_with_in_order_and_none_is_dropped()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        var bus = host.Services.GetRequiredService<IEventBus>();
        DateTimeOffset now = host.Time.GetUtcNow();

        await dispatcher.StartAsync(CancellationToken.None);
        try
        {
            // Four hundred changes of one camera in a row (the coalescer folds them into one notice), then one of another,
            // which can only be reached once the dispatcher has been through all of the rest.
            for (int number = 0; number < 400; number++)
            {
                var flap = new BoxEvent(EventIds.New(now.AddMilliseconds(number), Random), EventSources.System, SystemEventKinds.CameraOffline, "gate", EventSeverity.Warning, now, null, "Gate is offline.", new Dictionary<string, string>());
                bus.Publish(OfflineTold(flap));
            }

            var last = new BoxEvent(EventIds.New(now.AddSeconds(1), Random), EventSources.System, SystemEventKinds.CameraOffline, "yard", EventSeverity.Warning, now, null, "Yard is offline.", new Dictionary<string, string>());
            bus.Publish(OfflineTold(last));
            await push.WaitForCallsAsync(2);
        }
        finally
        {
            await dispatcher.StopAsync(CancellationToken.None);
        }

        Assert.Equal(0, host.Services.GetRequiredService<EventBus>().Dropped);
        Assert.Equal(["Gate is offline", "Yard is offline"], push.Calls.Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task Past_sixty_notices_an_hour_one_summary_goes_in_place_of_the_rest_and_the_count_is_logged()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();

        for (int camera = 0; camera < 70; camera++)
        {
            await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, $"cam-{camera}"));
        }

        // Sixty notices, then one summary, and nothing more for the ten that were held.
        Assert.Equal(NoticeCoalescer.MaxPerHour + 1, push.Calls.Count);
        Assert.Equal("More notifications waiting", push.Calls[^1].Notice.Title);
        Assert.Equal(NoticeCoalescer.MaxPerHour, push.Calls.Count(call => call.Notice.Trigger == "camera_offline"));

        // An hour later notices go out again, and the log says how many were held.
        host.Time.Advance(TimeSpan.FromHours(1));
        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, "cam-0"));
        Assert.Equal("camera_offline", push.Calls[^1].Notice.Trigger);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("held back by a user's hourly limit", StringComparison.Ordinal) && line.Values.Contains("Count=10"));
    }

    [Fact]
    public async Task A_shutdown_in_the_middle_of_a_send_is_not_a_retry_and_the_next_start_sets_the_row_aside()
    {
        var push = new FakeNotificationChannel("push") { Hang = true };
        await using ControlHostFixture host = await HostAsync(push);
        var store = host.Services.GetRequiredService<NotificationStore>();
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        BoxEvent offline = Raise(host, SystemEventKinds.CameraOffline, "gate");
        using var stopping = new CancellationTokenSource();

        Task handling = dispatcher.HandleAsync(OfflineTold(offline), stopping.Token);
        await push.WaitForCallsAsync(1);
        await stopping.CancelAsync();
        await handling;

        string admin = AdminId(host);
        Assert.Equal(DeliveryStates.Sending, store.StateOf(offline.Id, "updated", admin, "push"));
        Assert.Equal(1, store.SettleAtStart(host.Time.GetUtcNow()));
        Assert.Equal(DeliveryStates.Skipped, store.StateOf(offline.Id, "updated", admin, "push"));
        Assert.Empty(store.Due(host.Time.GetUtcNow().AddHours(1), 10));
    }

    [Fact]
    public async Task A_change_of_scope_between_two_events_takes_effect_at_once()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();

        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, "gate"));
        Assert.Contains(userf.Id, push.Calls.Select(call => call.UserId));

        // Her view scope now leaves the gate out; the next gate event, long after the first, does not reach her.
        host.Services.GetRequiredService<AccountStore>().UpdateUser(userf.Id, new UserChange(null, null, false, null, null, CameraScope.NoneExcept("yard"), null, null));
        host.Time.Advance(TimeSpan.FromMinutes(10));
        int before = push.Calls.Count(call => call.UserId == userf.Id);
        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, "gate"));

        Assert.Equal(before, push.Calls.Count(call => call.UserId == userf.Id));

        // And a permission change: without Live she gets nothing for the yard either.
        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, "yard"));
        Assert.Equal(before + 1, push.Calls.Count(call => call.UserId == userf.Id));
        host.Services.GetRequiredService<AccountStore>().UpdateUser(userf.Id, new UserChange(null, null, false, null, Permissions.Playback, null, null, null));
        host.Time.Advance(TimeSpan.FromMinutes(10));
        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, "yard"));
        Assert.Equal(before + 1, push.Calls.Count(call => call.UserId == userf.Id));
    }

    /// <summary>A camera event that started now, in the log.</summary>
    private static BoxEvent RaiseCameraEvent(ControlHostFixture host, string source, string kind, string camera)
    {
        DateTimeOffset now = host.Time.GetUtcNow();
        var e = new BoxEvent(EventIds.New(now, Random), source, kind, camera, EventSeverity.Info, now, null, "A camera event.", new Dictionary<string, string>());
        host.Events.Insert(e);
        return e;
    }

    [Fact]
    public async Task Sixty_camera_events_in_an_hour_do_not_hold_back_a_camera_offline_and_past_their_cap_they_fold_into_one_summary()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        string admin = AdminId(host);

        for (int camera = 0; camera < 70; camera++)
        {
            await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_m", "person", $"cam-{camera}"));
        }

        Assert.Equal(NoticeCoalescer.MaxPerHour + 1, push.Calls.Count);
        Assert.Equal(NoticeCoalescer.MaxPerHour, push.Calls.Count(call => call.Notice.Trigger == "onvif_profile_m.person"));
        Assert.Equal("More notifications waiting", push.Calls[^1].Notice.Title);

        // A camera going offline is delivered at once: the events' cap is theirs alone.
        await HandleAsync(dispatcher, Raise(host, SystemEventKinds.CameraOffline, "gate"));
        Assert.Equal("camera_offline", push.Calls[^1].Notice.Trigger);
        Assert.Equal(admin, push.Calls[^1].UserId);
    }

    [Fact]
    public async Task A_person_event_is_delivered_to_each_user_whose_matrix_has_the_row_on_and_whose_scope_holds_the_camera()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        UserRecord yardOnly = AddUser(host, "Yvonne", Role.Viewer, CameraScope.NoneExcept("yard"));
        UserRecord off = AddUser(host, "Userd", Role.Viewer, CameraScope.All);
        var store = host.Services.GetRequiredService<NotificationStore>();
        store.Save(off.Id, [new RuleSetting("onvif_profile_m.person", Push: false, Email: false)], CameraScope.All);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_m", "person", "gate"));

        Assert.Equal(new[] { AdminId(host), userf.Id }.Order(StringComparer.Ordinal), push.Calls.Select(call => call.UserId).Order(StringComparer.Ordinal));
        Notice notice = push.Calls[0].Notice;
        Assert.Equal("Gate: person", notice.Title);
        Assert.StartsWith("At ", notice.Body, StringComparison.Ordinal);
        Assert.Equal($"#/events?event={notice.EventId}", notice.Path);
        Assert.Equal("onvif_profile_m.person", notice.Trigger);
        Assert.DoesNotContain(yardOnly.Id, push.Calls.Select(call => call.UserId));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_camera_event_push_carries_the_still_of_its_best_moment_once_its_segment_is_closed(bool closed)
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        var stills = new FakeStillReadiness(closed);
        NotificationDispatcher dispatcher = NewDispatcher(host, stills);
        BoxEvent person = RaiseCameraEvent(host, "onvif_profile_m", "person", "gate");

        await HandleAsync(dispatcher, person);

        long moment = StillMoment.Of(person.StartUtc, person.EndUtc);
        Assert.Equal([("gate", moment)], stills.Asked);
        Notice notice = push.Calls.Single(call => call.UserId == AdminId(host)).Notice;
        Assert.Equal(closed ? $"api/v1/devices/gate/footage/still?at={moment}&stream=sub" : null, notice.Image);
        // Not ready yet: the notice goes all the same, without the picture.
        Assert.Equal("Gate: person", notice.Title);
    }

    [Fact]
    public async Task A_system_notice_never_asks_for_a_still()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        var stills = new FakeStillReadiness(true);

        await HandleAsync(NewDispatcher(host, stills), Raise(host, SystemEventKinds.CameraOffline, "gate"));

        Assert.Empty(stills.Asked);
        Assert.All(push.Calls, call => Assert.Null(call.Notice.Image));
    }

    private sealed class FakeStillReadiness(bool ready) : IStillReadiness
    {
        public List<(string Camera, long AtMs)> Asked { get; } = [];

        public Task<bool> IsReadyAsync(string cameraId, long atMs, CancellationToken cancellation)
        {
            lock (Asked)
            {
                Asked.Add((cameraId, atMs));
            }

            return Task.FromResult(ready);
        }
    }

    [Fact]
    public async Task A_motion_event_alerts_nobody_with_the_default_matrix()
    {
        var push = new FakeNotificationChannel("push");
        var email = new FakeNotificationChannel("email");
        await using ControlHostFixture host = await HostAsync(push, email);
        AddUser(host, "Userf", Role.Viewer, CameraScope.All);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));

        Assert.Empty(push.Calls);
        Assert.Empty(email.Calls);
    }

    [Fact]
    public async Task A_user_who_turns_motion_on_gets_one_notice_and_the_rest_counted_in_five_minutes()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        var store = host.Services.GetRequiredService<NotificationStore>();
        store.Save(userf.Id, [new RuleSetting("onvif_profile_t.motion", Push: true, Email: false)], CameraScope.All);

        // The five minutes alone: no break between pushes (NotificationBreakTests has the two together).
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { NotificationBreakTime = TimeSpan.Zero }).IsSaved);
        CountedBox.Set(host.Services, [new CountedEvent(EventSource.OnvifProfileT, "motion")]);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();

        await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));
        host.Time.Advance(TimeSpan.FromSeconds(30));
        await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));

        Assert.Single(push.Calls);
        Assert.Equal("Gate: motion", push.Calls[0].Notice.Title);
        Assert.Equal(userf.Id, push.Calls[0].UserId);

        host.Time.Advance(TimeSpan.FromMinutes(5));
        await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));

        Assert.Equal(2, push.Calls.Count);
        Assert.Equal("Gate: motion (and 2 more)", push.Calls[1].Notice.Title);
    }

    [Fact]
    public async Task A_camera_event_is_delivered_once_per_user_and_channel_even_after_a_restart()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        BoxEvent tamper = RaiseCameraEvent(host, "onvif_profile_t", "tamper", "gate");
        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), tamper);
        Assert.Single(push.Calls);

        host.Time.Advance(TimeSpan.FromMinutes(30));
        NotificationDispatcher restarted = NewDispatcher(host);
        host.Services.GetRequiredService<NotificationStore>().SettleAtStart(host.Time.GetUtcNow());
        await HandleAsync(restarted, tamper);
        await HandleAsync(restarted, tamper with { EndUtc = host.Time.GetUtcNow() }, EventPhase.Ended);

        Assert.Single(push.Calls);
        Assert.Equal(DeliveryStates.Sent, host.Services.GetRequiredService<NotificationStore>().StateOf(tamper.Id, "started", AdminId(host), "push"));
    }

    [Fact]
    public async Task A_user_whose_camera_filter_leaves_the_camera_out_gets_no_camera_event()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        var store = host.Services.GetRequiredService<NotificationStore>();
        store.Save(userf.Id, store.Rules(userf.Id, isAdmin: false), CameraScope.NoneExcept("yard"));

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_m", "vehicle", "gate"));

        Assert.DoesNotContain(userf.Id, push.Calls.Select(call => call.UserId));
        Assert.Contains(AdminId(host), push.Calls.Select(call => call.UserId));
    }

    /// <summary>The global <c>events.counted</c> set to these entries alone.</summary>
    private static void CountGlobally(ControlHostFixture host, params CountedEvent[] counted) => CountedBox.Set(host.Services, counted);

    [Fact]
    public async Task A_camera_event_that_does_not_count_is_not_notified_even_with_its_matrix_row_on()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        host.Services.GetRequiredService<NotificationStore>().Save(userf.Id, [new RuleSetting("onvif_profile_t.motion", Push: true, Email: false)], CameraScope.All);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));

        Assert.Empty(push.Calls);
    }

    [Fact]
    public async Task A_camera_event_that_counts_is_notified_by_the_channels_its_matrix_row_turns_on()
    {
        var push = new FakeNotificationChannel("push");
        var email = new FakeNotificationChannel("email");
        await using ControlHostFixture host = await HostAsync(push, email);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        host.Services.GetRequiredService<NotificationStore>().Save(userf.Id, [new RuleSetting("onvif_profile_t.audio_alarm", Push: false, Email: true)], CameraScope.All);
        CountGlobally(host, new CountedEvent(EventSource.OnvifProfileT, "audio_alarm"));

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_t", "audio_alarm", "gate"));

        Assert.Equal([userf.Id], email.Calls.Select(call => call.UserId));
        Assert.Empty(push.Calls);
    }

    [Fact]
    public async Task Tamper_counts_by_default_so_it_is_pushed_with_the_default_matrix()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_t", "tamper", "gate"));

        Assert.True(Bullseye.Control.Domain.Filters.CountedLists.None.Counts(null, "onvif_profile_t", "tamper"));
        Assert.Contains(userf.Id, push.Calls.Select(call => call.UserId));
    }

    [Fact]
    public async Task Motion_does_not_count_by_default_so_turning_its_matrix_row_on_alone_sends_nothing()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        UserRecord userf = AddUser(host, "Userf", Role.Viewer, CameraScope.All);
        host.Services.GetRequiredService<NotificationStore>().Save(userf.Id, [new RuleSetting("onvif_profile_t.motion", Push: true, Email: false)], CameraScope.All);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), RaiseCameraEvent(host, "onvif_profile_t", "motion", "gate"));

        Assert.False(Bullseye.Control.Domain.Filters.CountedLists.None.Counts(null, "onvif_profile_t", "motion"));
        Assert.Empty(push.Calls);
    }

    [Fact]
    public async Task A_camera_whose_own_list_leaves_a_kind_out_sends_no_notice_of_it_while_another_camera_still_does()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        CountedBox.Set(host.Services, null, CountedBox.Own("gate", new CountedEvent(EventSource.OnvifProfileM, "vehicle")));
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();

        await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_m", "person", "gate"));
        Assert.Empty(push.Calls);

        await HandleAsync(dispatcher, RaiseCameraEvent(host, "onvif_profile_m", "person", "yard"));
        Assert.Equal("Yard: person", Assert.Single(push.Calls).Notice.Title);
    }

    [Fact]
    public async Task A_retry_of_a_camera_event_that_no_longer_counts_is_set_aside()
    {
        var push = new FakeNotificationChannel("push") { Outcome = _ => DeliveryOutcome.Retry };
        await using ControlHostFixture host = await HostAsync(push);
        NotificationDispatcher dispatcher = host.Services.GetRequiredService<NotificationDispatcher>();
        BoxEvent person = RaiseCameraEvent(host, "onvif_profile_m", "person", "gate");
        await HandleAsync(dispatcher, person);
        int tried = push.Calls.Count;

        CountGlobally(host, new CountedEvent(EventSource.OnvifProfileM, "vehicle"));
        host.Time.Advance(TimeSpan.FromMinutes(2));
        await dispatcher.DeliverDueAsync(CancellationToken.None);

        Assert.Equal(tried, push.Calls.Count);
        Assert.Equal(DeliveryStates.Skipped, host.Services.GetRequiredService<NotificationStore>().StateOf(person.Id, "started", AdminId(host), "push"));
    }

    [Fact]
    public async Task A_camera_going_offline_is_notified_whatever_counts()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostAsync(push);
        CountGlobally(host);

        await HandleAsync(host.Services.GetRequiredService<NotificationDispatcher>(), Raise(host, SystemEventKinds.CameraOffline, "gate"));

        Assert.Equal("camera_offline", Assert.Single(push.Calls).Notice.Trigger);
    }

    private static async Task<ControlHostFixture> HostOnAsync(NotificationPath path, INotificationChannel channel)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton(new NotificationPathChoice(path));
            services.AddSingleton(channel);
        });
        Assert.Equal(path, host.Services.GetRequiredService<NotificationDispatcher>().Path);
        return host;
    }

    /// <summary>A server event with a key opened, or opened anew, and handed to the dispatcher.</summary>
    private static async Task OpenAsync(ControlHostFixture host, string kind, string key, string message)
    {
        OpenEvents open = host.Services.GetRequiredService<OpenEvents>();
        open.Close(EventSources.System, kind, null, key);
        BoxEvent e = open.Ensure(EventSources.System, kind, null, key, EventSeverity.Info, message);
        await host.Services.GetRequiredService<NotificationDispatcher>().HandleAsync(new EventChange(e, EventPhase.Started), CancellationToken.None);
    }

    [Theory]
    [InlineData(NotificationPath.Matrix)]
    [InlineData(NotificationPath.Subscriptions)]
    public async Task Each_access_token_about_to_expire_is_told_however_close_together(NotificationPath path)
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostOnAsync(path, push);

        await OpenAsync(host, SystemEventKinds.AccessTokenExpiring, "t1", "The access token Dashboard stops working on 1 November 2026.");
        await OpenAsync(host, SystemEventKinds.AccessTokenExpiring, "t2", "The access token Door keypad stops working on 1 November 2026.");

        // One token's own warning, opened again within the window, still folds.
        await OpenAsync(host, SystemEventKinds.AccessTokenExpiring, "t1", "The access token Dashboard stops working on 2 November 2026.");

        Assert.Equal(
            ["The access token Dashboard stops working on 1 November 2026.", "The access token Door keypad stops working on 1 November 2026."],
            push.Calls.Select(call => call.Notice.Body));
    }

    [Theory]
    [InlineData(NotificationPath.Matrix)]
    [InlineData(NotificationPath.Subscriptions)]
    public async Task Two_storage_problems_within_the_window_are_one_notice_and_the_next_one_counts_the_other(NotificationPath path)
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await HostOnAsync(path, push);

        await OpenAsync(host, SystemEventKinds.StorageProblem, "disk-too-slow", "The disk is slow.");
        await OpenAsync(host, SystemEventKinds.StorageProblem, "disk-full", "The disk is full.");
        Assert.Equal(["Storage needs attention"], push.Calls.Select(call => call.Notice.Title));

        host.Time.Advance(NoticeCoalescer.Window);
        await OpenAsync(host, SystemEventKinds.StorageProblem, "no-room", "There is no room.");
        Assert.Equal(["Storage needs attention", "Storage needs attention (and 1 more)"], push.Calls.Select(call => call.Notice.Title));
    }
}
