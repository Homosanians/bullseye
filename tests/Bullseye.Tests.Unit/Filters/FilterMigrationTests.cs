using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A project decision, the filters copy: a box with today's rules, views, mutes, matrix rows and review marks becomes a box with filters, and loses nothing. The
/// fixture starts at schema 16 (before filters) and opens at the latest, as an update does.
/// </summary>
public sealed class FilterMigrationTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);

    private static readonly string[] Users = ["usera", "userb"];
    private static readonly string[] ControlTables = ["alert_rules", "feed_views", "rule_mutes", "notification_rules", "users"];
    private static readonly string[] LogTables = ["alert_matches", "alert_marks"];

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly ControlDatabase _database;
    private readonly LogDatabase _log;

    public FilterMigrationTests()
    {
        string path = Path.Combine(_directory.Path, ControlDatabase.FileName);
        using (ControlDatabase before = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(16)]))
        {
            Fill(before);
        }

        _database = ControlDatabase.Open(path);
        // The rules are written through today's store, so at today's schema (no migration between touches them).
        FillRules(_database);
        _log = LogDatabase.Open(Path.Combine(_directory.Path, "log.sqlite"), _time, NullLogger.Instance);
        FillLog(_log);
    }

    public void Dispose()
    {
        _database.Dispose();
        _log.Dispose();
        _directory.Dispose();
    }

    private static WeekSchedule Nights
    {
        get
        {
            string night = new([.. Enumerable.Range(0, 24).Select(hour => hour >= 22 || hour < 6 ? '1' : '0')]);
            Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(night, 7)], out WeekSchedule? schedule));
            return schedule;
        }
    }

    /// <summary>The rules: one made from a zone, one by camera and label with a least score and a schedule, a Stays rule, the built-in one.</summary>
    private static IReadOnlyList<Rule> Rules =>
    [
        new("r-door", "Front door", true, null,
            RuleConditions.Any with { Cameras = Pick.Only("door"), Zones = Pick.Only(ZonePick.ByName("Porch")), Labels = Pick.Only("person") },
            RuleTrigger.Enters, null, null, NoticeLevel.Critical, true, null, true, true, "z-porch", ["server_analytics.person"], 0),
        new("r-cars", "Cars at night", true, null,
            RuleConditions.Any with { Labels = Pick.Only("car"), Cameras = new Pick<string>([], ["yard"]) },
            RuleTrigger.Enters, Nights, 0.6, NoticeLevel.Normal, false, TimeSpan.FromMinutes(5), false, false, null, [], 1),
        new("r-stays", "Loitering", false, null,
            RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById("z-drive")) },
            new RuleTrigger(RuleTriggerKind.Stays, 30), null, null, NoticeLevel.Normal, true, null, false, false, null, [], 2),
        new("r-events", "Camera events", true, BuiltinRules.CameraEvents, RuleConditions.Any,
            RuleTrigger.Enters, null, null, NoticeLevel.Normal, false, null, false, false, null, [], 3),
    ];

    [Fact]
    public void Every_rule_becomes_a_public_filter_of_its_id_belonging_to_the_box()
    {
        FilterCopy? copy = Migration().Run();

        Assert.Equal(new FilterCopy(4, 2, 0, (2 * (2 + 4)) + 2, 1), copy);
        var filters = new FilterStore(_database, _time).All().ToDictionary(filter => filter.Id);
        foreach (Rule rule in Rules)
        {
            Filter filter = filters[rule.Id];
            Assert.Equal((rule.Name, (string?)null, FilterVisibility.Public, (string?)null, 1),
                (filter.Name, filter.OwnerUserId, filter.Visibility, filter.BuiltIn, filter.Revision));
            Assert.Equal(FilterMigrationMap.FromRule(rule).ToJson(), filter.Conditions!.ToJson());
        }

        // The rule from a zone: camera, a person in the Porch (one object), the whole picture while the PTZ is away.
        Assert.Equal(
            """{"version":1,"all":[{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"label","include":["person"],"leaveOut":[]},{"kind":"zone","include":[{"name":"Porch"}],"leaveOut":[]}]}""",
            filters["r-door"].Conditions!.ToJson());

        // The least score and the schedule are conditions; the break, push and priority are not, and stay on the rule.
        Assert.Equal(
            """{"version":1,"all":[{"kind":"camera","include":[],"leaveOut":["yard"]},{"kind":"label","include":["car"],"leaveOut":[],"minConfidence":0.6},{"kind":"time","days":["111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011"]}]}""",
            filters["r-cars"].Conditions!.ToJson());

        // The camera events rule: the cameras' own events, never our detector's.
        Assert.Equal(
            """{"version":1,"all":[{"kind":"source","include":[],"leaveOut":["server_analytics","server_motion"]}]}""",
            filters["r-events"].Conditions!.ToJson());
    }

    [Fact]
    public void The_backfill_gives_each_rule_filter_its_facts_by_id_and_raises_its_revision_once()
    {
        // The facts backfill: Stays gets its dwell, Enters "entered moving", a rule with no zone its first confirmed step,
        // the schedule is read at the moment of the match, the built-in rule is counted.
        FilterFactsBackfill backfill = Backfill();
        Assert.Null(backfill.Run());
        Migration().Run();

        Assert.Equal(4, backfill.Run());

        var filters = new FilterStore(_database, _time).All().ToDictionary(filter => filter.Id);
        foreach (Rule rule in Rules)
        {
            Assert.Equal((2, FilterMigrationMap.WithFacts(rule).ToJson()), (filters[rule.Id].Revision, filters[rule.Id].Conditions!.ToJson()));
        }

        Assert.Equal(
            """{"version":1,"all":[{"kind":"camera","include":["door"],"leaveOut":[]},{"kind":"label","include":["person"],"leaveOut":[]},{"kind":"zone","include":[{"name":"Porch"}],"leaveOut":[]},{"kind":"moving","zones":[{"name":"Porch"}]}]}""",
            filters["r-door"].Conditions!.ToJson());
        Assert.Equal(
            """{"version":1,"all":[{"kind":"camera","include":[],"leaveOut":["yard"]},{"kind":"label","include":["car"],"leaveOut":[],"minConfidence":0.6},{"kind":"first_step","days":["111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011","111111000000000000000011"],"minScore":0.6}]}""",
            filters["r-cars"].Conditions!.ToJson());
        Assert.Equal(
            """{"version":1,"all":[{"kind":"zone","include":[{"id":"z-drive"}],"leaveOut":[]},{"kind":"dwell","zones":[{"id":"z-drive"}],"seconds":30}]}""",
            filters["r-stays"].Conditions!.ToJson());
        Assert.Equal("""{"version":1,"all":[{"kind":"counted"}]}""", filters["r-events"].Conditions!.ToJson());

        // Once: a second start changes nothing, and the views and built-ins were never touched.
        Assert.Null(backfill.Run());
        Assert.Equal(0, _database.Write((connection, transaction) => FilterFactsBackfill.Fill(connection, transaction, _time.GetUtcNow())));
        Assert.All(new FilterStore(_database, _time).All().Where(filter => !Rules.Any(rule => rule.Id == filter.Id)), filter => Assert.Equal(1, filter.Revision));
    }

    [Fact]
    public void The_backfill_reads_the_rule_of_the_moment_and_leaves_a_filter_whose_rule_is_gone()
    {
        Migration().Run();
        _database.Write((connection, transaction) =>
        {
            AlertRuleStore store = new(_database, _time);
            store.Update(connection, transaction, Rules[2] with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 45) });
            Execute(connection, transaction, "DELETE FROM alert_rules WHERE id = 'r-cars';");
            return 0;
        });

        Assert.Equal(3, Backfill().Run());

        var filters = new FilterStore(_database, _time).All().ToDictionary(filter => filter.Id);
        Assert.Contains("\"seconds\":45", filters["r-stays"].Conditions!.ToJson(), StringComparison.Ordinal);
        Assert.Equal(1, filters["r-cars"].Revision);
    }

    private FilterFactsBackfill Backfill() => new(_database, _time, NullLogger.Instance);

    [Fact]
    public void A_rule_s_creator_is_read_from_the_audit_s_created_entry()
    {
        Migration().Run();

        FilterStore store = new(_database, _time);

        // By the rule's id where the entry names it, else by the rule's name in the words; an "updated" entry never counts.
        Assert.Equal("usera", store.Find("r-door")!.CreatedBy);
        Assert.Equal("userb", store.Find("r-cars")!.CreatedBy);
        Assert.Null(store.Find("r-stays")!.CreatedBy);
        Assert.Null(store.Find("r-events")!.CreatedBy);
    }

    [Fact]
    public void A_view_with_a_rule_or_priority_list_waits_for_F5_and_is_never_written_wrong()
    {
        FilterCopy copy = Migration().Run()!;

        FilterStore store = new(_database, _time);
        Assert.Equal(1, copy.Pending);
        Assert.Null(store.Find("v-usera-cars"));
        Assert.DoesNotContain(store.Places("usera"), place => place.FilterId == "v-usera-cars");
        using (SqliteConnection connection = _database.Connect())
        {
            Assert.Equal(["v-usera-cars"], FilterMigration.PendingViews(connection, null));
        }

        // The view itself stays as it was, for its route and for the sync.
        Assert.Single(Column(_database.Connect(), "SELECT id FROM feed_views WHERE id = 'v-usera-cars';"));

        // A second copy skips it again and keeps it pending.
        FilterCopy again = _database.Write((connection, transaction) => FilterMigration.Copy(connection, transaction, Now, new Dictionary<string, string>()));
        Assert.Equal(1, again.Pending);
        Assert.Null(store.Find("v-usera-cars"));
    }

    [Fact]
    public async Task A_failure_of_any_kind_is_logged_and_the_start_goes_on()
    {
        // Not a database error: a clock that fails.
        var migration = new FilterMigration(_database, _log, new BrokenClock(), NullLogger.Instance);

        await migration.StartAsync(CancellationToken.None);

        Assert.False(migration.HasRun());
    }

    [Fact]
    public void Every_view_becomes_a_private_filter_of_its_owner_over_detections()
    {
        Migration().Run();

        FilterStore store = new(_database, _time);
        Filter street = store.Find("v-usera-street")!;
        Assert.Equal(("No street", "usera", FilterVisibility.Private, "usera", 1), (street.Name, street.OwnerUserId, street.Visibility, street.CreatedBy, street.Revision));
        Assert.Equal(
            """{"version":1,"all":[{"kind":"label","include":[],"leaveOut":[]},{"kind":"zone","include":[],"leaveOut":[{"name":"Street"}]}]}""",
            street.Conditions!.ToJson());

        // Userb cannot use Usera's filters; both use the built-ins and the public ones.
        Assert.Equal(["v-userb-people"], store.Usable("userb").Where(filter => filter.Visibility == FilterVisibility.Private).Select(filter => filter.Id));
        Assert.Equal(1, store.PrivateCount("usera"));
        Assert.Contains(store.Usable("userb"), filter => filter.Id == "r-door");
    }

    [Fact]
    public void Every_user_gets_places_in_today_s_order()
    {
        Migration().Run();

        FilterStore store = new(_database, _time);
        Assert.Equal(
            [BuiltInFilters.AllEventsId, BuiltInFilters.DetectionsId, "r-door", "r-cars", "r-stays", "r-events", "v-usera-street"],
            store.Places("usera").Select(place => place.FilterId));
        Assert.Equal(
            [BuiltInFilters.AllEventsId, BuiltInFilters.DetectionsId, "r-door", "r-cars", "r-stays", "r-events", "v-userb-people"],
            store.Places("userb").Select(place => place.FilterId));
        Assert.All(store.Places("usera"), place => Assert.False(place.Pinned || place.Hidden));
        Assert.Equal(Enumerable.Range(0, 7), store.Places("usera").Select(place => place.Position));
    }

    [Fact]
    public void The_old_tables_mutes_matrix_rows_and_marks_stay_and_still_name_the_filters()
    {
        string before = Dump(_database);
        string logBefore = DumpLog(_log);

        Migration().Run();

        Assert.Equal(before, Dump(_database));
        Assert.Equal(logBefore, DumpLog(_log));
        HashSet<string> filters = [.. new FilterStore(_database, _time).All().Select(filter => filter.Id)];
        Assert.All(Column(_database.Connect(), "SELECT rule_id FROM rule_mutes;"), id => Assert.Contains(id, filters));
        Assert.All(Column(_database.Connect(), $"SELECT substr(trigger, {Rule.TriggerPrefix.Length + 1}) FROM notification_rules WHERE trigger LIKE 'alert_rule.%';"), id => Assert.Contains(id, filters));
        Assert.All(Column(_log.Connect(), "SELECT rule_id FROM alert_matches;"), id => Assert.Contains(id, filters));
        Assert.Equal(["m-1|usera", "m-2|userb"], Column(_log.Connect(), "SELECT alert_id || '|' || user_id FROM alert_marks ORDER BY alert_id;"));
    }

    [Fact]
    public void It_runs_once_and_a_later_copy_takes_only_what_is_new()
    {
        Assert.NotNull(Migration().Run());
        Assert.Null(Migration().Run());
        Assert.True(Migration().HasRun());

        // The sync's second copy: a rule the old routes wrote in between comes across; nothing is made twice.
        _database.Write((connection, transaction) =>
        {
            new AlertRuleStore(_database, _time).Insert(connection, transaction, Rules[0] with { Id = "r-new", Name = "New", Position = 9 });
            return 0;
        });
        FilterCopy again = _database.Write((connection, transaction) => FilterMigration.Copy(connection, transaction, Now, new Dictionary<string, string>()));

        Assert.Equal(new FilterCopy(1, 0, 6, 2, 1), again);
        Assert.Equal("r-new", new FilterStore(_database, _time).Places("userb")[^1].FilterId);
    }

    [Fact]
    public void The_copy_waits_for_day_one()
    {
        _database.Write((connection, transaction) =>
        {
            Execute(connection, transaction, $"DELETE FROM meta WHERE key = '{DayOneMigration.DoneKey}';");
            return 0;
        });

        Assert.Null(Migration().Run());
        Assert.False(Migration().HasRun());
        Assert.Null(new FilterStore(_database, _time).Find("r-door"));

        _database.Write((connection, transaction) =>
        {
            Execute(connection, transaction, $"INSERT INTO meta (key, value) VALUES ('{DayOneMigration.DoneKey}', '1');");
            return 0;
        });

        Assert.NotNull(Migration().Run());
    }

    [Fact]
    public void A_copy_that_does_not_check_out_writes_nothing()
    {
        // A public filter of a view's id: the copy skips it, and the check then refuses, since it is not a private filter of the view's owner.
        _database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, new Filter("v-userb-people", "Squatter", null, FilterVisibility.Public, null, FilterConditions.Everything, 1, null, Now, Now));
            return 0;
        });

        Assert.Throws<InvalidDataException>(() => Migration().Run());

        Assert.False(Migration().HasRun());
        Assert.Equal(
            [BuiltInFilters.AllEventsId, BuiltInFilters.DetectionsId, "v-userb-people"],
            new FilterStore(_database, _time).All().Select(filter => filter.Id).Order(StringComparer.Ordinal));
        Assert.Empty(new FilterStore(_database, _time).Places("usera"));
    }

    [Fact]
    public void An_unreadable_rule_comes_across_as_a_filter_that_matches_nothing()
    {
        _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE alert_rules SET conditions = 'not json' WHERE id = 'r-cars';";
            return command.ExecuteNonQuery();
        });

        Migration().Run();

        Filter broken = new FilterStore(_database, _time).Find("r-cars")!;
        Assert.Equal("Cars at night", broken.Name);
        var context = new FilterContext([], TimeZoneInfo.Utc);
        Assert.False(broken.Passes(new FilterEvent("e", "door", AnalysisSources.ServerAnalytics, "car", Now, [new("car", 0.9, [])]), FilterReader.Admin, context));
    }

    [Fact]
    public void The_built_ins_are_there_after_the_update_and_cannot_be_deleted()
    {
        FilterStore store = new(_database, _time);
        Assert.Equal(BuiltInFilters.AllEventsConditions.ToJson(), store.Find(BuiltInFilters.AllEventsId)!.Conditions!.ToJson());
        Assert.Equal(BuiltInFilters.DetectionsConditions.ToJson(), store.Find(BuiltInFilters.DetectionsId)!.Conditions!.ToJson());
        Assert.Equal(BuiltInFilters.Detections, store.Find(BuiltInFilters.DetectionsId)!.BuiltIn);

        SqliteException refused = Assert.Throws<SqliteException>(() => _database.Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM filters WHERE id = '{BuiltInFilters.DetectionsId}';";
            return command.ExecuteNonQuery();
        }));
        Assert.Contains("cannot be deleted", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_public_filter_stays_when_its_creator_goes_and_a_private_one_goes_with_its_owner()
    {
        Migration().Run();
        _database.Write((connection, transaction) =>
        {
            FilterStore.Insert(connection, transaction, new Filter("p-made", "Made by Usera", null, FilterVisibility.Public, null, FilterConditions.Everything, 1, "usera", Now, Now));
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "DELETE FROM users WHERE id = 'usera';";
            return command.ExecuteNonQuery();
        });

        FilterStore store = new(_database, _time);
        Assert.Equal("usera", store.Find("p-made")!.CreatedBy);
        Assert.Null(store.Find("v-usera-street"));
        Assert.Empty(store.Places("usera"));
    }

    private sealed class BrokenClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("No clock.");
    }

    private FilterMigration Migration() => new(_database, _log, _time, NullLogger.Instance);

    private static void Fill(ControlDatabase database)
    {
        database.Write((connection, transaction) =>
        {
            foreach (string user in Users)
            {
                Execute(connection, transaction, $"INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('{user}', '{user}', '{user}', 'x', 'viewer', 0);");
            }

            View(connection, transaction, "v-usera-street", "usera", "No street", 0,
                new FeedFilter(RuleConditions.Any with { Zones = new Pick<ZonePick>([], [ZonePick.ByName("Street")]) }, Pick.Any<string>(), null));
            View(connection, transaction, "v-usera-cars", "usera", "Urgent cars", 1,
                new FeedFilter(RuleConditions.Any with { Labels = Pick.Only("car") }, Pick.Only("r-cars"), NoticeLevel.Critical));
            View(connection, transaction, "v-userb-people", "userb", "People", 0, new FeedFilter(RuleConditions.Any with { Labels = Pick.Only("person") }, Pick.Any<string>(), null));
            Execute(connection, transaction, $"INSERT INTO meta (key, value) VALUES ('{DayOneMigration.DoneKey}', '1');");
            Execute(connection, transaction, "INSERT INTO notification_rules (user_id, trigger, push, email) VALUES ('usera', 'alert_rule.r-door', 1, 0), ('userb', 'alert_rule.r-door', 0, 1);");
            return 0;
        });
    }

    private void FillRules(ControlDatabase database)
    {
        database.Write((connection, transaction) =>
        {
            var rules = new AlertRuleStore(database, _time);
            foreach (Rule rule in Rules)
            {
                rules.Insert(connection, transaction, rule);
            }

            Execute(connection, transaction, "INSERT INTO rule_mutes (user_id, rule_id, until_ms) VALUES ('usera', 'r-door', 9999999999999), ('userb', 'r-cars', 9999999999999);");
            return 0;
        });
    }

    private static void FillLog(LogDatabase log) => log.Write((connection, transaction) =>
    {
        Execute(connection, transaction, """
            INSERT INTO alert_matches (id, rule_id, rule_name, urgency, camera_id, event_id, object_id, review_item_id, start_ms, end_ms, trigger, zones, updated_ms)
            VALUES ('m-1', 'r-door', 'Front door', 'critical', 'door', 'e-1', 'o-1', NULL, 1, NULL, 'enters', '["z-porch"]', 1),
                   ('m-2', 'r-cars', 'Cars at night', 'normal', 'gate', 'e-2', 'o-2', NULL, 2, NULL, 'enters', '[]', 2);
            INSERT INTO alert_marks (alert_id, user_id, reviewed_ms) VALUES ('m-1', 'usera', 3), ('m-2', 'userb', 4);
            INSERT INTO audit (at_ms, actor_kind, actor_id, actor_name, action, outcome, target, description) VALUES
                (1, 'user', 'usera', 'usera', 'alert_rule_changed', 'done', NULL, 'usera created the alert rule Front door.'),
                (2, 'user', 'userb', 'userb', 'alert_rule_changed', 'done', NULL, 'userb updated the alert rule Loitering.'),
                (3, 'user', 'userb', 'userb', 'alert_rule_changed', 'done', 'r-cars', 'userb created the alert rule Cars.'),
                (4, 'user', 'usera', 'usera', 'alert_rule_changed', 'done', NULL, 'usera created the alert rule Cars at night.');
            """);
        return 0;
    });

    private static void View(SqliteConnection connection, SqliteTransaction transaction, string id, string user, string name, int position, FeedFilter filter)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO feed_views (id, user_id, name, filter, position, updated_ms) VALUES ($id, $user, $name, $filter, $position, 5);";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$user", user);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$filter", filter.ToJson());
        command.Parameters.AddWithValue("$position", position);
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    /// <summary>Every row of the tables the migration must leave as they were.</summary>
    private static string Dump(ControlDatabase database)
    {
        using SqliteConnection connection = database.Connect();
        return string.Join("\n", ControlTables.SelectMany(table => Rows(connection, table)));
    }

    private static string DumpLog(LogDatabase log)
    {
        using SqliteConnection connection = log.Connect();
        return string.Join("\n", LogTables.SelectMany(table => Rows(connection, table)));
    }

    private static List<string> Rows(SqliteConnection connection, string table)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT * FROM {table} ORDER BY 1, 2;";
        var rows = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(table + ": " + string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
        }

        return rows;
    }

    private static List<string> Column(SqliteConnection connection, string sql)
    {
        using (connection)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = sql;
            var values = new List<string>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                values.Add(reader.GetString(0));
            }

            return values;
        }
    }
}
