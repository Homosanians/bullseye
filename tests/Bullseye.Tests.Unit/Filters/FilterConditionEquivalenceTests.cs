using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The shared condition table of every condition kind's query form and in-memory form, on the same 40 events of a real log
/// database, must let through the same events. A kind without its rows here does not merge. Each row also lets some events through and
/// keeps some out, so a form that passes everything or nothing cannot agree by accident.
/// </summary>
public sealed class FilterConditionEquivalenceTests : IDisposable
{
    private static readonly TimeZoneInfo Berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    // Saturday 2026-03-28, 21:00 in Berlin; Berlin moves its clocks forward at 01:00 UTC on Sunday, inside the fixture's 31 hours.
    private static readonly DateTimeOffset Base = new(2026, 3, 28, 20, 0, 0, TimeSpan.Zero);

    private static readonly FilterContext Context = new(
        [
            new("door", "z-porch", "Porch"), new("door", "z-drive", "Drive"),
            new("yard", "z-street", "Street"), new("yard", "z-yard", "Yard"),
            new("gate", "z-gate-street", "STREET"), new("gate", "z-gate", "Gate"),
        ],
        Berlin);

    private static readonly List<FilterEvent> Events = MakeEvents();

    private readonly TempDirectory _directory = new();
    private readonly LogDatabase _database;

    public FilterConditionEquivalenceTests()
    {
        _database = LogDatabase.Open(Path.Combine(_directory.Path, "log.sqlite"), new ManualTimeProvider(Base), NullLogger.Instance);
        _database.Write((connection, transaction) =>
        {
            foreach (FilterEvent e in Events)
            {
                Insert(connection, transaction, e);
            }

            return 0;
        });
    }

    public void Dispose()
    {
        _database.Dispose();
        _directory.Dispose();
    }

    /// <summary>The rows of the table: a name, the conditions, and whether they may let everything or nothing through.</summary>
    public static TheoryData<string> Rows => [.. Table.Keys];

