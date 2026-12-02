using System.Security.Cryptography;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The dispatcher applies each user's delivery settings on the subscription path: each level's channels, quiet hours (normal
/// held, important silent, critical through), pause all (only critical), on the subscription's own level; every notice log row says what was
/// done with the notice.
/// </summary>
public sealed class DeliveryDispatchTests
{
    private const string Tamper = "onvif_profile_t.tamper";
    private const string LineCross = "onvif_profile_m.line_cross";
    private const string AllEvents = "00000000000000000000000000000001";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private static WeekSchedule AlwaysQuiet()
    {
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? hours));
        return hours;
    }

    /// <summary>Usera gets the gate's tamper (or <paramref name="trigger"/>) by push and e-mail, through her subscription to its system filter, at <paramref name="level"/>.</summary>
    private static async Task<(AlertWalk Walk, string Usera, Subscription Tamper)> StartAsync(
        NoticeLevel level = NoticeLevel.Normal, Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? services = null, string trigger = Tamper)
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: true, services: services);
        AccountStore accounts = walk.Host.Services.GetRequiredService<AccountStore>();
        UserRecord usera = accounts.CreateUser(new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        NotificationStore notifications = walk.Host.Services.GetRequiredService<NotificationStore>();
        notifications.Save(usera.Id, [.. notifications.Rules(usera.Id, isAdmin: false).Select(row => row.Trigger == trigger ? row with { Push = true, Email = true } : row)], CameraScope.All);
        CountedBox.Set(walk.Host.Services, [new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper), new CountedEvent(EventSource.OnvifProfileM, CameraEventKinds.LineCross)]);

        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            FilterMigration.Copy(connection, transaction, now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, now);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM subscriptions; DELETE FROM meta WHERE key IN ('{SubscriptionMigration.DoneKey}', '{SubscriptionMigration.ArmedOnlyKey}');";
            return command.ExecuteNonQuery();
        });
        Assert.NotNull(walk.Host.Services.GetRequiredService<SubscriptionMigration>().Run());
        Execute(walk, $"UPDATE subscriptions SET level = '{NoticeLevels.Name(level)}', nudge = {(int)level} WHERE user_id = '{usera.Id}';");
        Subscription tamper = walk.Host.Services.GetRequiredService<SubscriptionStore>().All().Single(one => one.UserId == usera.Id && one.FilterId == SystemFilters.IdOf(trigger));
        Assert.True(tamper.On("push") && tamper.On("email"));
        return (walk, usera.Id, tamper);
    }

    private static void Deliver(AlertWalk walk, string userId, DeliverySettings settings) =>
        walk.Host.Services.GetRequiredService<DeliverySettingsStore>().Save(userId, settings);

    private static Task RaiseAsync(AlertWalk walk) => RaiseAsync(walk, CameraEventSources.ProfileT, CameraEventKinds.Tamper);

    private static async Task RaiseAsync(AlertWalk walk, string source, string kind, Dictionary<string, string>? data = null)
    {
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        await walk.HandleAsync(new EventChange(new BoxEvent(EventIds.New(now, Random), source, kind, "gate", EventSeverity.Info, now, null,
            "The camera says so.", data ?? new Dictionary<string, string>()), EventPhase.Started));
    }

    private static List<FakeNotificationChannel.Call> Calls(AlertWalk walk, string userId) =>
        [.. walk.Push.Calls.Concat(walk.Email!.Calls).Where(call => call.UserId == userId)];

    private static List<(string Channel, string Result, NoticeDelivery Delivery)> Log(AlertWalk walk, string userId) =>
        [.. walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(userId, 20).Select(row => (row.Channel, row.Result, row.Delivery)).OrderBy(row => row.Channel, StringComparer.Ordinal)];

    private static void Execute(AlertWalk walk, string sql) => walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    [Fact]
    public async Task With_the_defaults_every_channel_of_the_subscription_sends_as_today()
    {
        (AlertWalk walk, string usera, _) = await StartAsync();
        await using AlertWalk owned = walk;

        await RaiseAsync(walk);

        Assert.Equal(2, Calls(walk, usera).Count);
        Assert.All(Calls(walk, usera), call => Assert.False(call.Notice.Silent));
        Assert.Equal([("email", DeliveryStates.Sent, NoticeDelivery.Sent), ("push", DeliveryStates.Sent, NoticeDelivery.Sent)], Log(walk, usera));
    }

    [Fact]
    public async Task A_channel_turned_off_for_the_level_does_not_send_for_a_subscription_that_follows_it()
    {
        (AlertWalk walk, string usera, Subscription tamper) = await StartAsync(NoticeLevel.Important);
        await using AlertWalk owned = walk;
        Execute(walk, $"UPDATE subscriptions SET follows_level = 1 WHERE id = '{tamper.Id}';");
        Deliver(walk, usera, DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Important] = new HashSet<string> { "email" }, [NoticeLevel.Normal] = new HashSet<string> { "push" } },
        });

        await RaiseAsync(walk);

        Assert.Equal(["push"], walk.Push.Calls.Where(call => call.UserId == usera).Select(_ => "push"));
        Assert.DoesNotContain(walk.Email!.Calls, call => call.UserId == usera);
        Assert.Equal([("push", DeliveryStates.Sent, NoticeDelivery.Sent)], Log(walk, usera));
    }

    [Fact]
    public async Task Quiet_hours_hold_a_normal_notice_and_log_it_held()
    {
        (AlertWalk walk, string usera, _) = await StartAsync(NoticeLevel.Normal);
        await using AlertWalk owned = walk;
        Deliver(walk, usera, DeliverySettings.Default with { QuietHours = AlwaysQuiet() });

        await RaiseAsync(walk);

        Assert.Empty(Calls(walk, usera));
        Assert.Equal([("email", DeliveryStates.Skipped, NoticeDelivery.Held), ("push", DeliveryStates.Skipped, NoticeDelivery.Held)], Log(walk, usera));
    }

    [Fact]
    public async Task Quiet_hours_send_an_important_notice_silent()
    {
        (AlertWalk walk, string usera, _) = await StartAsync(NoticeLevel.Important);
        await using AlertWalk owned = walk;
        Deliver(walk, usera, DeliverySettings.Default with { QuietHours = AlwaysQuiet() });

        await RaiseAsync(walk);

        Assert.Equal(2, Calls(walk, usera).Count);
        Assert.All(Calls(walk, usera), call => Assert.True(call.Notice.Silent));
        Assert.Equal([("email", DeliveryStates.Sent, NoticeDelivery.Silent), ("push", DeliveryStates.Sent, NoticeDelivery.Silent)], Log(walk, usera));
    }

    [Fact]
    public async Task A_critical_notice_always_goes_through_quiet_hours_and_a_pause()
    {
        (AlertWalk walk, string usera, _) = await StartAsync(NoticeLevel.Critical);
        await using AlertWalk owned = walk;
        Deliver(walk, usera, DeliverySettings.Default with { QuietHours = AlwaysQuiet(), PausedUntil = walk.Host.Time.GetUtcNow().AddHours(1) });

        await RaiseAsync(walk);

        Assert.Equal(2, Calls(walk, usera).Count);
        Assert.All(Calls(walk, usera), call => Assert.False(call.Notice.Silent));
        Assert.Equal([("email", DeliveryStates.Sent, NoticeDelivery.Sent), ("push", DeliveryStates.Sent, NoticeDelivery.Sent)], Log(walk, usera));
    }

    [Theory]
    [InlineData(NoticeLevel.Normal)]
    [InlineData(NoticeLevel.Important)]
    public async Task A_pause_holds_every_notice_but_critical_until_it_ends(NoticeLevel level)
    {
        (AlertWalk walk, string usera, _) = await StartAsync(level);
        await using AlertWalk owned = walk;
        Deliver(walk, usera, DeliverySettings.Default with { PausedUntil = walk.Host.Time.GetUtcNow().AddMinutes(10) });

        await RaiseAsync(walk);
        Assert.Empty(Calls(walk, usera));
        Assert.Equal([("email", DeliveryStates.Skipped, NoticeDelivery.Paused), ("push", DeliveryStates.Skipped, NoticeDelivery.Paused)], Log(walk, usera));

        walk.Host.Time.Advance(TimeSpan.FromMinutes(11));
        await RaiseAsync(walk);
        Assert.Equal(2, Calls(walk, usera).Count);
    }

    [Theory]
    [InlineData(NoticeLevel.Normal, 1)]
    [InlineData(NoticeLevel.Important, 1)]
    [InlineData(NoticeLevel.Critical, 3)]
    public async Task A_critical_notice_is_held_by_neither_the_cameras_break_nor_the_window_and_the_others_are_as_before(NoticeLevel level, int pushes)
    {
        (AlertWalk walk, string usera, _) = await StartAsync(level, trigger: LineCross);
        await using AlertWalk owned = walk;

        // A line crossed at the gate, another inside the camera's 60 s break, and a third after the break but inside the five-minute window.
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross);
        walk.Host.Time.Advance(TimeSpan.FromSeconds(5));
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross);
        walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross);

        Assert.Equal(pushes, walk.Push.Calls.Count(call => call.UserId == usera));
        Assert.Equal(pushes, walk.Email!.Calls.Count(call => call.UserId == usera));
    }

    [Theory]
    [InlineData(NoticeLevel.Normal, 1)]
    [InlineData(NoticeLevel.Critical, 2)]
    public async Task A_critical_notice_is_not_held_by_the_filters_own_break(NoticeLevel level, int pushes)
    {
        (AlertWalk walk, string usera, Subscription crossing) = await StartAsync(level, trigger: LineCross);
        await using AlertWalk owned = walk;
        Execute(walk, $"UPDATE subscriptions SET break_ms = 600000 WHERE id = '{crossing.Id}';");
        Assert.Equal(TimeSpan.FromMinutes(10), walk.Host.Services.GetRequiredService<SubscriptionStore>().All().Single(one => one.Id == crossing.Id).Break);

        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross);
        // The second is past the five-minute window but inside the subscription's own ten-minute break.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross);

        Assert.Equal(pushes, walk.Push.Calls.Count(call => call.UserId == usera));
    }

    [Fact]
    public async Task A_normal_notice_ranked_first_and_held_by_the_break_never_takes_the_channel_from_a_critical_one()
    {
        (AlertWalk walk, string usera, Subscription crossing) = await StartAsync(NoticeLevel.Normal, trigger: LineCross);
        await using AlertWalk owned = walk;

        // Usera also follows "All events" at critical, ranked after the normal one: both pass every crossing at the gate.
        Assert.True(walk.Host.Services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            "all-events-usera", usera, AllEvents, ["push"], NoticeLevel.Critical, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        var ranked = new Dictionary<string, string>(StringComparer.Ordinal) { [AlertData.Rules] = $"{crossing.FilterId},{AllEvents}" };

        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross, ranked);
        walk.Host.Time.Advance(TimeSpan.FromSeconds(5));
        await RaiseAsync(walk, CameraEventSources.ProfileM, CameraEventKinds.LineCross, ranked);

        // Inside the camera's break the critical one still goes, both times, before the normal one can take its channel.
        Assert.Equal(2, walk.Push.Calls.Count(call => call.UserId == usera));
        Assert.Equal(2, walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(usera, 20)
            .Count(row => row.SubscriptionId == "all-events-usera" && row.Channel == "push" && row.Result == DeliveryStates.Sent));
    }

    [Fact]
    public async Task A_held_notice_never_takes_the_channel_from_a_critical_one_about_the_same_event()
    {
        (AlertWalk walk, string usera, Subscription tamper) = await StartAsync(NoticeLevel.Normal);
        await using AlertWalk owned = walk;

        // Usera also follows "All events" at critical: the same tamper passes it. In quiet hours the normal one is held, the critical one goes.
        Assert.True(walk.Host.Services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            "all-events-usera", usera, AllEvents, ["push"], NoticeLevel.Critical, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        Deliver(walk, usera, DeliverySettings.Default with { QuietHours = AlwaysQuiet() });

        await RaiseAsync(walk);

        FakeNotificationChannel.Call push = Assert.Single(walk.Push.Calls, call => call.UserId == usera);
        Assert.False(push.Notice.Silent);
        List<NoticeLogRow> rows = [.. walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(usera, 20)];
        // The critical one (its override: push) goes first; the held one is logged on the channel left to it.
        Assert.Contains(rows, row => row.SubscriptionId == "all-events-usera" && row.Channel == "push" && row.Delivery == NoticeDelivery.Sent);
        Assert.Contains(rows, row => row.SubscriptionId == tamper.Id && row.Channel == "email" && row.Delivery == NoticeDelivery.Held);
    }

    [Fact]
    public async Task An_override_goes_by_its_own_channels_and_a_follower_by_its_levels()
    {
        (AlertWalk walk, string usera, Subscription tamper) = await StartAsync(NoticeLevel.Normal);
        await using AlertWalk owned = walk;

        // Her level sends by push only; the tamper subscription's own channels (an override) are e-mail only.
        Deliver(walk, usera, DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Normal] = new HashSet<string> { "email" } },
        });
        Execute(walk, $"UPDATE subscriptions SET channels = '[\"email\"]', follows_level = 0 WHERE id = '{tamper.Id}';");
        await RaiseAsync(walk);
        Assert.Equal([("email", DeliveryStates.Sent, NoticeDelivery.Sent)], Log(walk, usera));

        // Following the level again: push only.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        Execute(walk, $"UPDATE subscriptions SET follows_level = 1 WHERE id = '{tamper.Id}';");
        await RaiseAsync(walk);
        Assert.Contains(Log(walk, usera), row => row == ("push", DeliveryStates.Sent, NoticeDelivery.Sent));
        Assert.Single(walk.Email!.Calls, call => call.UserId == usera);
    }

    [Fact]
    public async Task A_notice_no_channel_can_carry_is_logged_never_lost()
    {
        (AlertWalk walk, string usera, Subscription tamper) = await StartAsync(NoticeLevel.Critical);
        await using AlertWalk owned = walk;

        // Her critical override is e-mail only, and she has no address: no channel can carry it.
        Execute(walk, $"UPDATE subscriptions SET channels = '[\"email\"]' WHERE id = '{tamper.Id}';");
        walk.Email!.Unavailable = "No e-mail address.";

        await RaiseAsync(walk);

        Assert.Empty(Calls(walk, usera));
        Assert.Equal([(DeliveryStates.NoChannel, DeliveryStates.NoChannel, NoticeDelivery.NoChannel)], Log(walk, usera));
        Assert.Equal(new NoticeReason(NoticeReasons.NotSetUp), walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(usera, 1).Single().Reason);
    }

    [Fact]
    public async Task A_notice_whose_level_has_every_channel_off_is_logged_as_channels_off()
    {
        (AlertWalk walk, string usera, Subscription tamper) = await StartAsync(NoticeLevel.Normal);
        await using AlertWalk owned = walk;
        Execute(walk, $"UPDATE subscriptions SET follows_level = 1 WHERE id = '{tamper.Id}';");
        Deliver(walk, usera, DeliverySettings.Default with
        {
            Off = new Dictionary<NoticeLevel, IReadOnlySet<string>> { [NoticeLevel.Normal] = new HashSet<string> { "push", "email" } },
        });

        await RaiseAsync(walk);

        NoticeLogRow row = walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(usera, 1).Single();
        Assert.Equal(DeliveryStates.NoChannel, row.Result);
        Assert.Equal(new NoticeReason(NoticeReasons.ChannelsOff), row.Reason);
    }

    [Fact]
    public async Task A_notice_the_window_holds_keeps_why_when_the_last_push_went_and_the_window()
    {
        (AlertWalk walk, string usera, _) = await StartAsync();
        await using AlertWalk owned = walk;
        DateTimeOffset first = walk.Host.Time.GetUtcNow();
        await RaiseAsync(walk);
        walk.Host.Time.Advance(TimeSpan.FromMinutes(1));

        await RaiseAsync(walk);

        NoticeLogRow held = walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(usera, 1).Single();
        Assert.Equal(DeliveryStates.Skipped, held.Result);
        Assert.Equal(new NoticeReason(NoticeReasons.Window, first, (int)NoticeCoalescer.Window.TotalSeconds), held.Reason);
        Assert.All(walk.Host.Services.GetRequiredService<NoticeLogStore>().Newest(usera, 4).Where(row => row.Result == DeliveryStates.Sent), row => Assert.Null(row.Reason));
    }

    [Fact]
    public async Task A_module_step_that_throws_stops_no_one_and_a_retry_still_completes()
    {
        // A module's delivery step that always throws, declared by its manifest (a module never brings Bullseye down).
        var throws = new Bullseye.Tests.Unit.Control.DeliveryPipelineTests.Throws();
        (AlertWalk walk, string usera, _) = await StartAsync(NoticeLevel.Critical, services => services.AddSingleton(new DeliveryPipeline(
            [throws], Bullseye.Tests.Unit.Control.DeliveryPipelineTests.RegistryWithStep(), null, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)));
        await using AlertWalk owned = walk;
        string userb = walk.Host.Services.GetRequiredService<AccountStore>()
            .CreateUser(new NewUser("userb", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;
        Assert.True(walk.Host.Services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            "userb-all", userb, AllEvents, ["push"], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        walk.Push.Outcome = attempt => attempt == 0 ? DeliveryOutcome.Retry : DeliveryOutcome.Sent;

        await RaiseAsync(walk);

        Assert.True(throws.Calls > 0);
        Assert.Contains(walk.Email!.Calls, call => call.UserId == usera);
        Assert.Contains(Log(walk, userb), row => row.Channel == "push");

        // The retry: the step throws again, and the due row still finishes.
        walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await walk.Host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);
        Assert.DoesNotContain(Log(walk, usera).Concat(Log(walk, userb)), row => row.Result == DeliveryStates.Pending);
        Assert.Contains(Log(walk, usera), row => row == ("push", DeliveryStates.Sent, NoticeDelivery.Sent));
    }

    [Fact]
    public async Task A_retry_that_falls_in_quiet_hours_is_held()
    {
        (AlertWalk walk, string usera, _) = await StartAsync(NoticeLevel.Normal);
        await using AlertWalk owned = walk;
        walk.Push.Outcome = _ => DeliveryOutcome.Retry;
        await RaiseAsync(walk);
        Assert.Contains(Log(walk, usera), row => row.Channel == "push" && row.Result == DeliveryStates.Pending);

        Deliver(walk, usera, DeliverySettings.Default with { QuietHours = AlwaysQuiet() });
        walk.Push.Outcome = _ => DeliveryOutcome.Sent;
        walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await walk.Host.Services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);

        Assert.Single(walk.Push.Calls, call => call.UserId == usera);
        Assert.Contains(Log(walk, usera), row => row == ("push", DeliveryStates.Skipped, NoticeDelivery.Held));
    }
}
