using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The subscriptions' channels become each user's channels for each level, with no notice changed: most of a level's
/// subscriptions set its channels (a tie keeps a channel on), every subscription that differs keeps its own as a visible override.
/// </summary>
public sealed class DeliveryChannelsMigrationTests
{
    private static readonly string[] Filters = ["f-a", "f-b", "f-c"];
    private static readonly string[] Both = ["push", "email"];

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        Execute(host, $"DELETE FROM meta WHERE key = '{DeliveryChannelsMigration.DoneKey}';");
        Execute(host, $"INSERT INTO meta (key, value) VALUES ('{SubscriptionMigration.ResyncKey}', '1') ON CONFLICT (key) DO NOTHING;");
        foreach (string filter in Filters)
        {
            Execute(host, $$"""
                INSERT INTO filters (id, name, owner_user_id, visibility, built_in, conditions, revision, created_by, created_ms, updated_ms)
                VALUES ('{{filter}}', '{{filter}}', NULL, 'public', NULL, '{"version":1,"all":[]}', 1, NULL, 0, 0);
                """);
        }

        return host;
    }

    private static string User(ControlHostFixture host, string name) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    private static string Subscribe(ControlHostFixture host, string user, string filter, NoticeLevel level, params string[] channels)
    {
        string id = $"{user}-{filter}";
        Assert.True(host.Services.GetRequiredService<SubscriptionStore>().Add(
            new Subscription(id, user, filter, channels, level, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        return id;
    }

    private static void Execute(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private static Subscription Of(ControlHostFixture host, string id) => host.Services.GetRequiredService<SubscriptionStore>().Find(id)!;

    [Fact]
    public async Task Push_only_stays_push_only_and_every_subscription_follows()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera");
        string a = Subscribe(host, usera, "f-a", NoticeLevel.Normal, "push");
        string b = Subscribe(host, usera, "f-b", NoticeLevel.Normal, "push");

        DeliveryChannelsMove move = host.Services.GetRequiredService<DeliveryChannelsMigration>().Run()!;

        DeliverySettings settings = host.Services.GetRequiredService<DeliverySettingsStore>().Of(usera);
        Assert.True(settings.Delivers(NoticeLevel.Normal, "push"));
        Assert.False(settings.Delivers(NoticeLevel.Normal, "email"));
        Assert.True(settings.Delivers(NoticeLevel.Important, "email"));
        Assert.True(Of(host, a).FollowsLevel && Of(host, b).FollowsLevel);
        Assert.Equal("normal: push", Assert.Single(move.Users, user => user.UserId == usera).LevelsText);
    }

    [Fact]
    public async Task Most_subscriptions_set_the_level_and_the_others_keep_their_own_as_overrides()
    {
        await using ControlHostFixture host = await StartAsync();
        string userb = User(host, "userb"), userd = User(host, "userd"), usere = User(host, "usere");

        // Userb: two push only, one push and e-mail: e-mail off for normal, the third keeps its own.
        string ivanA = Subscribe(host, userb, "f-a", NoticeLevel.Normal, "push");
        string ivanB = Subscribe(host, userb, "f-b", NoticeLevel.Normal, "push");
        string ivanC = Subscribe(host, userb, "f-c", NoticeLevel.Normal, "push", "email");

        // Userd: a tie keeps e-mail on; the push only one keeps its own.
        string olgaA = Subscribe(host, userd, "f-a", NoticeLevel.Important, "push");
        string olgaB = Subscribe(host, userd, "f-b", NoticeLevel.Important, "push", "email");

        // Usere: critical by e-mail only: his critical level is e-mail, and the subscription follows it.
        string petrA = Subscribe(host, usere, "f-a", NoticeLevel.Critical, "email");

        DeliveryChannelsMove move = host.Services.GetRequiredService<DeliveryChannelsMigration>().Run()!;
        DeliverySettingsStore delivery = host.Services.GetRequiredService<DeliverySettingsStore>();

        Assert.False(delivery.Of(userb).Delivers(NoticeLevel.Normal, "email"));
        Assert.True(Of(host, ivanA).FollowsLevel && Of(host, ivanB).FollowsLevel);
        Assert.False(Of(host, ivanC).FollowsLevel);
        Assert.Equal(["push", "email"], Of(host, ivanC).Channels);

        Assert.True(delivery.Of(userd).Delivers(NoticeLevel.Important, "email"));
        Assert.False(Of(host, olgaA).FollowsLevel);
        Assert.True(Of(host, olgaB).FollowsLevel);

        Assert.Equal(["email"], DeliveryApiChannels(delivery.Of(usere), NoticeLevel.Critical));
        Assert.True(Of(host, petrA).FollowsLevel);

        Assert.Equal(2, move.Users.Where(user => user.UserId == userb || user.UserId == userd || user.UserId == usere).Sum(user => user.Overrides));
        Assert.Contains(move.Users, user => user.UserId == userb && user.LevelsText == "normal: push" && user.Overrides == 1);
    }

    private static string[] DeliveryApiChannels(DeliverySettings settings, NoticeLevel level) =>
        [.. Both.Where(channel => settings.Delivers(level, channel))];

    [Fact]
    public async Task Critical_keeps_the_channel_most_of_its_subscriptions_had()
    {
        await using ControlHostFixture host = await StartAsync();
        string userf = User(host, "userf");

        // Two of three by push: critical is push, and the e-mail one keeps its own.
        Subscribe(host, userf, "f-a", NoticeLevel.Critical, "push");
        Subscribe(host, userf, "f-b", NoticeLevel.Critical, "email");
        Subscribe(host, userf, "f-c", NoticeLevel.Critical, "push");

        host.Services.GetRequiredService<DeliveryChannelsMigration>().Run();

        Assert.True(host.Services.GetRequiredService<DeliverySettingsStore>().Of(userf).Delivers(NoticeLevel.Critical, "push"));
    }

    [Fact]
    public async Task A_user_who_saved_their_settings_keeps_them_and_the_rest_become_overrides()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera");
        DeliverySettingsStore delivery = host.Services.GetRequiredService<DeliverySettingsStore>();
        delivery.Save(usera, DeliverySettings.Default);
        string a = Subscribe(host, usera, "f-a", NoticeLevel.Normal, "push");
        string b = Subscribe(host, usera, "f-b", NoticeLevel.Normal, "push", "email");

        host.Services.GetRequiredService<DeliveryChannelsMigration>().Run();

        Assert.True(delivery.Of(usera).Delivers(NoticeLevel.Normal, "email"));
        Assert.False(Of(host, a).FollowsLevel);
        Assert.True(Of(host, b).FollowsLevel);
        Assert.Empty(Of(host, b).Channels);
    }

    [Fact]
    public async Task It_waits_for_the_camera_alarms_conversion_and_covers_what_it_made()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera");
        Subscribe(host, usera, "f-a", NoticeLevel.Normal, "push");
        DeliveryChannelsMigration migration = host.Services.GetRequiredService<DeliveryChannelsMigration>();

        // The conversion failed at the start (its key is not there): the move waits, whatever the order of start.
        Execute(host, $"DELETE FROM meta WHERE key = '{Bullseye.Control.Host.Alerts.CameraAlarmsMigration.DoneKey}';");
        Assert.Null(migration.Run());

        // It runs later; then the move.
        new Bullseye.Control.Host.Alerts.CameraAlarmsMigration(host.Services.GetRequiredService<ControlDatabase>(), host.Time, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).Run();
        Assert.NotNull(migration.Run());
        Assert.False(host.Services.GetRequiredService<DeliverySettingsStore>().Of(usera).Delivers(NoticeLevel.Normal, "email"));
    }

    [Fact]
    public async Task It_runs_once_and_waits_for_the_subscriptions()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera");
        Subscribe(host, usera, "f-a", NoticeLevel.Normal, "push");
        DeliveryChannelsMigration migration = host.Services.GetRequiredService<DeliveryChannelsMigration>();
        Execute(host, $"DELETE FROM meta WHERE key = '{SubscriptionMigration.ResyncKey}';");

        Assert.Null(migration.Run());
        Assert.True(host.Services.GetRequiredService<DeliverySettingsStore>().Of(usera).Delivers(NoticeLevel.Normal, "email"));

        Execute(host, $"INSERT INTO meta (key, value) VALUES ('{SubscriptionMigration.ResyncKey}', '1');");
        Assert.NotNull(migration.Run());
        Assert.Null(migration.Run());
    }

    [Fact]
    public async Task A_failure_leaves_nothing_half_done()
    {
        await using ControlHostFixture host = await StartAsync();
        string usera = User(host, "usera"), userb = User(host, "userb");
        string a = Subscribe(host, usera, "f-a", NoticeLevel.Normal, "push");
        Subscribe(host, userb, "f-a", NoticeLevel.Normal, "push");
        DeliveryChannelsMigration migration = host.Services.GetRequiredService<DeliveryChannelsMigration>();

        Assert.Throws<InvalidOperationException>(() => migration.Run(() => throw new InvalidOperationException("Cut off.")));

        Assert.True(host.Services.GetRequiredService<DeliverySettingsStore>().Of(usera).Delivers(NoticeLevel.Normal, "email"));
        Assert.False(Of(host, a).FollowsLevel);
        Assert.NotNull(migration.Run());
        Assert.True(Of(host, a).FollowsLevel);
    }
}