    private static Dictionary<string, (FilterConditions Conditions, bool Vacuous)> Table { get; } = new(StringComparer.Ordinal)
    {
        ["camera include"] = (Of(new CameraCondition(Pick.Only("door"))), false),
        ["camera leave out (no camera passes)"] = (Of(new CameraCondition(new Pick<string>([], ["door"]))), false),
        ["camera include and leave out"] = (Of(new CameraCondition(new Pick<string>(["door", "yard"], ["yard"]))), false),
        ["source include"] = (Of(new SourceCondition(Pick.Only(AnalysisSources.ServerAnalytics))), false),
        ["source leave out"] = (Of(new SourceCondition(new Pick<string>([], [AnalysisSources.ServerAnalytics]))), false),
        ["kind include"] = (Of(new KindCondition(Pick.Only("person"))), false),
        ["kind leave out"] = (Of(new KindCondition(new Pick<string>([], ["motion", "car"]))), false),
        ["label any (Detections)"] = (BuiltInFilters.DetectionsConditions, false),
        ["label include"] = (Of(new LabelCondition(Pick.Only("person"), null)), false),
        ["label leave out"] = (Of(new LabelCondition(new Pick<string>([], ["car"]), null)), false),
        ["label with least confidence"] = (Of(new LabelCondition(Pick.Only("person"), 0.6)), false),
        ["any label, least confidence (no score fails)"] = (Of(new LabelCondition(Pick.Any<string>(), 0.5)), false),
        ["zone by name, any case, every camera"] = (Of(new ZoneCondition(Pick.Only(ZonePick.ByName("street")))), false),
        ["zone by id"] = (Of(new ZoneCondition(Pick.Only(ZonePick.ById("z-porch")))), false),
        ["zone left out by name"] = (Of(new ZoneCondition(new Pick<ZonePick>([], [ZonePick.ByName("Porch")]))), false),
        ["zone no zone has: nothing"] = (Of(new ZoneCondition(Pick.Only(ZonePick.ByName("Nowhere")))), true),
        ["zone, whole frame while PTZ away"] = (Of(new ZoneCondition(Pick.Only(ZonePick.ById("z-porch")), WholeFrameWhenPtzAway: true)), false),
        ["time: nights on the box clock, across DST"] = (Of(new TimeCondition(Week(_ => true, hour => hour >= 22 || hour < 6))), false),
        ["time: Sunday only"] = (Of(new TimeCondition(Week(day => day == 6, _ => true))), false),
        ["time: the hour DST skips and the one after"] = (Of(new TimeCondition(Week(day => day == 6, hour => hour is 2 or 3))), false),
        ["label and zone bind to one object"] = (Of(new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ByName("Porch")))), false),
        ["OR group of event conditions"] = (Of(new AnyOfCondition([[new CameraCondition(Pick.Only("door"))], [new KindCondition(Pick.Only("car"))]])), false),
        ["OR group binding objects per group"] = (Of(new AnyOfCondition(
            [
                [new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ByName("Street")))],
                [new SourceCondition(Pick.Only("system"))],
            ])), false),
        ["OR group of none: nothing"] = (Of(new AnyOfCondition([])), true),
        ["AND of every kind"] = (Of(
            new CameraCondition(new Pick<string>([], ["gate"])),
            new SourceCondition(Pick.Only(AnalysisSources.ServerAnalytics)),
            new LabelCondition(Pick.Any<string>(), 0.45),
            new ZoneCondition(new Pick<ZonePick>([], [ZonePick.ById("z-drive")])),
            new TimeCondition(Week(_ => true, hour => hour >= 22 || hour < 4))), false),
        ["All events"] = (BuiltInFilters.AllEventsConditions, true),
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void The_query_and_the_predicate_let_through_the_same_events(string row)
    {
        (FilterConditions conditions, bool vacuous) = Table[row];

        IReadOnlyList<string> byQuery = Query(sql => conditions.Sql(sql, Context));
        string[] byPredicate = [.. Events.Where(e => conditions.Passes(e, Context)).Select(e => e.Id).Order(StringComparer.Ordinal)];

        Assert.Equal(byPredicate, byQuery);
        if (!vacuous)
        {
            Assert.InRange(byPredicate.Length, 1, Events.Count - 1);
        }
    }

    [Fact]
    public void Every_condition_kind_has_rows_in_the_table()
    {
        static IEnumerable<FilterCondition> Flat(IEnumerable<FilterCondition> all) =>
            all.SelectMany(condition => condition is AnyOfCondition anyOf ? [condition, .. Flat(anyOf.Groups.SelectMany(group => group))] : new[] { condition });

        IEnumerable<string> kinds = typeof(FilterCondition).Assembly.GetTypes()
            .Where(type => type.IsSubclassOf(typeof(FilterCondition)) && !type.IsAbstract)
            .Select(type => (string)type.GetField("Name")!.GetValue(null)!);
        HashSet<string> tested = [.. Table.Values.SelectMany(row => Flat(row.Conditions.All)).Select(condition => condition.Kind)];

        Assert.All(kinds, kind => Assert.Contains(kind, tested));
    }

    [Fact]
    public void A_person_beside_a_car_in_the_porch_is_not_a_person_in_the_porch()
    {
        FilterEvent[] splits = [.. Events.Where(e => e.CameraId == "door" && e.Objects.Count == 2)];
        FilterConditions personInPorch = Of(new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ByName("Porch"))));
        string[] matched = Query(sql => personInPorch.Sql(sql, Context));

        // Read one condition at a time, each of these events has a person and an object in the Porch.
        Assert.NotEmpty(splits);
        Assert.All(splits, e => Assert.True(e.Objects.Any(o => o.Label == "person") && e.Objects.Any(o => o.ZonesEntered.Contains("z-porch"))));
        Assert.All(splits, e => Assert.False(personInPorch.Passes(e, Context)));
        Assert.All(splits, e => Assert.DoesNotContain(e.Id, matched));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("door only")]
    [InlineData("door and the storage notice")]
    [InlineData("no camera")]
    public void A_filter_read_through_a_scope_agrees_in_both_forms_and_shows_only_the_scope(string scope)
    {
        FilterReader reader = scope switch
        {
            "admin" => FilterReader.Admin,
            "door only" => new FilterReader(["door"], false, []),
            "door and the storage notice" => new FilterReader(["door"], false, [("system", "storage_problem")]),
            _ => new FilterReader([], false, []),
        };
        var filter = new Filter("f", "Everything", null, FilterVisibility.Public, null, FilterConditions.Everything, 1, null, Base, Base);

        IReadOnlyList<string> byQuery = Query(sql => filter.Sql(sql, reader, Context));
        string[] byPredicate = [.. Events.Where(e => filter.Passes(e, reader, Context)).Select(e => e.Id).Order(StringComparer.Ordinal)];

        Assert.Equal(byPredicate, byQuery);
        Assert.All(Events.Where(e => byPredicate.Contains(e.Id)), e => Assert.True(e.CameraId is null ? scope != "door only" : scope == "admin" || e.CameraId == "door"));
    }

    [Fact]
    public void A_fresh_connection_runs_a_time_condition_in_the_zone_it_is_given()
    {
        var nights = new FilterConditions([new TimeCondition(Week(_ => true, hour => hour >= 22 || hour < 6))]);
        var inTokyo = new FilterContext(Context.Zones, TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo"));

        string[] byQuery = Query(sql => nights.Sql(sql, inTokyo));

        Assert.Equal([.. Events.Where(e => nights.Passes(e, inTokyo)).Select(e => e.Id).Order(StringComparer.Ordinal)], byQuery);
        Assert.NotEqual(Query(sql => nights.Sql(sql, Context)), byQuery);
    }

    [Fact]
    public void Unreadable_conditions_let_nothing_through_in_both_forms()
    {
        var filter = new Filter("f", "Later", null, FilterVisibility.Public, null, null, 1, null, Base, Base);

        Assert.Empty(Query(sql => filter.Sql(sql, FilterReader.Admin, Context)));
        Assert.DoesNotContain(Events, e => filter.Passes(e, FilterReader.Admin, Context));
    }

    private static FilterConditions Of(params FilterCondition[] all) => new(all);

    private static WeekSchedule Week(Func<int, bool> day, Func<int, bool> hour)
    {
        string[] days = [.. Enumerable.Range(0, 7).Select(d => new string([.. Enumerable.Range(0, 24).Select(h => day(d) && hour(h) ? '1' : '0')]))];
        Assert.True(WeekSchedule.TryParse(days, out WeekSchedule? schedule));
        return schedule;
    }

    private string[] Query(Func<FilterSqlWriter, string> where)
    {
        // Every log database connection has the filter functions; nothing is registered here.
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        var sql = new FilterSqlWriter();
        command.CommandText = $"SELECT e.id FROM events e WHERE {where(sql)} ORDER BY e.id;";
        FilterSqlFunctions.Bind(command, sql);
        var ids = new List<string>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return [.. ids];
    }

    /// <summary>
    /// 40 events, 47 minutes apart: three cameras with two zones each (the gate's "STREET" shares the yard's "Street" whatever the case) and
    /// box-wide notices; our detector's people and cars, a camera's motion without objects, a camera's person without a score, and events
    /// with two objects, a car in a zone beside a person outside it.
    /// </summary>
    private static List<FilterEvent> MakeEvents()
    {
        string?[] cameras = ["door", "yard", "gate", null];
        var zones = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["door"] = ["z-porch", "z-drive"],
            ["yard"] = ["z-street", "z-yard"],
            ["gate"] = ["z-gate-street", "z-gate"],
        };
        var events = new List<FilterEvent>();
        for (int i = 0; i < 40; i++)
        {
            string id = $"e{i:00}";
            DateTimeOffset start = Base.AddMinutes(47 * i);
            string? camera = cameras[i % 4];
            if (camera is null)
            {
                events.Add(new FilterEvent(id, null, "system", i % 8 == 3 ? "storage_problem" : "bullseye_offline", start, []));
                continue;
            }

            string[] own = zones[camera];
            string[] entered = ((i / 4) % 4) switch
            {
                0 => [],
                1 => [own[0]],
                2 => [own[1]],
                _ => [own[0], own[1]],
            };
            double score = 0.35 + (0.015 * i);
            bool away = i % 7 == 0;
            events.Add((i % 5) switch
            {
                0 => new FilterEvent(id, camera, AnalysisSources.ServerAnalytics, "person", start, [new("person", score, entered, away)]),
                1 => new FilterEvent(id, camera, AnalysisSources.ServerAnalytics, "car", start, [new("car", score, entered, away)]),
                2 => new FilterEvent(id, camera, "onvif_profile_t", "motion", start, []),
                3 => new FilterEvent(id, camera, "onvif_profile_m", "person", start, [new("person", null, entered)]),
                _ => new FilterEvent(id, camera, AnalysisSources.ServerAnalytics, "person", start, [new("car", score, [own[0]]), new("person", score, [], away)]),
            });
        }

        return events;
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, FilterEvent e)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms)
            VALUES ($id, $source, $kind, $camera, 'info', $start, NULL, 'fixture', '{}', $start);
            """;
        command.Parameters.AddWithValue("$id", e.Id);
        command.Parameters.AddWithValue("$source", e.Source);
        command.Parameters.AddWithValue("$kind", e.Kind);
        command.Parameters.AddWithValue("$camera", (object?)e.CameraId ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", e.Start.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
        for (int n = 0; n < e.Objects.Count; n++)
        {
            FilterObject o = e.Objects[n];
            using SqliteCommand objectRow = connection.CreateCommand();
            objectRow.Transaction = transaction;
            objectRow.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, zones_entered, max_score, event_id, ptz_away, updated_ms)
                VALUES ($id, $camera, $source, $label, $start, $zones, $score, $event, $away, $start);
                """;
            objectRow.Parameters.AddWithValue("$id", $"{e.Id}-o{n}");
            objectRow.Parameters.AddWithValue("$camera", e.CameraId!);
            objectRow.Parameters.AddWithValue("$source", e.Source);
            objectRow.Parameters.AddWithValue("$label", o.Label);
            objectRow.Parameters.AddWithValue("$start", e.Start.ToUnixTimeMilliseconds());
            objectRow.Parameters.AddWithValue("$zones", JsonSerializer.Serialize(o.ZonesEntered));
            objectRow.Parameters.AddWithValue("$score", (object?)o.Score ?? DBNull.Value);
            objectRow.Parameters.AddWithValue("$event", e.Id);
            objectRow.Parameters.AddWithValue("$away", o.PtzAway ? 1 : 0);
            objectRow.ExecuteNonQuery();
        }
    }
}
