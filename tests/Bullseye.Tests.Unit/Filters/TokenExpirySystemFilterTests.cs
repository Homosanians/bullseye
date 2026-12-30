using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A server that moved to subscriptions before access tokens could expire has no system filter for their warning: once, at start, it is made
/// and the administrators are subscribed as a new one is.
/// </summary>
public sealed class TokenExpirySystemFilterTests
{
    private static readonly string Id = SystemFilters.IdOf(NotificationTriggers.AccessTokenExpiring);

    private static void AsBefore(ControlHostFixture host) => Execute(host,
        $"DELETE FROM subscriptions WHERE filter_id = '{Id}'; DELETE FROM filter_places WHERE filter_id = '{Id}'; DELETE FROM filter_rules WHERE filter_id = '{Id}'; "
        + $"DELETE FROM filter_audiences WHERE filter_id = '{Id}'; UPDATE filters SET built_in = NULL WHERE id = '{Id}'; DELETE FROM filters WHERE id = '{Id}'; "
        + $"DELETE FROM meta WHERE key = '{TokenExpirySystemFilter.DoneKey}';");

    private static void Execute(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private static bool Run(ControlHostFixture host) =>
        new TokenExpirySystemFilter(host.Services.GetRequiredService<ControlDatabase>(), host.Time, NullLogger.Instance).Run();

    private static string AddUser(ControlHostFixture host, string name, Role role) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, role, PermissionRules.DefaultFor(role), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    [Fact]
    public async Task A_server_that_moved_before_gets_the_filter_once_and_its_administrators_are_told_by_push()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string ada = AddUser(host, "Ada", Role.Admin);
        string vera = AddUser(host, "Vera", Role.Viewer);
        AsBefore(host);
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        Assert.Null(filters.Find(Id));

        Assert.True(Run(host));

        Filter made = filters.Find(Id)!;
        Assert.Equal(("Access token expiring", "system:access_token_expiring"), (made.Name, made.BuiltIn));
        Assert.Equal(["push"], subscriptions.Of(ada, Id)!.Channels);
        Assert.Null(subscriptions.Of(vera, Id));

        // Once: whoever leaves it is not subscribed again.
        Execute(host, $"DELETE FROM subscriptions WHERE filter_id = '{Id}';");
        Assert.False(Run(host));
        Assert.Null(subscriptions.Of(ada, Id));
    }

    [Fact]
    public async Task What_it_made_at_the_start_is_in_the_log_and_the_audit_log_once()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddUser(host, "Ada", Role.Admin);
        AsBefore(host);
        var logs = new CapturedLogs();
        var audit = new Entries();
        TokenExpirySystemFilter Filter() => new(host.Services.GetRequiredService<ControlDatabase>(), host.Time, logs.CreateLogger("test"), audit);

        await Filter().StartAsync(CancellationToken.None);
        await Filter().StartAsync(CancellationToken.None);

        AuditEntry entry = Assert.Single(audit.All);
        Assert.Equal((AuditActions.FilterChanged, "system"), (entry.Action, entry.ActorKind));
        Assert.Equal("Made the system filter for access tokens about to expire, and 2 subscriptions of the admins to it.", entry.Description);
        Assert.Equal("Notifications: made the system filter for access tokens about to expire, and 2 admin subscriptions to it", Assert.Single(logs.Lines).Message);
    }

    [Fact]
    public async Task A_server_that_has_the_filter_already_says_nothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        Execute(host, $"DELETE FROM meta WHERE key = '{TokenExpirySystemFilter.DoneKey}';");
        var logs = new CapturedLogs();
        var audit = new Entries();

        await new TokenExpirySystemFilter(host.Services.GetRequiredService<ControlDatabase>(), host.Time, logs.CreateLogger("test"), audit).StartAsync(CancellationToken.None);

        Assert.Empty(audit.All);
        Assert.Empty(logs.Lines);
    }

    private sealed class Entries : IAuditLog
    {
        public List<AuditEntry> All { get; } = [];

        public void Write(AuditEntry entry) => All.Add(entry);
    }

    [Fact]
    public async Task It_waits_for_the_move_to_subscriptions()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AsBefore(host);
        Execute(host, $"DELETE FROM meta WHERE key = '{SubscriptionMigration.DoneKey}';");

        Assert.False(Run(host));
        Assert.Null(host.Services.GetRequiredService<FilterStore>().Find(Id));

        Execute(host, $"INSERT INTO meta (key, value) VALUES ('{SubscriptionMigration.DoneKey}', '1');");
        Assert.True(Run(host));
    }
}
