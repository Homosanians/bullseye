using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A project decision, the facts backfill: a fixture stream of tracks and camera events goes through today's alert-rule matching
/// (the rows of <c>alert_matches</c>, and the built-in rule's <see cref="AlertRules.MatchesCameraEvent"/>) and through the backfilled rule
/// filters' in-memory predicates, checked on each event as it starts or is updated (what the subscriptions' dispatcher will see; an end brings no new
/// match). The matched events must be the same, rule by rule. A rule shape that does not agree here is refused by
/// <see cref="FilterParity.MayAttachPush"/>, which the subscriptions copy must ask before it attaches a push to a migrated filter.
/// </summary>
public sealed class FilterParityTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task Todays_rules_and_their_backfilled_filters_match_the_same_events_rule_by_rule()
    {
        await using Parity parity = await Parity.StartAsync();
        Rule gate = parity.Rule(AlertWalk.GateZone);
        parity.Walk.EditRule(AlertWalk.GateZone, rule => rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) });
        DateTimeOffset now = parity.Walk.Host.Time.GetUtcNow();
        DateTimeOffset hour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        parity.Add("Anything anywhere", RuleConditions.Any, RuleTrigger.Enters);
        parity.Add("Staying anywhere", RuleConditions.Any with { Labels = Pick.Only("person") }, new RuleTrigger(RuleTriggerKind.Stays, 20));
        parity.Add("Porch next hour", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters,
            schedule: OnlyHour(TimeZoneInfo.ConvertTime(hour.AddHours(1), parity.BoxZone).Hour));
        CountedBox.Set(parity.Walk.Host.Services, [new CountedEvent(EventSource.OnvifProfileM), new CountedEvent(EventSource.OnvifProfileT, CameraEventKinds.Tamper)]);
        parity.Add("Off", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.DriveZone)) }, RuleTrigger.Enters, enabled: false);
        parity.Backfill();

        // A person walks into the Gate and stays 40 s, the PTZ away for a while: the Gate's Stays, Staying anywhere, Anything anywhere.
        var person = new Walker(parity, 1);
        DateTimeOffset inGate = await person.WalkInAsync(AlertWalk.GateZone);
        for (int i = 0; i < 20; i++)
        {
            await person.StandAsync(ptzAway: i is >= 5 and < 9, new Visit(AlertWalk.GateZone, inGate));
        }

        await person.EndAsync(new Visit(AlertWalk.GateZone, inGate, parity.Walk.Host.Time.GetUtcNow()));

        // A car first seen standing in the Drive does not enter it; one that drives in does.
        var parked = new Walker(parity, 2, "vehicle");
        DateTimeOffset inDrive = parity.Walk.Host.Time.GetUtcNow();
        await parked.ConfirmAsync(0.5f, 0.7f, [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, inDrive));
        for (int i = 0; i < 6; i++)
        {
            await parked.StandAsync(ptzAway: false, new Visit(AlertWalk.DriveZone, inDrive));
        }

        await parked.EndAsync(new Visit(AlertWalk.DriveZone, inDrive, parity.Walk.Host.Time.GetUtcNow()));
        var car = new Walker(parity, 3, "vehicle");
        DateTimeOffset driveIn = await car.WalkInAsync(AlertWalk.DriveZone);
        await car.EndAsync(new Visit(AlertWalk.DriveZone, driveIn, parity.Walk.Host.Time.GetUtcNow()));

        // A person leaves the Gate after 20 s and comes back for 20 s more: no stay of 30 s.
        var visitor = new Walker(parity, 4);
        DateTimeOffset first = await visitor.WalkInAsync(AlertWalk.GateZone);
        while (parity.Walk.Host.Time.GetUtcNow() < first.AddSeconds(20))
        {
            await visitor.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, first));
        }

        DateTimeOffset left = parity.Walk.Host.Time.GetUtcNow();
        await visitor.MoveAsync(0.5f, 0.3f, [], new Visit(AlertWalk.GateZone, first, left));
        DateTimeOffset second = await visitor.WalkInAsync(AlertWalk.GateZone, new Visit(AlertWalk.GateZone, first, left));
        while (parity.Walk.Host.Time.GetUtcNow() < second.AddSeconds(20))
        {
            await visitor.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, first, left), new Visit(AlertWalk.GateZone, second));
        }

        await visitor.EndAsync(new Visit(AlertWalk.GateZone, first, left), new Visit(AlertWalk.GateZone, second, parity.Walk.Host.Time.GetUtcNow()));

        // Across the hour: confirmed before it, into the Porch after it. The schedule is read at the entry, not at the track's start.
        parity.Walk.Host.Time.Advance(hour.AddHours(1).AddSeconds(-1) - parity.Walk.Host.Time.GetUtcNow());
        var late = new Walker(parity, 5);
        DateTimeOffset inPorch = await late.WalkInAsync(AlertWalk.PorchZone);
        Assert.Equal(hour.AddHours(1).AddSeconds(1), inPorch);
        await late.EndAsync(new Visit(AlertWalk.PorchZone, inPorch, parity.Walk.Host.Time.GetUtcNow()));

        // The cameras' own events: with our detector on, the camera's person and motion do not count; its line crossing and tamper may.
        foreach ((string source, string kind) in new[]
        {
            (CameraEventSources.ProfileM, CameraEventKinds.Person), (CameraEventSources.ProfileM, CameraEventKinds.LineCross),
            (CameraEventSources.ProfileT, CameraEventKinds.Motion), (CameraEventSources.ProfileT, CameraEventKinds.Tamper),
        })
        {
            parity.Raise(source, kind);
        }

        Dictionary<string, IReadOnlyList<string>> today = parity.Today();
        Dictionary<string, IReadOnlyList<string>> filters = parity.ByFilters();

        string Name(string id) => parity.Rules().Single(rule => rule.Id == id).Name;
        // The one listed difference: a filter's zone counts as the whole picture while the camera is turned, whatever the
        // rule's own switch, so the Porch's filter also has the Gate's person, who moved while the PTZ was away. Today's rule did not.
        Rule porch = parity.Rule(AlertWalk.PorchZone);
        Assert.Contains(person.Event().Id, filters[porch.Id]);
        Assert.DoesNotContain(person.Event().Id, today[porch.Id]);
        filters[porch.Id] = [.. filters[porch.Id].Where(id => id != person.Event().Id)];
        foreach (Rule rule in parity.Rules().Where(rule => rule.Enabled))
        {
            Assert.True(today[rule.Id].SequenceEqual(filters[rule.Id]),
                $"{rule.Name}: today [{string.Join(", ", today[rule.Id])}], filter [{string.Join(", ", filters[rule.Id])}]");
            parity.Report.Add($"{Name(rule.Id)}: {today[rule.Id].Count} events, the same");
        }

        // The stream reaches each kind of rule: none agrees by matching nothing.
        Assert.Single(today[gate.Id]);
        Assert.Single(today[parity.Find("Drive").Id]);
        Assert.Single(today[parity.Find("Porch next hour").Id]);
        Assert.Equal(2, today[parity.Find("Staying anywhere").Id].Count);
        Assert.Equal(4, today[parity.Find("Anything anywhere").Id].Count);
        Assert.NotEmpty(today[parity.Builtin().Id]);
        Assert.Empty(today[parity.Find("Off").Id]);
        output.WriteLine(string.Join(Environment.NewLine, parity.Report));
        Assert.DoesNotContain(LiveFilters.FromRules(parity.Rules()), filter => filter.Id == parity.Find("Off").Id);
    }

    [Fact]
    public async Task A_least_score_is_read_at_the_moment_of_the_match_by_the_rule_and_by_its_filter()
    {
        // The subscriptions copy closes the gap the backfill pinned: today a rule's least score is read at the match (the entry; for a Stays rule, any sweep while the visit is
        // open and old enough); the fact now keeps the score of that moment, so a score that rises later, after a dwell written for another rule
        // updated the event, matches neither.
        await using Parity parity = await Parity.StartAsync();
        parity.Walk.EditRule(AlertWalk.GateZone, rule => rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 10) });
        Rule sure = parity.Add("Sure people", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters, minScore: 0.85);
        Rule sureStay = parity.Add("Sure stays", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, new RuleTrigger(RuleTriggerKind.Stays, 6),
            minScore: 0.85);
        Rule lateStay = parity.Add("Sure late stays", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.DriveZone)) }, new RuleTrigger(RuleTriggerKind.Stays, 6),
            minScore: 0.85);
        parity.Backfill();

        // In the Porch at 0.8 for 8 s (the Stays of 6 s comes of age under the least), then into the Gate at 0.9: the Porch visit is over.
        var person = new Walker(parity, 1);
        DateTimeOffset inside = await person.WalkInAsync(AlertWalk.PorchZone, score: 0.8);
        for (int i = 0; i < 4; i++)
        {
            await person.StandAsync(ptzAway: false, new Visit(AlertWalk.PorchZone, inside));
        }

        DateTimeOffset left = parity.Walk.Host.Time.GetUtcNow();
        Visit[] gone = [new(AlertWalk.PorchZone, inside, left), new(AlertWalk.GateZone, left)];
        await person.MoveAsync(0.5f, 0.62f, [AlertWalk.GateZone], score: 0.9, gone);
        for (int i = 0; i < 8; i++)
        {
            await person.StandAsync(ptzAway: false, gone);
        }

        // A car stays in the Drive at 0.8 past its 6 s, and its score rises to 0.9 while it is still inside: today's sweep matches it then.
        var car = new Walker(parity, 2, "vehicle");
        DateTimeOffset inDrive = await car.WalkInAsync(AlertWalk.DriveZone, score: 0.8);
        for (int i = 0; i < 5; i++)
        {
            await car.StandAsync(ptzAway: false, new Visit(AlertWalk.DriveZone, inDrive));
        }

        await car.MoveAsync(0.5f, 0.6f, [], score: 0.9, new Visit(AlertWalk.DriveZone, inDrive));
        for (int i = 0; i < 2; i++)
        {
            await car.StandAsync(ptzAway: false, new Visit(AlertWalk.DriveZone, inDrive));
        }

        Dictionary<string, IReadOnlyList<string>> today = parity.Today();
        Dictionary<string, IReadOnlyList<string>> filters = parity.ByFilters();
        Assert.Empty(today[sure.Id]);
        Assert.Empty(today[sureStay.Id]);
        Assert.Single(today[lateStay.Id]);
        foreach (Rule rule in new[] { sure, sureStay, lateStay })
        {
            Assert.True(today[rule.Id].SequenceEqual(filters[rule.Id]), $"{rule.Name}: today [{string.Join(", ", today[rule.Id])}], filter [{string.Join(", ", filters[rule.Id])}]");
        }

        Assert.True(FilterParity.MayAttachPush(sure));
    }

    [Fact]
    public void The_guard_lets_through_only_the_shapes_the_parity_test_holds()
    {
        Rule enters = new("r", "r", true, null, RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById("z")) }, RuleTrigger.Enters, null, null,
            NoticeLevel.Normal, true, null, false, false, null, [], 0);

        Assert.True(FilterParity.MayAttachPush(enters));
        Assert.True(FilterParity.MayAttachPush(enters with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) }));
        Assert.True(FilterParity.MayAttachPush(enters with { Conditions = RuleConditions.Any, Schedule = OnlyHour(3) }));
        Assert.True(FilterParity.MayAttachPush(enters with { Builtin = BuiltinRules.CameraEvents, Conditions = RuleConditions.Any }));
        Assert.True(FilterParity.MayAttachPush(enters with { MinScore = 0.7 }));
        Assert.True(FilterParity.MayAttachPush(enters with { Conditions = enters.Conditions with { Zones = new Pick<ZonePick>([], [ZonePick.ById("z")]) } }));
        Assert.True(FilterParity.MayAttachPush(enters with { PtzAwayWholeFrame = true, MinScore = 0.7 }));
    }

    [Fact]
    public async Task Zones_left_out_are_read_at_the_moment_of_the_match_by_the_rule_and_by_its_filter()
    {
        // The subscriptions copy closes the second gap: today a zone left out is read against the zones of the match (taken out of the rule's own zones, or, with no
        // zone, the zones the track is inside at that step); the filter read every zone the track ever entered.
        await using Parity parity = await Parity.StartAsync();
        Rule notDrive = parity.Add("Gate not drive", RuleConditions.Any with
        {
            Zones = new Pick<ZonePick>([ZonePick.ById(AlertWalk.GateZone), ZonePick.ById(AlertWalk.DriveZone)], [ZonePick.ById(AlertWalk.DriveZone)]),
        }, RuleTrigger.Enters);
        Rule notPorch = parity.Add("Anywhere not porch", RuleConditions.Any with { Zones = new Pick<ZonePick>([], [ZonePick.ById(AlertWalk.PorchZone)]) }, RuleTrigger.Enters);
        Rule stayNotGate = parity.Add("Staying not at the gate", RuleConditions.Any with
        {
            Labels = Pick.Only("person"),
            Zones = new Pick<ZonePick>([], [ZonePick.ById(AlertWalk.GateZone)]),
        }, new RuleTrigger(RuleTriggerKind.Stays, 20));
        parity.Backfill();

        // Into the Gate, then on into the Drive: the Gate matches today though the Drive is left out; no zone was the Porch at the first step.
        var person = new Walker(parity, 1);
        DateTimeOffset gate = await person.WalkInAsync(AlertWalk.GateZone);
        for (int i = 0; i < 12; i++)
        {
            await person.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, gate));
        }

        // Then out of the Gate for good, still seen: "Staying not at the gate" comes of age while inside it and matches once it is out.
        DateTimeOffset left = parity.Walk.Host.Time.GetUtcNow();
        await person.MoveAsync(0.5f, 0.3f, [], new Visit(AlertWalk.GateZone, gate, left));
        DateTimeOffset drive = await person.WalkInAsync(AlertWalk.DriveZone, new Visit(AlertWalk.GateZone, gate, left));
        for (int i = 0; i < 3; i++)
        {
            await person.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, gate, left), new Visit(AlertWalk.DriveZone, drive));
        }

        // Another is first seen standing in the Porch: no zone's first step was inside a zone left out.
        var porch = new Walker(parity, 2);
        DateTimeOffset inPorch = parity.Walk.Host.Time.GetUtcNow();
        await porch.ConfirmAsync(0.5f, 0.6f, [AlertWalk.PorchZone], new Visit(AlertWalk.PorchZone, inPorch));
        await porch.MoveAsync(0.52f, 0.66f, [], new Visit(AlertWalk.PorchZone, inPorch));
        await porch.MoveAsync(0.56f, 0.72f, [], new Visit(AlertWalk.PorchZone, inPorch));

        Dictionary<string, IReadOnlyList<string>> today = parity.Today();
        Dictionary<string, IReadOnlyList<string>> filters = parity.ByFilters();
        Assert.Single(today[notDrive.Id]);
        Assert.Single(today[notPorch.Id]);
        Assert.Single(today[stayNotGate.Id]);
        foreach (Rule rule in new[] { notDrive, notPorch, stayNotGate })
        {
            Assert.True(today[rule.Id].SequenceEqual(filters[rule.Id]), $"{rule.Name}: today [{string.Join(", ", today[rule.Id])}], filter [{string.Join(", ", filters[rule.Id])}]");
        }
    }

    [Fact]
    public async Task The_whole_picture_while_away_is_read_at_each_step_by_the_rule_and_by_its_filter()
    {
        // The subscriptions copy closes the third gap: today each step while the PTZ is away is asked, with the schedule of that step; the filter kept only the
        // first. A track that moves while away before the rule's hour and on into it matches today, at the step inside the hour.
        await using Parity parity = await Parity.StartAsync();
        DateTimeOffset now = parity.Walk.Host.Time.GetUtcNow();
        DateTimeOffset hour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        Rule away = parity.Add("Porch or the picture, next hour", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.PorchZone)) }, RuleTrigger.Enters,
            schedule: OnlyHour(TimeZoneInfo.ConvertTime(hour.AddHours(1), parity.BoxZone).Hour), ptzAwayWholeFrame: true);
        parity.Backfill();

        parity.Walk.Host.Time.Advance(hour.AddHours(1).AddSeconds(-12) - now);
        var person = new Walker(parity, 1);
        await person.ConfirmAsync(0.5f, 0.3f, []);
        await person.MoveAsync(0.5f, 0.4f, []);
        await person.MoveAsync(0.5f, 0.5f, []);
        for (int i = 0; i < 10; i++)
        {
            await person.StandAsync(ptzAway: true);
        }

        Dictionary<string, IReadOnlyList<string>> today = parity.Today();
        Dictionary<string, IReadOnlyList<string>> filters = parity.ByFilters();
        Assert.Single(today[away.Id]);
        Assert.True(today[away.Id].SequenceEqual(filters[away.Id]), $"today [{string.Join(", ", today[away.Id])}], filter [{string.Join(", ", filters[away.Id])}]");
    }

    [Fact]
    public async Task One_zone_with_one_filter_or_a_hundred_does_the_same_work_at_event_time()
    {
        int one = await WritesAsync(parity => { });
        int hundredLive = await WritesAsync(parity =>
        {
            // The box holds at most 64 rules (AlertRuleRules.MaxRules): 60 more Stays rules on the Gate fill it, and 40 private filters on
            // the Gate make the hundred. Each live one asks for the same 30 s.
            for (int i = 0; i < 60; i++)
            {
                parity.Add($"Gate {i}", RuleConditions.Any with { Zones = Pick.Only(ZonePick.ById(AlertWalk.GateZone)) }, new RuleTrigger(RuleTriggerKind.Stays, 30));
            }

            AddPrivate(parity, 40);
        });

        // Private filters carry no subscription or rule: they are queries when opened, and nothing at event time, whatever their N.
        int hundredPrivate = await WritesAsync(parity => AddPrivate(parity, 99));

        // A score that creeps up at every step writes no more than a steady one: the score facts follow the least scores live filters
        // ask for, never every rise.
        int creeping = await WritesAsync(parity => { }, creep: true);

        output.WriteLine($"Fact writes: 1 live filter {one}, 100 filters {hundredLive}, 1 + 99 private {hundredPrivate}, a creeping score {creeping}");
        Assert.InRange(one, 3, 12);
        Assert.Equal(one, hundredLive);
        Assert.Equal(one, hundredPrivate);
        Assert.Equal(one, creeping);
    }

    [Fact]
    public async Task The_dwell_comes_of_age_once_per_track_and_a_visit_that_left_starts_again()
    {
        await using Parity parity = await Parity.StartAsync();
        parity.Walk.EditRule(AlertWalk.GateZone, rule => rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) });
        var person = new Walker(parity, 1);
        DateTimeOffset first = await person.WalkInAsync(AlertWalk.GateZone);
        while (parity.Walk.Host.Time.GetUtcNow() < first.AddSeconds(24))
        {
            await person.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, first));
        }

        DateTimeOffset left = parity.Walk.Host.Time.GetUtcNow();
        await person.MoveAsync(0.5f, 0.3f, [], new Visit(AlertWalk.GateZone, first, left));
        DateTimeOffset second = await person.WalkInAsync(AlertWalk.GateZone, new Visit(AlertWalk.GateZone, first, left));
        while (parity.Walk.Host.Time.GetUtcNow() < second.AddSeconds(50))
        {
            await person.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, first, left), new Visit(AlertWalk.GateZone, second));
        }

        // The first visit is written whole when it ends (24 s, under 30); the second came of age once, and nothing is written past it.
        IReadOnlyList<ZoneVisitFact> visits = EventFacts.Visits(person.Event().Data, AlertWalk.GateZone);
        Assert.Equal([first.ToUnixTimeMilliseconds(), second.ToUnixTimeMilliseconds()], visits.Select(visit => visit.InMs));
        Assert.InRange(visits[0].DwellMs, 23_000, 25_000);
        Assert.InRange(visits[1].DwellMs, 30_000, 32_000);
        Assert.Equal(1, parity.Crossings(person.Event().Id, AlertWalk.GateZone, 30_000));
        Assert.True(visits[0].Moving && visits[1].Moving);
        Assert.Equal([1, 1], visits.Select(visit => visit.Count));
    }

    /// <summary>
    /// Home and Away: a Mode condition over events stored with no mode (from before modes existed), in Home and in Away. The in-memory
    /// form reads the mode the log stored (<see cref="FilterEvents.Read"/>), and it agrees with the query form: a null mode matches no Mode
    /// condition, not even one naming every mode.
    /// </summary>
    [Fact]
    public void ModeConditionNullModeMatchesNothing()
    {
        using var harness = new LogsHarness();
        using var meter = new System.Diagnostics.Metrics.Meter("Bullseye.Control.FilterParityTests." + Guid.NewGuid().ToString("N"));
        using ControlDatabase control = ControlDatabase.Open(Path.Combine(harness.Directory.Path, ControlDatabase.FileName));
        var settings = new SettingsStore(control, harness.Time, meter);
        DateTimeOffset start = harness.Time.GetUtcNow();
        string? mode = null;
        harness.Events.ActiveMode = () => mode;
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string? now, int n) in new[] { ("none", (string?)null, 1), ("home", BuiltInModes.Home, 2), ("away", BuiltInModes.Away, 3) })
        {
            mode = now;
            string id = EventIds.Prefix(start.AddSeconds(n)) + $"{n:x16}";
            harness.Events.Insert(LogsHarness.Event(id, start.AddSeconds(n), camera: "gate"));
            ids[name] = id;
        }

        // Switched after the events started: each keeps the mode it started in.
        mode = BuiltInModes.Home;
        var context = new FilterContext([], TimeZoneInfo.Utc);
        foreach ((string[] modes, string[] expected) in new[]
        {
            (new[] { BuiltInModes.Away }, new[] { "away" }),
            (new[] { BuiltInModes.Home }, new[] { "home" }),
            (new[] { BuiltInModes.Home, BuiltInModes.Away }, new[] { "home", "away" }),
        })
        {
            var conditions = new FilterConditions([new ModeCondition(Pick.Only(modes))]);
            string[] byPredicate = [.. ids.Values.Where(id => conditions.Passes(FilterEvents.Read(harness.Events.Find(id)!, null, null, settings, events: harness.Events).Event, context)).Order(StringComparer.Ordinal)];
            using SqliteConnection connection = harness.Database.Connect();
            using SqliteCommand command = connection.CreateCommand();
            var sql = new FilterSqlWriter();
            command.CommandText = $"SELECT e.id FROM events e WHERE {conditions.Sql(sql, context)} ORDER BY e.id;";
            FilterSqlFunctions.Bind(command, sql);
            var byQuery = new List<string>();
            using (SqliteDataReader reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    byQuery.Add(reader.GetString(0));
                }
            }

            Assert.Equal(byPredicate, byQuery);
            Assert.Equal([.. expected.Select(name => ids[name]).Order(StringComparer.Ordinal)], byQuery);
            Assert.DoesNotContain(ids["none"], byQuery);
        }
    }

    private static void AddPrivate(Parity parity, int count)
    {
        FilterStore store = parity.Walk.Host.Services.GetRequiredService<FilterStore>();
        string user = parity.Walk.Host.Services.GetRequiredService<AccountStore>().ListUsers()[0].Id;
        for (int i = 0; i < count; i++)
        {
            Assert.NotNull(store.AddPrivate(user, $"Mine {i}", new FilterConditions([new DwellCondition([ZonePick.ById(AlertWalk.GateZone)], 5 + i)])).Filter);
        }
    }

    private static async Task<int> WritesAsync(Action<Parity> arrange, bool creep = false)
    {
        await using Parity parity = await Parity.StartAsync();
        parity.Walk.EditRule(AlertWalk.GateZone, rule => rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) });
        arrange(parity);
        AnalysisResultsIngest ingest = parity.Walk.Host.Services.GetRequiredService<AnalysisResultsIngest>();
        int before = ingest.FactWrites;
        var person = new Walker(parity, 1);
        DateTimeOffset inside = await person.WalkInAsync(AlertWalk.GateZone);
        while (parity.Walk.Host.Time.GetUtcNow() < inside.AddSeconds(40))
        {
            if (creep)
            {
                person.Score += 0.01;
            }

            await person.StandAsync(ptzAway: false, new Visit(AlertWalk.GateZone, inside));
        }

        await person.EndAsync(new Visit(AlertWalk.GateZone, inside, parity.Walk.Host.Time.GetUtcNow()));
        return ingest.FactWrites - before;
    }

    private static WeekSchedule OnlyHour(int hour)
    {
        string day = new([.. Enumerable.Range(0, 24).Select(h => h == hour ? '1' : '0')]);
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(day, 7)], out WeekSchedule? schedule));
        return schedule;
    }

    /// <summary>A zone visit as the AI host sends it: open while <paramref name="Out"/> is null.</summary>
    internal sealed record Visit(string Zone, DateTimeOffset In, DateTimeOffset? Out = null);

    /// <summary>The fixture stream's harness, shared with <c>FilterRuleParityTests</c>.</summary>
    internal sealed class Parity : IAsyncDisposable
    {
        private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();
        private readonly List<EventChange> _changes = [];
        private readonly Dictionary<string, HashSet<string>> _matched = new(StringComparer.Ordinal);
        private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
        private readonly List<string> _cameraEvents = [];
        private readonly IDisposable _subscription;
        private int _added;

        private Parity(AlertWalk walk)
        {
            Walk = walk;
            _subscription = walk.Host.Services.GetRequiredService<IEventBus>().Subscribe("filter-parity", (change, _) =>
            {
                lock (_changes)
                {
                    _changes.Add(change);
                    Monitor.PulseAll(_changes);
                }

                return ValueTask.CompletedTask;
            });
        }

        public AlertWalk Walk { get; }

        public List<string> Report { get; } = [];

        public TimeZoneInfo BoxZone => Walk.Host.Services.GetRequiredService<SettingsStore>().ResolveGlobal().Settings.TimeZone;

        public static async Task<Parity> StartAsync(RulePath rules = RulePath.AlertRules) => new(await AlertWalk.StartAsync(rules: rules));

        public IReadOnlyList<Rule> Rules() => Walk.Host.Services.GetRequiredService<AlertRuleStore>().List();

        public Rule Rule(string zoneId) => Rules().Single(rule => rule.FromZoneId == zoneId);

        public Rule Find(string name) => Rules().Single(rule => string.Equals(rule.Name, name, StringComparison.OrdinalIgnoreCase) || rule.Name.EndsWith(name, StringComparison.Ordinal));

        public Rule Builtin() => Rules().Single(rule => rule.Builtin == BuiltinRules.CameraEvents);

        public Rule Add(string name, RuleConditions conditions, RuleTrigger trigger, WeekSchedule? schedule = null, double? minScore = null, bool enabled = true,
            bool ptzAwayWholeFrame = false)
        {
            string id = $"f2{++_added:000000000000000000000000000000}";
            var rule = new Rule(id, name, enabled, null, conditions, trigger, schedule, minScore, NoticeLevel.Normal, false, null, false, ptzAwayWholeFrame, null, [], 100 + _added);
            Walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
            {
                Walk.Host.Services.GetRequiredService<AlertRuleStore>().Insert(connection, transaction, rule);
                return 0;
            });
            return rule;
        }

        /// <summary>The sync's re-run of the copy for the rules made since the start, then the backfill: every rule is a filter with its facts.</summary>
        public void Backfill() => Walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            FilterMigration.Copy(connection, transaction, Walk.Host.Time.GetUtcNow(), new Dictionary<string, string>());
            return FilterFactsBackfill.Fill(connection, transaction, Walk.Host.Time.GetUtcNow());
        });

        /// <summary>A camera event that starts now, as the camera's event loop keeps it, checked against the filters as it starts.</summary>
        public BoxEvent Raise(string source, string kind, string camera = "gate")
        {
            DateTimeOffset now = Walk.Host.Time.GetUtcNow();
            var e = new BoxEvent(EventIds.New(now, Random), source, kind, camera, EventSeverity.Info, now, null, "The camera says so.", new Dictionary<string, string>());
            Walk.Host.Events.Insert(e);
            _cameraEvents.Add(e.Id);
            Check([new EventChange(e, EventPhase.Started)]);
            return e;
        }

        /// <summary>Waits until every change so far has reached this list, then checks each started or updated event against the filters.</summary>
        public async Task FlushAsync()
        {
            DateTimeOffset now = Walk.Host.Time.GetUtcNow();
            var marker = new BoxEvent(EventIds.New(now, Random), "test_marker", "marker", null, EventSeverity.Info, now, null, "-", new Dictionary<string, string>());
            Walk.Host.Services.GetRequiredService<IEventBus>().Publish(new EventChange(marker, EventPhase.Started));
            EventChange[] taken;
            lock (_changes)
            {
                DateTime limit = DateTime.UtcNow.AddSeconds(10);
                while (!_changes.Any(change => change.Event.Id == marker.Id))
                {
                    TimeSpan rest = limit - DateTime.UtcNow;
                    Assert.True(rest > TimeSpan.Zero && Monitor.Wait(_changes, rest), "The bus did not deliver.");
                }

                taken = [.. _changes.TakeWhile(change => change.Event.Id != marker.Id)];
                _changes.Clear();
            }

            await Task.Yield();
            Check(taken);
        }

        private void Check(IReadOnlyList<EventChange> taken)
        {
            IReadOnlyList<Filter> filters = [.. Rules().Select(rule => Walk.Host.Services.GetRequiredService<FilterStore>().Find(rule.Id)).OfType<Filter>()];
            FilterContext context = Context();
            foreach (EventChange change in taken.Where(change => change.Phase != EventPhase.Ended && change.Event.CameraId == "gate"))
            {
                _seen.Add(change.Event.Id);
                FilterEvent e = Read(change.Event);
                foreach (Filter filter in filters.Where(filter => filter.Passes(e, FilterReader.Admin, context)))
                {
                    Matched(filter.Id).Add(e.Id);
                }
            }
        }

        public Dictionary<string, IReadOnlyList<string>> ByFilters() =>
            Rules().ToDictionary(rule => rule.Id, rule => (IReadOnlyList<string>)[.. Matched(rule.Id).Order(StringComparer.Ordinal)], StringComparer.Ordinal);

        /// <summary>Today's matches: the rows of <c>alert_matches</c> of every event seen, and the built-in rule's answer for each camera event.</summary>
        public Dictionary<string, IReadOnlyList<string>> Today()
        {
            AlertMatchStore matches = Walk.Host.Services.GetRequiredService<AlertMatchStore>();
            var today = Rules().ToDictionary(rule => rule.Id, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
            foreach (string id in _seen)
            {
                foreach (AlertMatchRow row in matches.ForEvent(id))
                {
                    today[row.RuleId].Add(id);
                }
            }

            SettingsStore store = Walk.Host.Services.GetRequiredService<SettingsStore>();
            EffectiveSettings settings = store.Resolve("gate").Settings;
            foreach (string id in _cameraEvents)
            {
                BoxEvent e = Walk.Host.Events.Find(id)!;
                if (Builtin().Enabled && AlertRules.MatchesCameraEvent(e.Source, e.Kind, settings, store.CountedBefore.Counts("gate", e.Source, e.Kind)))
                {
                    today[Builtin().Id].Add(id);
                }
            }

            return today.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)[.. pair.Value], StringComparer.Ordinal);
        }

        /// <summary>How many of the event's updates raised the zone's longest dwell from under <paramref name="ms"/> to at least it.</summary>
        public int Crossings(string eventId, string zone, long ms) => _history.TryGetValue(eventId, out List<IReadOnlyDictionary<string, string>>? history)
            ? history.Zip(history.Skip(1)).Count(pair => Longest(pair.First, zone) < ms && Longest(pair.Second, zone) >= ms)
            : 0;

        private readonly Dictionary<string, List<IReadOnlyDictionary<string, string>>> _history = new(StringComparer.Ordinal);

        private static long Longest(IReadOnlyDictionary<string, string> data, string zone) =>
            EventFacts.Visits(data, zone).Select(visit => visit.DwellMs).DefaultIfEmpty(0).Max();

        public async ValueTask DisposeAsync()
        {
            _subscription.Dispose();
            await Walk.DisposeAsync();
        }

        private HashSet<string> Matched(string id)
        {
            if (!_matched.TryGetValue(id, out HashSet<string>? set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _matched[id] = set;
            }

            return set;
        }

        private FilterContext Context()
        {
            SettingsStore settings = Walk.Host.Services.GetRequiredService<SettingsStore>();
            EffectiveSettings gate = settings.Resolve("gate").Settings;
            FilterZone[] zones = [.. Walk.Host.Services.GetRequiredService<ZoneStore>().List("gate").Select(zone => new FilterZone("gate", zone.Id, zone.Name))];
            return new FilterContext(zones, settings.ResolveGlobal().Settings.TimeZone,
                [new FilterCamera("gate", gate.DetectionEnabled, [.. settings.CountedBefore.For("gate").Select(counted => (EventSourceNames.Name(counted.Source), counted.Kind))])]);
        }

        /// <summary>The event as a filter reads it: its data as the change carried it, its objects as the log holds them now.</summary>
        private FilterEvent Read(BoxEvent e)
        {
            if (!_history.TryGetValue(e.Id, out List<IReadOnlyDictionary<string, string>>? history))
            {
                history = [];
                _history[e.Id] = history;
            }

            history.Add(e.Data);
            using SqliteConnection connection = Walk.Host.Services.GetRequiredService<LogDatabase>().Connect();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "SELECT label, max_score, zones_entered, ptz_away FROM objects WHERE event_id = $id;";
            command.Parameters.AddWithValue("$id", e.Id);
            var objects = new List<FilterObject>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                objects.Add(new FilterObject(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDouble(1),
                    reader.IsDBNull(2) ? [] : JsonSerializer.Deserialize<string[]>(reader.GetString(2)) ?? [], !reader.IsDBNull(3) && reader.GetInt64(3) == 1));
            }

            return new FilterEvent(e.Id, e.CameraId, e.Source, e.Kind, e.StartUtc, objects, e.Data);
        }
    }

    /// <summary>One tracked object of the walk whose changes carry its ground-point path, as <c>StaysFlowTests</c>' walker.</summary>
    internal sealed class Walker(Parity parity, int n, string label = "person")
    {
        private int _ms;
        private float _x = 0.5f, _y = 0.3f;
        private double _score = 0.8;

        public DateTimeOffset Start { get; } = parity.Walk.Host.Time.GetUtcNow();

        /// <summary>The track's best score as the next change sends it.</summary>
        public double Score
        {
            get => _score;
            set => _score = value;
        }

        private AlertWalk Walk => parity.Walk;

        public async Task ConfirmAsync(float x, float y, string[] entered, params Visit[] visits)
        {
            _ms = 400;
            await SendAsync(Change("confirmed", entered, visits, [(0, x, y - 0.05f), (_ms, x, y)], x, y));
        }

        /// <summary>Confirmed outside (when new), then into the zone two seconds later; returns the visit's in time.</summary>
        public async Task<DateTimeOffset> WalkInAsync(string zone, params Visit[] before) => await WalkInAsync(zone, null, before);

        public async Task<DateTimeOffset> WalkInAsync(string zone, double? score, params Visit[] before)
        {
            if (_ms == 0)
            {
                await ConfirmAsync(0.5f, 0.3f, []);
            }

            _score = score ?? _score;
            Walk.Host.Time.Advance(Step);
            DateTimeOffset inAt = Walk.Host.Time.GetUtcNow();
            await MoveAsync(0.5f, 0.6f, [zone], [.. before, new Visit(zone, inAt)], advance: false);
            return inAt;
        }

        public Task MoveAsync(float x, float y, string[] entered, params Visit[] visits) => MoveAsync(x, y, entered, visits, advance: true);

        public Task MoveAsync(float x, float y, string[] entered, double score, params Visit[] visits)
        {
            _score = score;
            return MoveAsync(x, y, entered, visits, advance: true);
        }

        private async Task MoveAsync(float x, float y, string[] entered, Visit[] visits, bool advance)
        {
            if (advance)
            {
                Walk.Host.Time.Advance(Step);
            }

            _ms += 2000;
            await SendAsync(Change("updated", entered, visits, [(_ms, x, y)], x, y));
        }

        /// <summary>Two seconds later, standing where it was, then a pass of the sweep.</summary>
        public async Task StandAsync(bool ptzAway, params Visit[] visits)
        {
            Walk.Host.Time.Advance(Step);
            _ms += 2000;
            float jitter = _ms % 4000 == 0 ? 0.002f : 0;
            TrackChange change = Change("updated", [], visits, [(_ms, _x + jitter, _y)], _x, _y);
            change.PtzAway = ptzAway;
            await SendAsync(change);
            Walk.Host.Services.GetRequiredService<AnalysisResultsIngest>().SweepStays();
            await Walk.WalkAsync();
            await parity.FlushAsync();
        }

        public async Task EndAsync(params Visit[] visits)
        {
            TrackChange change = Change("ended", [], visits, [(0, _x, _y), (_ms + 100, _x, _y)], _x, _y);
            change.EndUnixMs = Walk.Host.Time.GetUtcNow().ToUnixTimeMilliseconds();
            await SendAsync(change);
        }

        public BoxEvent Event()
        {
            ObjectRow row = Walk.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", Walk.TrackId(n), Start)!;
            return Walk.Host.Events.Find(row.EventId!)!;
        }

        private async Task SendAsync(TrackChange change)
        {
            await Walk.WalkAsync(change);
            await parity.FlushAsync();
        }

        private TrackChange Change(string phase, string[] entered, Visit[] visits, (int Ms, float X, float Y)[] ground, float x, float y)
        {
            (_x, _y) = (x, y);
            TrackChange change = Walk.Track(phase, n, label, entered);
            change.StartUnixMs = Start.ToUnixTimeMilliseconds();
            change.MaxScore = _score;
            change.GroundPointPath = ByteString.CopyFrom(PathCodec.WriteGround(ground));
            change.Zones.Clear();
            foreach (Visit visit in visits)
            {
                change.Zones.Add(new ZoneVisit { ZoneId = visit.Zone, InUnixMs = visit.In.ToUnixTimeMilliseconds(), OutUnixMs = visit.Out?.ToUnixTimeMilliseconds() ?? 0 });
            }

            return change;
        }
    }
}
