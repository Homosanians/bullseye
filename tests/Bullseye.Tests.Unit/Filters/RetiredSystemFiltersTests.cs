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
/// The detector's old system filters (<c>system:server_analytics.&lt;label&gt;</c>) never fire: every alert names its rule. Once, at start, they go
/// with their subscriptions and places.
/// </summary>
public sealed class RetiredSystemFiltersTests
{
    private static readonly string[] Retired = ["server_analytics.person", "server_analytics.vehicle", "server_analytics.animal"];

    private static string User(ControlHostFixture host, string name) => host.Services.GetRequiredService<AccountStore>()
        .CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    /// <summary>A box as the old seeding left it: the three filters, each placed and subscribed by the user, and the camera offline filter too.</summary>
    private static void Seed(ControlHostFixture host, string user)
    {
        ControlDatabase database = host.Services.GetRequiredService<ControlDatabase>();
        DateTimeOffset now = host.Time.GetUtcNow();
        database.Write((connection, transaction) =>
        {
            Dictionary<string, Filter> filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
            foreach (string trigger in Retired.Append(NotificationTriggers.CameraOffline))
            {
                string id = SystemFilters.IdOf(trigger);
                if (!filters.ContainsKey(id))
                {
                    FilterStore.Insert(connection, transaction, new Filter(id, SystemFilters.NameOf(trigger), null, FilterVisibility.Public,
                        SystemFilters.BuiltInOf(trigger), SystemFilters.ConditionsOf(trigger), 1, null, now, now));
                }

                FilterStore.Place(connection, transaction, user, id);
            }

            Execute(connection, transaction, $"DELETE FROM meta WHERE key = '{RetiredSystemFilters.DoneKey}';");
            return 0;
        });

        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        // Her role's defaults gave her the camera offline subscription already.
        Assert.NotNull(subscriptions.Of(user, SystemFilters.IdOf(NotificationTriggers.CameraOffline)));
        foreach (string trigger in Retired)
        {
            Assert.True(subscriptions.Add(new Subscription(Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()), user, SystemFilters.IdOf(trigger), ["push"],
                NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)));
        }
    }

    private static int Count(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string InRetired => string.Join(", ", Retired.Select(trigger => $"'{SystemFilters.IdOf(trigger)}'"));

    [Fact]
    public async Task The_three_filters_go_with_their_subscriptions_and_places_once_and_audited()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string usera = User(host, "usera");
        Seed(host, usera);
        var audit = new KeptAudit();
        var migration = new RetiredSystemFilters(host.Services.GetRequiredService<ControlDatabase>(), NullLogger.Instance, audit);

        await migration.StartAsync(CancellationToken.None);

        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InRetired});"));
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM subscriptions WHERE filter_id IN ({InRetired});"));
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filter_places WHERE filter_id IN ({InRetired});"));
        // Every other filter stays, the camera offline one with its subscription and place.
        string offline = SystemFilters.IdOf(NotificationTriggers.CameraOffline);
        Assert.Equal(1, Count(host, $"SELECT COUNT(*) FROM subscriptions WHERE filter_id = '{offline}' AND user_id = '{usera}';"));
        Assert.Equal(1, Count(host, $"SELECT COUNT(*) FROM filter_places WHERE filter_id = '{offline}' AND user_id = '{usera}';"));
        AuditEntry entry = Assert.Single(audit.Entries);
        Assert.Equal((AuditActions.FilterChanged, "system"), (entry.Action, entry.ActorKind));

        // Once: a second start does nothing and writes nothing.
        Assert.Null(migration.Run());
        await migration.StartAsync(CancellationToken.None);
        Assert.Single(audit.Entries);
    }

    [Fact]
    public async Task A_box_without_them_is_marked_done_with_no_audit()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            Execute(connection, transaction, $"DELETE FROM meta WHERE key = '{RetiredSystemFilters.DoneKey}';");
            return 0;
        });
        var audit = new KeptAudit();
        var migration = new RetiredSystemFilters(host.Services.GetRequiredService<ControlDatabase>(), NullLogger.Instance, audit);

        await migration.StartAsync(CancellationToken.None);

        Assert.Empty(audit.Entries);
        Assert.Equal(1, Count(host, $"SELECT COUNT(*) FROM meta WHERE key = '{RetiredSystemFilters.DoneKey}';"));
        Assert.Null(migration.Run());
    }

    [Fact]
    public async Task A_failure_leaves_everything_and_the_next_start_tries_again()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        string usera = User(host, "usera");
        Seed(host, usera);
        var migration = new RetiredSystemFilters(host.Services.GetRequiredService<ControlDatabase>(), NullLogger.Instance);

        Assert.Throws<InvalidOperationException>(() => migration.Run(() => throw new InvalidOperationException("disk gone")));

        Assert.Equal(3, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InRetired});"));
        Assert.Equal(3, Count(host, $"SELECT COUNT(*) FROM subscriptions WHERE filter_id IN ({InRetired});"));
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM meta WHERE key = '{RetiredSystemFilters.DoneKey}';"));
        RetiredFilters removed = migration.Run()!;
        Assert.Equal((3, 3), (removed.Filters, removed.Subscriptions));
        Assert.True(removed.Places >= 3);
    }

    [Fact]
    public async Task A_new_box_has_none_of_them()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filters WHERE built_in LIKE 'system:server\\_analytics.%' ESCAPE '\\';"));
        Assert.Equal(1, Count(host, $"SELECT COUNT(*) FROM meta WHERE key = '{RetiredSystemFilters.DoneKey}';"));
    }

    [Fact]
    public async Task An_audit_that_fails_after_the_removal_is_logged_as_the_audits_alone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        Seed(host, User(host, "usera"));
        var logged = new KeptLogger();
        var migration = new RetiredSystemFilters(host.Services.GetRequiredService<ControlDatabase>(), logged, new ThrowingAudit());

        await migration.StartAsync(CancellationToken.None);

        // The filters are gone and the key written: the log never says nothing was changed.
        Assert.Equal(0, Count(host, $"SELECT COUNT(*) FROM filters WHERE id IN ({InRetired});"));
        Assert.Null(migration.Run());
        Assert.Contains(logged.Lines, line => line.Contains("removed 3 system filters", StringComparison.Ordinal));
        Assert.Contains(logged.Lines, line => line.Contains("audit", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logged.Lines, line => line.Contains("nothing was changed", StringComparison.Ordinal));
    }

    private sealed class ThrowingAudit : IAuditLog
    {
        public void Write(AuditEntry entry) => throw new InvalidOperationException("The audit queue is gone.");
    }

    private sealed class KeptLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }

    private sealed class KeptAudit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public void Write(AuditEntry entry) => Entries.Add(entry);
    }
}
