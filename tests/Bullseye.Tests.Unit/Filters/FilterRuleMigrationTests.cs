using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// F4 (R5): today's alert rules become rules on their filters, once, in one transaction, after F3's copy: a priority rule from each
/// rule's priority, a keep-footage rule wherever its matches make "alert" footage today, an admin's live mute as the rules off
/// until it ends. Only admins write rules.
/// </summary>
public sealed class FilterRuleMigrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;

    public FilterRuleMigrationTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        Fill();
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    private static IReadOnlyList<Rule> Rules =>
    [
        new("r-door", "Front door", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById("z-porch")) },
            RuleTrigger.Enters, null, null, Priority.Urgent, true, null, false, false, "z-porch", [], 0),
        new("r-quiet", "Quiet one", true, null, RuleConditions.Any with { Labels = Pick.Only("car") },
            RuleTrigger.Enters, null, null, Priority.Normal, false, null, false, false, null, [], 1),
        new("r-off", "Switched off", false, null, RuleConditions.Any, RuleTrigger.Enters, null, null, Priority.Urgent, true, null, false, false, null, [], 2),
        new("r-events", "Camera events", true, BuiltinRules.CameraEvents, RuleConditions.Any,
            RuleTrigger.Enters, null, null, Priority.Normal, true, null, false, false, null, [], 3),
    ];

    [Fact]
    public void Each_rule_filter_gets_its_priority_and_keeps_footage_where_its_matches_did()
    {
        FilterRuleCopy? copy = Migration().Run();

        Assert.NotNull(copy);
        IReadOnlyList<FilterRule> all = new FilterRuleStore(_database, _time).All();

        // Every rule's filter gets its priority; the built-in camera events rule only that: its matches are no review item's, so never alert footage.
        Assert.Equal(Priority.Urgent, Params<PriorityParams>(all, "r-door", FilterRuleKinds.Priority).Level);
        Assert.Equal(Priority.Normal, Params<PriorityParams>(all, "r-quiet", FilterRuleKinds.Priority).Level);
        Assert.Equal(Priority.Normal, Params<PriorityParams>(all, "r-events", FilterRuleKinds.Priority).Level);
        Assert.Equal(["r-door", "r-off", "r-quiet"], all.Where(rule => rule.Kind == FilterRuleKinds.KeepFootage).Select(rule => rule.FilterId).Order(StringComparer.Ordinal));

        // A rule that does not push still made its review items alerts, so its footage is kept as before.
        Assert.Contains(all, rule => rule.FilterId == "r-quiet" && rule.Kind == FilterRuleKinds.KeepFootage && rule.On);

        // A rule switched off matched nothing: its rules are off.
        Assert.All(all.Where(rule => rule.FilterId == "r-off"), rule => Assert.False(rule.On));
        Assert.All(all.Where(rule => rule.FilterId != "r-off"), rule => Assert.True(rule.On));

        // Made by the migration, with ids every box gives alike.
        Assert.All(all, rule => Assert.Null(rule.MadeByUserId));
        Assert.Equal(all.Count, all.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(7, copy.Made);
    }

    [Fact]
    public void An_admins_live_mute_turns_the_rules_off_until_it_ends_and_a_viewers_stays_their_pause()
    {
        Migration().Run();
        IReadOnlyList<FilterRule> all = new FilterRuleStore(_database, _time).All();

        // Ada and Bob (admins) muted the door rule for two hours and for one: off until the later end; on by itself after.
        Assert.All(all.Where(rule => rule.FilterId == "r-door"), rule => Assert.Equal(Now.AddHours(2), rule.OffUntil));
        Assert.All(all.Where(rule => rule.FilterId == "r-door"), rule => Assert.False(rule.Acts(Now.AddHours(1))));
        Assert.All(all.Where(rule => rule.FilterId == "r-door"), rule => Assert.True(rule.Acts(Now.AddHours(2))));

        // Anna (viewer) muted the quiet rule: her own pause (F3), never the rules of everyone.
        Assert.All(all.Where(rule => rule.FilterId == "r-quiet"), rule => Assert.Null(rule.OffUntil));

        // An ended mute turns nothing off.
        Assert.All(all.Where(rule => rule.FilterId == "r-events"), rule => Assert.Null(rule.OffUntil));
    }

    [Fact]
    public void It_runs_once_after_the_subscriptions_and_a_rule_with_no_filter_yet_waits_for_F5()
    {
        Execute($"DELETE FROM meta WHERE key = '{SubscriptionMigration.DoneKey}';");
        Assert.Null(Migration().Run());
        Assert.Empty(new FilterRuleStore(_database, _time).All());

        // A rule made after F1's copy has no filter: it joins F3's pending list, which F5 syncs.
        Execute($"INSERT INTO meta (key, value) VALUES ('{SubscriptionMigration.DoneKey}', '1'), ('{SubscriptionMigration.PendingKey}', '[\"r-earlier\"]');");
        _database.Write((connection, transaction) =>
        {
            new AlertRuleStore(_database, _time).Insert(connection, transaction, Rules[1] with { Id = "r-late", Name = "Late", Position = 9 });
            return 0;
        });

        FilterRuleCopy? copy = Migration().Run();
        Assert.Equal(["r-late"], copy!.PendingRules);
        Assert.Equal(["r-earlier", "r-late"], JsonSerializer.Deserialize<string[]>(Meta(SubscriptionMigration.PendingKey)!)!);
        Assert.DoesNotContain(new FilterRuleStore(_database, _time).All(), rule => rule.FilterId == "r-late");
        Assert.NotNull(Meta(FilterRuleMigration.DoneKey));

        int count = new FilterRuleStore(_database, _time).All().Count;
        Assert.Null(Migration().Run());
        Assert.Equal(count, new FilterRuleStore(_database, _time).All().Count);
    }

    [Fact]
    public void A_failed_migration_writes_nothing_and_never_stops_the_host()
    {
        Execute("DROP TABLE rule_mutes;");
        FilterRuleMigration migration = Migration();

        Assert.True(migration.StartAsync(CancellationToken.None).IsCompletedSuccessfully);
        Assert.Empty(new FilterRuleStore(_database, _time).All());
        Assert.Null(Meta(FilterRuleMigration.DoneKey));
    }

    [Fact]
    public void Only_admins_write_rules()
    {
        var store = new FilterRuleStore(_database, _time);
        User admin = User.Admin("ada");
        User editor = User.Editor("ed", CameraScope.All, CameraScope.All);
        User viewer = User.Viewer("anna", CameraScope.All);

        Assert.Equal(FilterRuleRefusal.NotAdmin, store.Add(editor, "r-door", FilterRuleKinds.KeepFootage, new KeepFootageParams()).Refusal);
        Assert.Equal(FilterRuleRefusal.NotAdmin, store.Add(viewer, "r-door", FilterRuleKinds.Priority, new PriorityParams(Priority.Urgent)).Refusal);
        Assert.Empty(store.All());

        (FilterRule? made, FilterRuleRefusal refusal) = store.Add(admin, "r-door", FilterRuleKinds.KeepFootage, new KeepFootageParams());
        Assert.Equal(FilterRuleRefusal.None, refusal);
        Assert.Equal(("r-door", "ada", true), (made!.FilterId, made.MadeByUserId, made.On));
        Assert.Equal(FilterRuleRefusal.NoFilter, store.Add(admin, "nope", FilterRuleKinds.KeepFootage, new KeepFootageParams()).Refusal);

        Assert.Equal(FilterRuleRefusal.NotAdmin, store.Turn(viewer, made.Id, on: false, offUntil: null));
        Assert.Equal(FilterRuleRefusal.NotAdmin, store.Remove(editor, made.Id));
        Assert.True(Assert.Single(store.All()).On);

        Assert.Equal(FilterRuleRefusal.None, store.Turn(admin, made.Id, on: true, offUntil: Now.AddHours(1)));
        Assert.Equal(Now.AddHours(1), Assert.Single(store.All()).OffUntil);
        Assert.Equal(FilterRuleRefusal.None, store.Remove(admin, made.Id));
        Assert.Empty(store.All());
    }

    [Fact]
    public void A_rule_goes_with_its_filter_and_a_kind_this_release_does_not_know_is_kept()
    {
        Migration().Run();
        Execute("""
            INSERT INTO filter_rules (id, filter_id, kind, params, enabled, off_until_ms, made_by_user_id, created_ms, updated_ms)
            VALUES ('later', 'r-quiet', 'webhook', '{"version":1,"url":"https://example.invalid/"}', 1, NULL, NULL, 0, 0);
            """);
        FilterRule later = Assert.Single(new FilterRuleStore(_database, _time).All(), rule => rule.Id == "later");
        Assert.Equal(("webhook", (FilterRuleParams?)null), (later.Kind, later.Params));
        Assert.False(later.Acts(Now));

        Execute("DELETE FROM filters WHERE id = 'r-quiet';");
        Assert.DoesNotContain(new FilterRuleStore(_database, _time).All(), rule => rule.FilterId == "r-quiet");
    }

    private static T Params<T>(IReadOnlyList<FilterRule> all, string filter, string kind)
        where T : FilterRuleParams => Assert.IsType<T>(Assert.Single(all, rule => rule.FilterId == filter && rule.Kind == kind).Params);

    private FilterRuleMigration Migration() => new(_database, _time, NullLogger.Instance);

    private void Fill()
    {
        _database.Write((connection, transaction) =>
        {
            Run(connection, transaction, """
                INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES
                    ('ada', 'ada', 'ada', 'x', 'admin', 0), ('bob', 'bob', 'bob', 'x', 'admin', 0), ('anna', 'anna', 'anna', 'x', 'viewer', 0);
                """);
            var rules = new AlertRuleStore(_database, _time);
            foreach (Rule rule in Rules)
            {
                rules.Insert(connection, transaction, rule);
            }

            Run(connection, transaction, $"""
                INSERT INTO meta (key, value) VALUES ('{DayOneMigration.DoneKey}', '1');
                INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES
                    ('ada', 'r-door', {Now.AddHours(2).ToUnixTimeMilliseconds()}), ('bob', 'r-door', {Now.AddHours(1).ToUnixTimeMilliseconds()}),('anna', 'r-quiet', {Now.AddHours(1).ToUnixTimeMilliseconds()}),
                    ('ada', 'r-events', {Now.AddMinutes(-1).ToUnixTimeMilliseconds()});
                """);
            FilterMigration.Copy(connection, transaction, Now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, Now);
            Run(connection, transaction, $"""
                INSERT INTO meta (key, value) VALUES ('{FilterMigration.DoneKey}', '1'), ('{FilterFactsBackfill.DoneKey}', '1'), ('{SubscriptionMigration.DoneKey}', '1');
                """);
            return 0;
        });
    }

    private string? Meta(string key) => Scalar($"SELECT value FROM meta WHERE key = '{key}';") as string;

    private object? Scalar(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private void Execute(string sql) => _database.Write((connection, transaction) =>
    {
        Run(connection, transaction, sql);
        return 0;
    });

    private static void Run(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
