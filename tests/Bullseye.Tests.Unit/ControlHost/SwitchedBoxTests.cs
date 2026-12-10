using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Stills;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A box after the switch. The admins are told once how many subscriptions used to notify only while armed (owner); a user
/// made later gets their role's subscriptions; the notification-matrix route reads and writes the subscriptions.
/// </summary>
public sealed class SwitchedBoxTests
{
    private static readonly string[] Email = ["email"];

    [Fact]
    public async Task The_admins_are_told_once_how_many_subscriptions_used_to_notify_only_while_armed_and_never_when_none_did()
    {
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<INotificationChannel>(push));
        Assert.Equal(NotificationPath.Subscriptions, host.Services.GetRequiredService<FilterPaths>().Notifications);

        // The dispatcher's timer takes the notice at the switch (the fixture leaves the timers out; here it is asked as the timer asks): none
        // used to notify only while armed, so it is marked told and nothing is sent.
        await Dispatcher(host).TellArmedOnlyAsync(CancellationToken.None);
        Assert.Equal("0", Meta(host, FilterPaths.ArmedOnlyToldKey));
        Assert.Empty(push.Calls);

        // A box whose copy counted three: the notice goes once, to the admin, however many dispatchers ask.
        Execute(host, $"DELETE FROM meta WHERE key = '{FilterPaths.ArmedOnlyToldKey}'; UPDATE meta SET value = '3' WHERE key = '{SubscriptionMigration.ArmedOnlyKey}';");
        foreach (NotificationDispatcher dispatcher in new[] { Dispatcher(host), Dispatcher(host) })
        {
            await dispatcher.TellArmedOnlyAsync(CancellationToken.None);
            await dispatcher.TellArmedOnlyAsync(CancellationToken.None);
        }

