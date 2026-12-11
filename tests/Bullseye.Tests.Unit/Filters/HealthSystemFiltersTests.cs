using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A box that moved to subscriptions before the health notices existed has no system filters for them: once, at start, they are made, and the
/// admins subscribed as a new admin is.
/// </summary>
public sealed class HealthSystemFiltersTests
{
    private static string AddUser(ControlHostFixture host, string name, Role role) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, role, PermissionRules.DefaultFor(role), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    private static string AdminId(ControlHostFixture host) =>
        host.Services.GetRequiredService<AccountStore>().ListUsers().First(user => user.Role == Role.Admin).Id;

    private static string InHealth => string.Join(", ", HealthSystemFilters.Triggers.Select(trigger => $"'{SystemFilters.IdOf(trigger)}'"));

    /// <summary>The box as it was before the health notices: none of their filters or subscriptions, and this run not done.</summary>
    private static void AsBefore(ControlHostFixture host) => Execute(host,
        $"DELETE FROM subscriptions WHERE filter_id IN ({InHealth}); DELETE FROM filter_places WHERE filter_id IN ({InHealth}); "
        + $"DELETE FROM filter_rules WHERE filter_id IN ({InHealth}); DELETE FROM filter_audiences WHERE filter_id IN ({InHealth}); UPDATE filters SET built_in = NULL WHERE id IN ({InHealth}); DELETE FROM filters WHERE id IN ({InHealth}); DELETE FROM meta WHERE key = '{HealthSystemFilters.DoneKey}';");

    private static HealthSystemFilters Run(ControlHostFixture host) =>
        new(host.Services.GetRequiredService<ControlDatabase>(), host.Time, NullLogger.Instance);

    private static int Count(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });

    private static void Execute(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_box_tells_each_user_every_system_notice_by_exactly_the_default_channels(bool isAdmin)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string user = isAdmin ? AdminId(host) : AddUser(host, "vic", Role.Viewer);
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        DeliverySettings delivery = host.Services.GetRequiredService<DeliverySettingsStore>().Of(user);

        // Whatever a level's channels came out as, each notice goes by what the defaults say: nothing that was push only starts e-mailing.
        foreach (RuleSetting row in NotificationRules.Defaults(isAdmin).Where(row => !NotificationTriggers.IsCameraEvent(row.Trigger)))
        {
            Subscription? had = subscriptions.Of(user, SystemFilters.IdOf(row.Trigger));
            (bool Push, bool Email) told = had is null ? (false, false) : had.FollowsLevel
                ? (delivery.Delivers(had.Level, "push"), delivery.Delivers(had.Level, "email"))
                : (had.Channels.Contains("push"), had.Channels.Contains("email"));
            Assert.True((row.Push, row.Email) == told, $"{row.Trigger}: defaults {(row.Push, row.Email)}, told {told}");
        }
    }

    [Fact]
    public async Task MigratedBoxGetsHealthFilters()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string viewer = AddUser(host, "userf", Role.Viewer);
        AsBefore(host);
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InHealth});"));

        HealthFiltersMade? made = Run(host).Run();

        Assert.Equal(10, made!.Filters);
        Assert.Equal(10, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InHealth});"));
        Filter down = host.Services.GetRequiredService<FilterStore>().Find(SystemFilters.IdOf(NotificationTriggers.CameraStreamDown))!;
        Assert.Equal(("Camera stream down", "system:camera_stream_down"), (down.Name, down.BuiltIn));
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        Assert.Equal(["push", "email"], subscriptions.Of(AdminId(host), SystemFilters.IdOf(NotificationTriggers.CameraStreamDown))!.Channels);
        Assert.Equal(["push"], subscriptions.Of(AdminId(host), SystemFilters.IdOf(NotificationTriggers.RecordingGaps))!.Channels);
        Assert.Null(subscriptions.Of(AdminId(host), SystemFilters.IdOf(NotificationTriggers.RecordingDegradedEnded)));
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM subscriptions WHERE user_id = '{viewer}' AND filter_id IN ({InHealth});"));
    }

    [Fact]
    public async Task RunsOnce()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AsBefore(host);
        Assert.NotNull(Run(host).Run());
        int subscriptions = Count(host, "SELECT COUNT(*) FROM subscriptions;");

        Assert.Null(Run(host).Run());
        Assert.Equal(subscriptions, Count(host, "SELECT COUNT(*) FROM subscriptions;"));
    }

    [Fact]
    public async Task WaitsForSubscriptionMigration()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AsBefore(host);
        Execute(host, $"DELETE FROM meta WHERE key = '{SubscriptionMigration.DoneKey}';");

        Assert.Null(Run(host).Run());
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InHealth});"));
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM meta WHERE key = '{HealthSystemFilters.DoneKey}';"));
    }

    [Fact]
    public async Task AFailureWritesNothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AsBefore(host);

        Assert.Throws<InvalidOperationException>(() => Run(host).Run(() => throw new InvalidOperationException("test")));

        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InHealth});"));
        Assert.NotNull(Run(host).Run());
    }

    [Fact]
    public async Task NewAdminGetsHealthDefaults()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AsBefore(host);
        Run(host).Run();

        string ada = AddUser(host, "ada", Role.Admin);

        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        Assert.Equal(["push"], subscriptions.Of(ada, SystemFilters.IdOf(NotificationTriggers.RecordingGaps))!.Channels);
        Assert.Null(subscriptions.Of(ada, SystemFilters.IdOf(NotificationTriggers.RecordingDegraded)));

        // A migrated admin's rows are the rows a new admin gets.
        foreach (string trigger in HealthSystemFilters.Triggers)
        {
            Subscription? migrated = subscriptions.Of(AdminId(host), SystemFilters.IdOf(trigger));
            Subscription? fresh = subscriptions.Of(ada, SystemFilters.IdOf(trigger));
            Assert.Equal(migrated is null, fresh is null);
            if (migrated is null || fresh is null)
            {
                continue;
            }

            Assert.Equal(
                (string.Join(",", migrated.Channels), migrated.FollowsLevel, migrated.Level, migrated.Nudge, migrated.Break, migrated.SetBy, migrated.PausedUntil),
                (string.Join(",", fresh.Channels), fresh.FollowsLevel, fresh.Level, fresh.Nudge, fresh.Break, fresh.SetBy, fresh.PausedUntil));
        }
    }
}