        FakeNotificationChannel.Call told = Assert.Single(push.Calls);
        Assert.Equal(ControlHostFixture.AdminUser, host.Services.GetRequiredService<AccountStore>().FindUser(told.UserId)!.Name);
        Assert.Equal("3 subscriptions used to notify only while armed and now always do", told.Notice.Body);
        // What notifies whom is on the Events page now: the notice opens its Notifications tab.
        Assert.Equal("#/events/notifications", told.Notice.Path);
    }

    [Fact]
    public async Task An_armed_only_notice_cut_off_by_a_stop_tells_the_other_admins_at_the_next_start_and_never_repeats()
    {
        // Told per admin. A stop after the first admin's notice leaves the rest for the next start; the first is not told twice.
        var push = new FakeNotificationChannel("push");
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<INotificationChannel>(push));
        host.Services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("ada", null, Role.Admin, PermissionRules.DefaultFor(Role.Admin), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        Execute(host, $"DELETE FROM meta WHERE key = '{FilterPaths.ArmedOnlyToldKey}'; UPDATE meta SET value = '2' WHERE key = '{SubscriptionMigration.ArmedOnlyKey}';");
        using var stopping = new CancellationTokenSource();
        push.Outcome = _ =>
        {
            stopping.Cancel();
            return DeliveryOutcome.Sent;
        };

        await Dispatcher(host).TellArmedOnlyAsync(stopping.Token);
        Assert.Single(push.Calls);

        push.Outcome = _ => DeliveryOutcome.Sent;
        await Dispatcher(host).TellArmedOnlyAsync(CancellationToken.None);
        await Dispatcher(host).TellArmedOnlyAsync(CancellationToken.None);

        Assert.Equal(2, push.Calls.Count);
        Assert.Equal(2, push.Calls.Select(call => call.UserId).Distinct().Count());
    }

    [Fact]
    public async Task A_user_made_later_gets_their_roles_subscriptions_and_the_matrix_route_reads_and_writes_the_subscriptions()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        UserRecord vic = host.Services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("vic", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

        // A viewer's defaults: camera offline by push, among others.
        Assert.Equal(["push"], subscriptions.Of(vic.Id, SystemFilters.IdOf(NotificationTriggers.CameraOffline))!.Channels);

        // The admin's matrix through the old route: storage off, the recorder by push only. Known limitation, not a wish: with the quieter
        // health defaults most of a fresh admin's subscriptions mail too, so their normal level is push and e-mail and the recorder follows
        // it, and this old route (no screen calls it) never sets a level's channels, so the recorder keeps going by them.
        JsonElement rows = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/notifications/rules")).RootElement.GetProperty("rules");
        object[] changed =
        [
            .. rows.EnumerateArray().Select(row => (object)new
            {
                trigger = row.GetProperty("trigger").GetString(),
                push = row.GetProperty("trigger").GetString() != NotificationTriggers.StorageProblem && row.GetProperty("push").GetBoolean(),
                email = row.GetProperty("trigger").GetString() is not (NotificationTriggers.StorageProblem or NotificationTriggers.RecorderUnreachable) && row.GetProperty("email").GetBoolean(),
            }),
        ];
        JsonElement cameras = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/notifications/rules")).RootElement.GetProperty("cameras");
        (await host.Client.PutAsJsonAsync("api/v1/notifications/rules", new { rules = changed, cameras })).EnsureSuccessStatusCode();
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        Assert.Null(subscriptions.Of(admin, SystemFilters.IdOf(NotificationTriggers.StorageProblem)));
        Subscription recorder = subscriptions.Of(admin, SystemFilters.IdOf(NotificationTriggers.RecorderUnreachable))!;
        DeliverySettings delivery = host.Services.GetRequiredService<DeliverySettingsStore>().Of(admin);
        Assert.True(recorder.FollowsLevel);
        Assert.Equal((true, true), (delivery.Delivers(recorder.Level, "push"), delivery.Delivers(recorder.Level, "email")));

        // A subscription written through the new route is what the old route shows.
        string offline = SystemFilters.IdOf(NotificationTriggers.CameraOffline);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"api/v1/filters/{offline}/subscription", new { channels = Email, level = "normal" })).StatusCode);
        JsonElement shown = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/notifications/rules")).RootElement.GetProperty("rules")
            .EnumerateArray().Single(row => row.GetProperty("trigger").GetString() == NotificationTriggers.CameraOffline);
        Assert.Equal((false, true), (shown.GetProperty("push").GetBoolean(), shown.GetProperty("email").GetBoolean()));
    }

    [Fact]
    public async Task A_users_own_subscription_written_through_the_new_route_outlives_the_old_routes_writes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        object Rule(string name, int cooldown) => new
        {
            name,
            enabled = true,
            conditions = new { cameras = new { include = Gate }, labels = new { include = Person } },
            trigger = new { kind = "enters" },
            urgency = "normal",
            push = true,
            cooldownSeconds = cooldown,
        };

        JsonElement made = JsonDocument.Parse(await (await host.Client.PostAsJsonAsync("api/v1/alert-rules", Rule("At the gate", 60))).Content.ReadAsStringAsync()).RootElement;
        string id = made.GetProperty("id").GetString()!;

        // The admin makes it e-mail only, critical, with a break of their own, through the new route.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}/subscription",
            new { channels = Email, level = "critical", breakSeconds = 600 })).StatusCode);
        string own = subscriptions.Of(admin, id)!.Id;

        // The old routes write again: the rule renamed, its cooldown changed; the matrix saved as it is shown. The user's own choices stay.
        (await host.Client.PutAsJsonAsync($"api/v1/alert-rules/{id}", Rule("Gate people", 120))).EnsureSuccessStatusCode();
        JsonElement shown = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/notifications/rules")).RootElement;
        object[] rows = [.. shown.GetProperty("rules").EnumerateArray().Select(row => (object)new
        {
            trigger = row.GetProperty("trigger").GetString(),
            push = row.GetProperty("push").GetBoolean(),
            email = row.GetProperty("email").GetBoolean(),
        })];
        (await host.Client.PutAsJsonAsync("api/v1/notifications/rules", new { rules = rows, cameras = shown.GetProperty("cameras") })).EnsureSuccessStatusCode();

        Subscription kept = subscriptions.Of(admin, id)!;
        Assert.Equal(own, kept.Id);
        Assert.Equal(Email, kept.Channels);
        Assert.Equal((NoticeLevel.Critical, (TimeSpan?)TimeSpan.FromMinutes(10)), (kept.Level, kept.Break));
    }

    [Fact]
    public async Task An_old_route_write_carries_only_what_it_changed_and_never_undoes_the_new_routes_edits()
    {
        // Once switched the new tables are the truth. An admin makes the rule's filter urgent, turns its footage keeping off
        // and changes its conditions through the new routes; a later save of the rule through the old route that only renames it carries the
        // name, and nothing else.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        FilterRuleStore rules = host.Services.GetRequiredService<FilterRuleStore>();
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        object Rule(string name) => new
        {
            name,
            enabled = true,
            conditions = new { cameras = new { include = Gate }, labels = new { include = Person } },
            trigger = new { kind = "enters" },
            urgency = "normal",
        };

        string id = JsonDocument.Parse(await (await host.Client.PostAsJsonAsync("api/v1/alert-rules", Rule("At the gate"))).Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        string priority = rules.Of(id).Single(rule => rule.Kind == FilterRuleKinds.Urgency).Id;
        string keep = rules.Of(id).Single(rule => rule.Kind == FilterRuleKinds.KeepFootage).Id;
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}/rules/{priority}", new { @params = new { level = "urgent" }, on = true })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}/rules/{keep}", new { on = false })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}", new { name = "At the gate", conditions = new { version = 1, all = Array.Empty<object>() } })).EnsureSuccessStatusCode();
        string conditions = filters.Find(id)!.Conditions!.ToJson();

        (await host.Client.PutAsJsonAsync($"api/v1/alert-rules/{id}", Rule("Gate people"))).EnsureSuccessStatusCode();

        Assert.Equal("Gate people", filters.Find(id)!.Name);
        Assert.Equal(conditions, filters.Find(id)!.Conditions!.ToJson());
        Assert.Equal(new UrgencyParams(NoticeLevel.Critical), rules.Of(id).Single(rule => rule.Id == priority).Params);
        Assert.False(rules.Of(id).Single(rule => rule.Id == keep).On);
        Assert.True(rules.Of(id).Single(rule => rule.Id == priority).On);
    }

    [Fact]
    public async Task An_unrelated_matrix_save_or_rule_rename_leaves_a_users_own_subscription_to_a_rule_that_does_not_push()
    {
        // Outside the re-run, a sync touches only the rows that changed (or the one rule written).
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;
        object Rule(string name) => new
        {
            name,
            enabled = true,
            conditions = new { cameras = new { include = Gate }, labels = new { include = Person } },
            trigger = new { kind = "enters" },
            urgency = "normal",
            push = false,
        };

        string id = JsonDocument.Parse(await (await host.Client.PostAsJsonAsync("api/v1/alert-rules", Rule("Quiet"))).Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}/subscription", new { channels = Email, level = "normal" })).EnsureSuccessStatusCode();
        string own = subscriptions.Of(admin, id)!.Id;

        // An unrelated matrix row changed through the old route, then the rule renamed there.
        JsonElement shown = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/notifications/rules")).RootElement;
        object[] rows = [.. shown.GetProperty("rules").EnumerateArray().Select(row => (object)new
        {
            trigger = row.GetProperty("trigger").GetString(),
            push = row.GetProperty("trigger").GetString() == NotificationTriggers.CameraOnline ? !row.GetProperty("push").GetBoolean() : row.GetProperty("push").GetBoolean(),
            email = row.GetProperty("email").GetBoolean(),
        })];
        (await host.Client.PutAsJsonAsync("api/v1/notifications/rules", new { rules = rows, cameras = shown.GetProperty("cameras") })).EnsureSuccessStatusCode();
        Assert.Equal(own, subscriptions.Of(admin, id)?.Id);
        (await host.Client.PutAsJsonAsync($"api/v1/alert-rules/{id}", Rule("Quiet one"))).EnsureSuccessStatusCode();
        Assert.Equal(own, subscriptions.Of(admin, id)?.Id);
    }

    private static readonly string[] Gate = ["gate"];
    private static readonly string[] Person = ["person"];

    [Fact]
    public async Task A_retry_the_matrix_left_pending_at_the_upgrade_is_still_delivered_after_the_switch()
    {
        // A notice the matrix path took and a channel asked to retry has no notice log row; after the restart into the
        // subscriptions it is delivered on the old path's terms, never dropped.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        CountedBox.Set(walk.Host.Services, [new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper)]);
        bool refusing = true;
        walk.Push.Outcome = _ => refusing ? DeliveryOutcome.Retry : DeliveryOutcome.Sent;
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        await walk.HandleAsync(new EventChange(new BoxEvent(EventIds.New(now, System.Security.Cryptography.RandomNumberGenerator.Create()), CameraEventSources.ProfileT,
            CameraEventKinds.Tamper, "gate", EventSeverity.Info, now, null, "The camera says so.", new Dictionary<string, string>()), EventPhase.Started));
        int first = walk.Push.Calls.Count;
        Assert.True(first > 0);

        refusing = false;
        walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await Dispatcher(walk.Host, withPaths: false).DeliverDueAsync(CancellationToken.None);

        Assert.Equal(2 * first, walk.Push.Calls.Count);
    }

    private static NotificationDispatcher Dispatcher(ControlHostFixture host, bool withPaths = true) => new(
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
        host.Services.GetRequiredService<IStillReadiness>(),
        path: NotificationPath.Subscriptions,
        subscriptions: host.Services.GetRequiredService<SubscriptionStore>(),
        notices: host.Services.GetRequiredService<NoticeLogStore>(),
        filters: host.Services.GetRequiredService<FilterStore>(),
        paths: withPaths ? host.Services.GetRequiredService<FilterPaths>() : null);

    private static string? Meta(ControlHostFixture host, string key)
    {
        using SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    private static void Execute(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });
}
