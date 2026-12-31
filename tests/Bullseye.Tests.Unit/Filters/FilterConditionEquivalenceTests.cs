using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The shared condition table of the filters: every condition kind's query form and in-memory form, on the same 40 events of a real log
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
        Berlin,
        [
            // The door has our detector on: the camera's own person and motion do not count there, its line crossings do.
            new("door", DetectorOn: true, [("onvif_profile_m", null), ("onvif_profile_t", "motion")]),
            new("yard", DetectorOn: false, [("onvif_profile_t", null), ("onvif_profile_m", "person")]),
            new("gate", DetectorOn: false, [("onvif_profile_m", "line_cross")]),
        ]);

    private static readonly List<FilterEvent> Events = MakeEvents();

    /// <summary>The fixture's 42 events and its zones, for other tables over the same events (the editor's places).</summary>
    internal static IReadOnlyList<FilterEvent> FixtureEvents => Events;

    internal static FilterContext FixtureContext => Context;

    /// <summary>The sentence the fixture's box has read, its model's bands (English), and the module whose vectors these are.</summary>
    private const string Sentence = "a person in a red jacket", EmbedModel = "embed-fixture", EmbedVersion = "1", Module = "m";

    private static readonly Bullseye.Control.Domain.SmartSearch.ScoreBands Bands =
        Bullseye.Control.Domain.SmartSearch.ScoreBands.Parse(System.Text.Json.Nodes.JsonNode.Parse("""{ "en": { "good": 0.2, "strong": 0.5 } }"""))!;

    /// <summary>
    /// Each object's crops (several per object, scored by the best, never the mean), of the fixture's model or another version.
    /// The sentence's vector is (1, 0, 0, 0).
    /// </summary>
    private static readonly (string ObjectId, string Version, float[] Vector)[] Crops =
    [
        ("e00-o0", EmbedVersion, [0.9f, 0.1f, 0, 0]),       // strong
        ("e05-o0", EmbedVersion, [0.3f, 0.95f, 0, 0]),      // good by its best crop; the mean of its two is below good
        ("e05-o0", EmbedVersion, [0, 1, 0, 0]),
        ("e10-o0", EmbedVersion, [0, 0, 1, 0]),             // nothing
        ("e01-o0", EmbedVersion, [0.6f, 0.8f, 0, 0]),       // strong, a car
        ("e06-o0", EmbedVersion, [0.25f, 0.97f, 0, 0]),     // good, a car
        ("e30-o0", "2", [1, 0, 0, 0]),                       // another version: never compared
    ];

    private readonly TempDirectory _directory = new();
    private readonly LogDatabase _database;

    /// <summary>The fixture's context with the box's <c>describes</c> lookups over the database: the kept sentence and the vector search.</summary>
    private readonly FilterContext _context;

    public FilterConditionEquivalenceTests()
    {
        var time = new ManualTimeProvider(Base);
        _database = LogDatabase.Open(Path.Combine(_directory.Path, "log.sqlite"), time, NullLogger.Instance);
        _database.Write((connection, transaction) =>
        {
            foreach (FilterEvent e in Events)
            {
                Insert(connection, transaction, e);
            }

            for (int n = 0; n < Crops.Length; n++)
            {
                using SqliteCommand crop = connection.CreateCommand();
                crop.Transaction = transaction;
                crop.CommandText = """
                    INSERT INTO embeddings (id, owner_kind, owner_id, module, kind, model, model_version, dim, vector, created_ms)
                    VALUES ($id, 'object', $owner, $module, 'image', $model, $version, $dim, $vector, $at);
                    """;
                crop.Parameters.AddWithValue("$id", $"v{n}");
                crop.Parameters.AddWithValue("$owner", Crops[n].ObjectId);
                crop.Parameters.AddWithValue("$module", Module);
                crop.Parameters.AddWithValue("$model", EmbedModel);
                crop.Parameters.AddWithValue("$version", Crops[n].Version);
                crop.Parameters.AddWithValue("$dim", Crops[n].Vector.Length);
                crop.Parameters.AddWithValue("$vector", EmbeddingVectors.Encode(Crops[n].Vector));
                crop.Parameters.AddWithValue("$at", Base.ToUnixTimeMilliseconds());
                crop.ExecuteNonQuery();
            }

            return 0;
        });

        var texts = new Bullseye.Control.Host.SmartSearch.TextVectorCache(_database, time);
        texts.Put(Sentence, EmbedModel, EmbedVersion, [1, 0, 0, 0]);
        var search = new Bullseye.Control.Host.SmartSearch.VectorSearch(_database, Module, () => true);
        _context = new Bullseye.Control.Host.SmartSearch.FilterVectors(Module, texts, search,
            (model, version) => model == EmbedModel && version == EmbedVersion ? Bands : null)
        {
            StoredAttributes = objectId => [.. AttributeRows
                .Where(row => objectId == $"{row.Key.Split('-')[1]}-o0")
                .Select(row => new StoredAttributeValue(row.Value.Key.Split(':')[0], row.Value.Key.Split(':')[1], row.Value.Confidence))],
            AttributeLeast = camera => camera == "yard" ? 0.45 : 0.5,
        }.Over(Context);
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
        ["zone, silent while PTZ away"] = (Of(new ZoneCondition(Pick.Only(ZonePick.ById("z-porch")), WholeFrameWhenPtzAway: false)), false),
        ["zone by name, whole frame of each camera that has it while PTZ away"] = (Of(new ZoneCondition(Pick.Only(ZonePick.ByName("street")))), false),
        ["moving into a zone, silent while PTZ away"] = (Of(new MovingCondition([ZonePick.ById("z-porch")], WholeFrameWhenPtzAway: false)), false),
        ["time: nights on the box clock, across DST"] = (Of(new TimeCondition(Week(_ => true, hour => hour >= 22 || hour < 6))), false),
        ["time: Sunday only"] = (Of(new TimeCondition(Week(day => day == 6, _ => true))), false),
        ["time: the hour DST skips and the one after"] = (Of(new TimeCondition(Week(day => day == 6, hour => hour is 2 or 3))), false),
        ["mode: Away (no mode matches nothing)"] = (Of(new ModeCondition(Pick.Only(BuiltInModes.Away))), false),
        ["mode: Home or Away (no mode still matches nothing)"] = (Of(new ModeCondition(Pick.Only(BuiltInModes.Home, BuiltInModes.Away))), false),
        ["mode: Away, a person at the door"] = (Of(new ModeCondition(Pick.Only(BuiltInModes.Away)), new CameraCondition(Pick.Only("door")), new LabelCondition(Pick.Only("person"), null)), false),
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
        ["dwell in a zone by name"] = (Of(new DwellCondition([ZonePick.ByName("porch")], 30)), false),
        ["dwell in zones by id, at night at the moment it came of age"] = (Of(new DwellCondition([ZonePick.ById("z-street"), ZonePick.ById("z-gate")], 20, Week(_ => true, hour => hour >= 22 || hour < 6))), false),
        ["dwell anywhere in the picture"] = (Of(new DwellCondition([], 45)), false),
        ["dwell anywhere, Sunday at the moment"] = (Of(new DwellCondition([], 10, Week(day => day == 6, _ => true))), false),
        ["moving into a zone"] = (Of(new MovingCondition([ZonePick.ByName("Street")])), false),
        ["moving into a zone at night, or the whole picture while away"] = (Of(new MovingCondition([ZonePick.ById("z-porch")], Week(_ => true, hour => hour >= 22 || hour < 6), WholeFrameWhenPtzAway: true)), false),
        ["moving at all"] = (Of(new MovingCondition([])), false),
        ["first confirmed step"] = (Of(new FirstStepCondition()), false),
        ["first confirmed step, Sunday"] = (Of(new FirstStepCondition(Week(day => day == 6, _ => true))), false),
        ["count in a zone"] = (Of(new CountCondition([ZonePick.ByName("Porch"), ZonePick.ByName("Yard")], 3)), false),
        ["line crossed, any"] = (Of(new LineCrossedCondition(Pick.Any<string>())), false),
        ["line crossed, one line one way"] = (Of(new LineCrossedCondition(Pick.Only("Gate line"), LineCrossedCondition.AToB)), false),
        ["line crossed, leave one out, the camera's"] = (Of(new LineCrossedCondition(new Pick<string>([], ["Fence"]), null, LineCrossedCondition.FromCamera)), false),
        ["counted (the built-in Camera events)"] = (Of(new CountedCondition()), false),
        ["list match, one list"] = (Of(new ListMatchCondition(["l-vip"])), false),
        ["list match, either of two, one gone"] = (Of(new ListMatchCondition(["l-banned", "l-gone"])), false),
        ["list match as a person reads it: one list on one camera, another on every one"] = (Of(new ListMatchCondition(["l-banned", "l-vip"])
        { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["l-vip"] = new HashSet<string>(["yard"]) } }), false),
        ["list match as a person reads it: on one camera"] = (Of(new ListMatchCondition(["l-banned"])
        { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["l-banned"] = new HashSet<string>(["door"]) } }), false),
        ["list match as a person reads it, in an OR group: on one camera, or a person"] = (Of(new AnyOfCondition(
            [[new ListMatchCondition(["l-banned"]) { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["l-banned"] = new HashSet<string>(["door"]) } }],
            [new KindCondition(Pick.Only("person"))]])), false),
        ["list match in an OR group, or a person"] = (Of(new AnyOfCondition([[new ListMatchCondition(["l-vip"])], [new KindCondition(Pick.Only("person"))]])), false),
        ["text match: as read, with similar characters, one off"] = (Of(new TextMatchCondition("QX7KZ93")), false),
        ["text match: one character any"] = (Of(new TextMatchCondition("qx7k?93")), false),
        ["text match: a run of any"] = (Of(new TextMatchCondition("WW*")), false),
        ["text match as Search asks it: a part of the plate"] = (Of(new TextMatchCondition("X7K") { Parts = true }), false),
        ["text match as Search asks it: a part with a similar character"] = (Of(new TextMatchCondition("K29") { Parts = true }), false),
        ["text match as Search asks it: a part at the end"] = (Of(new TextMatchCondition("234") { Parts = true }), false),
        ["text match as Search asks it: two characters are no part"] = (Of(new TextMatchCondition("X7") { Parts = true }), true),
        ["text match and a list"] = (Of(new TextMatchCondition("QX7KZ93"), new ListMatchCondition(["l-banned"])), false),
        ["identity match: a person, named with a word only"] = (Of(new IdentityMatchCondition(["p-a"])), false),
        ["identity match: either of two, one gone"] = (Of(new IdentityMatchCondition(["p-a", "p-b", "p-gone"])), false),
        ["identity match as Search asks it: on the cameras the asker reads faces of"] = (Of(new IdentityMatchCondition(["p-a", "p-b"]) { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["p-a"] = new HashSet<string>(["yard"]), ["p-b"] = new HashSet<string>(["yard"]) } }), false),
        ["identity match as Search asks it: on no camera, nothing"] = (Of(new IdentityMatchCondition(["p-a"]) { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["p-a"] = new HashSet<string>() } }), true),
        ["identity match as a person reads it: a person on one camera, a vehicle on every one"] = (Of(new IdentityMatchCondition(["p-a", "p-b", "v-a"])
        { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["p-a"] = new HashSet<string>(["yard"]), ["p-b"] = new HashSet<string>(["yard"]) } }), false),
        ["identity match: a vehicle its read names, on a list or not"] = (Of(new IdentityMatchCondition(["v-a"])), false),
        ["identity match: a vehicle known only by the list it was on"] = (Of(new IdentityMatchCondition(["v-b"])), false),
        ["identity match: a vehicle only a list of a read of another names"] = (Of(new IdentityMatchCondition(["v-d", "v-a"])), false),
        ["identity match: a person or a vehicle"] = (Of(new IdentityMatchCondition(["p-a", "v-a"])), false),
        ["unknown face: a suggestion is unknown too"] = (Of(new UnknownFaceCondition()), false),
        ["unknown face as Search asks it: on one camera"] = (Of(new UnknownFaceCondition { Cameras = new HashSet<string>(["gate"]) }), false),
        ["a person or an unknown face"] = (Of(new AnyOfCondition([[new IdentityMatchCondition(["p-b"])], [new UnknownFaceCondition()]])), false),
        ["unknown face on a camera"] = (Of(new UnknownFaceCondition(), new CameraCondition(Pick.Only("yard"))), false),
        ["attribute: an upper colour"] = (Of(new AttributeCondition("upper_color", ["red"])), false),
        ["attribute: raised to a least confidence"] = (Of(new AttributeCondition("upper_color", ["red"], 0.6)), false),
        ["attribute: below the camera's bar is never named, whatever the least"] = (Of(new AttributeCondition("lower_color", ["green"], 0.1)), true),
        ["attribute bound to its person in a zone"] = (Of(new AttributeCondition("upper_color", ["red", "blue"]), new LabelCondition(Pick.Only("person"), null),
            new ZoneCondition(Pick.Only(ZonePick.ByName("Gate")))), false),
        ["attribute in OR groups, one bound to a car"] = (Of(new AnyOfCondition(
            [
                [new AttributeCondition("color", ["white"])],
                [new AttributeCondition("color", ["red"]), new LabelCondition(Pick.Only("car"), 0.4)],
            ])), false),
        ["person, and an upper or a lower colour in OR groups"] = (Of(new LabelCondition(Pick.Only("person"), null), new AnyOfCondition(
            [
                [new AttributeCondition("upper_color", ["red"])],
                [new AttributeCondition("lower_color", ["blue"])],
            ])), false),
        ["person, red top, in either of two zones"] = (Of(new LabelCondition(Pick.Only("person"), null),
            new AttributeCondition("upper_color", ["red"]), new AnyOfCondition(
            [
                [new ZoneCondition(Pick.Only(ZonePick.ByName("Gate")))],
                [new ZoneCondition(Pick.Only(ZonePick.ByName("Porch")))],
            ])), false),
        ["(person in a zone) OR (red top)"] = (Of(new AnyOfCondition(
            [
                [new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ByName("Gate")))],
                [new AttributeCondition("upper_color", ["red"])],
            ])), false),
        ["describes: good"] = (Of(new DescribesCondition(Sentence, StrengthWords.Good)), false),
        ["describes: strong, and a person"] = (Of(new DescribesCondition(Sentence, StrengthWords.Strong), new LabelCondition(Pick.Only("person"), null)), false),
        ["describes: never read, nothing"] = (Of(new DescribesCondition("a sentence the worker never read", StrengthWords.Good)), true),
        ["describes and an attribute"] = (Of(new DescribesCondition(Sentence, StrengthWords.Good), new AttributeCondition("upper_color", ["red"])), false),
        ["Stays as backfilled: label, zone and dwell"] = (Of(new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ByName("Porch"))), new DwellCondition([ZonePick.ByName("Porch")], 30)), false),
        ["OR group of facts"] = (Of(new AnyOfCondition([[new FirstStepCondition()], [new CountedCondition()]])), false),
        ["F3: moving into a zone with the score at the entry"] = (Of(new MovingCondition([ZonePick.ByName("Street"), ZonePick.ByName("Porch")], MinScore: 0.5)), false),
        ["F3: moving into a zone, one left out"] = (Of(new MovingCondition([ZonePick.ByName("Street"), ZonePick.ByName("Porch")], LeaveOut: [ZonePick.ById("z-street")])), false),
        ["F3: dwell in a zone with the best score while inside"] = (Of(new DwellCondition([ZonePick.ByName("Porch"), ZonePick.ByName("Yard")], 10, MinScore: 0.6)), false),
        ["F3: dwell in zones, one left out by name"] = (Of(new DwellCondition([ZonePick.ById("z-street"), ZonePick.ById("z-gate")], 10, LeaveOut: [ZonePick.ByName("Street")])), false),
        ["F3: dwell anywhere, outside a zone from N on"] = (Of(new DwellCondition([], 30, LeaveOut: [ZonePick.ByName("Porch"), ZonePick.ById("z-yard")])), false),
        ["F3: dwell anywhere, the score from N on"] = (Of(new DwellCondition([], 30, MinScore: 0.6)), false),
        ["F3: first step with its score"] = (Of(new FirstStepCondition(MinScore: 0.6)), false),
        ["F3: first step, outside the zones left out"] = (Of(new FirstStepCondition(LeaveOut: [ZonePick.ByName("Porch"), ZonePick.ByName("Street")])), false),
        ["F3: the whole picture at each step while away, at night, with a score"] = (Of(new MovingCondition([ZonePick.ById("z-gate")], Week(_ => true, hour => hour >= 22 || hour < 6), WholeFrameWhenPtzAway: true, MinScore: 0.5)), false),
        ["F7: a label's own least confidence down to the floor finds weak detections"] = (Of(new LabelCondition(Pick.Only("person"), 0.2)), false),
        ["F7: any label from 0.2 in the Porch: the weak person, not the weak car under it"] = (Of(new LabelCondition(Pick.Any<string>(), 0.2), new ZoneCondition(Pick.Only(ZonePick.ByName("Porch")))), false),
        ["F7: an OR group asks for weak detections in one group only"] = (Of(new AnyOfCondition(
            [
                [new LabelCondition(Pick.Only("car"), 0.1)],
                [new CameraCondition(Pick.Only("door"))],
            ])), false),
    };

    [Theory]
    [MemberData(nameof(Rows))]
    public void A_weak_detection_passes_only_a_group_that_asks_for_a_least_confidence_of_its_own(string row)
    {
        (FilterConditions conditions, _) = Table[row];
        static bool Asks(IReadOnlyList<FilterCondition> group) =>
            group.Any(condition => condition is LabelCondition { MinConfidence: not null }
                || condition is AnyOfCondition anyOf && anyOf.Groups.Any(Asks));

        string[] weak = [.. Events.Where(e => e.Weak).Select(e => e.Id)];
        IReadOnlyList<string> byQuery = Query(sql => conditions.Sql(sql, Context));
        string[] byPredicate = [.. Events.Where(e => e.Weak && conditions.Passes(e, Context)).Select(e => e.Id)];

        Assert.Equal(2, weak.Length);
        if (!Asks(conditions.All))
        {
            Assert.Empty(byPredicate);
            Assert.DoesNotContain(byQuery, weak.Contains);
        }
    }

    [Fact]
    public void Weak_detections_reach_the_filters_that_ask_for_them_and_no_built_in_one()
    {
        FilterEvent person = Events.Single(e => e.Id == "w00");
        FilterEvent car = Events.Single(e => e.Id == "w01");

        // A person of 0.25 in the Porch: a filter asking for people from 0.2 finds it; one from 0.3, or inheriting the camera's, does not.
        Assert.True(Of(new LabelCondition(Pick.Only("person"), 0.2)).Passes(person, Context));
        Assert.False(Of(new LabelCondition(Pick.Only("person"), 0.3)).Passes(person, Context));
        Assert.False(Of(new LabelCondition(Pick.Only("person"), null)).Passes(person, Context));
        Assert.False(Of(new CameraCondition(Pick.Only("door"))).Passes(person, Context));
        Assert.False(BuiltInFilters.AllEventsConditions.Passes(person, Context));
        Assert.False(BuiltInFilters.DetectionsConditions.Passes(person, Context));
        Assert.True(Of(new AnyOfCondition([[new LabelCondition(Pick.Only("car"), 0.1)], [new CameraCondition(Pick.Only("door"))]])).Passes(car, Context));
        Assert.False(Of(new AnyOfCondition([[new LabelCondition(Pick.Only("car"), 0.1)], [new CameraCondition(Pick.Only("door"))]])).Passes(person, Context));
        Assert.Contains("w00", Query(sql => Of(new LabelCondition(Pick.Only("person"), 0.2)).Sql(sql, Context)));
        Assert.DoesNotContain("w00", Query(sql => BuiltInFilters.AllEventsConditions.Sql(sql, Context)));
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void The_query_and_the_predicate_let_through_the_same_events(string row)
    {
        (FilterConditions conditions, bool vacuous) = Table[row];

        IReadOnlyList<string> byQuery = Query(sql => conditions.Sql(sql, _context));
        string[] byPredicate = [.. Events.Where(e => conditions.Passes(e, _context)).Select(e => e.Id).Order(StringComparer.Ordinal)];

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
    public void A_person_passes_only_where_a_face_named_them_with_its_word_and_an_unknown_face_only_where_one_named_no_one()
    {
        // A name without its word, a suggestion and a plate naming an id are never the person; a suggestion is an unknown face.
        Assert.Equal(["f00"], Query(sql => Of(new IdentityMatchCondition(["p-a"])).Sql(sql, Context)));
        Assert.Equal(["f00"], [.. Events.Where(e => Of(new IdentityMatchCondition(["p-a"])).Passes(e, Context)).Select(e => e.Id)]);
        Assert.Equal(["f01"], Query(sql => Of(new IdentityMatchCondition(["p-a", "p-b"]) { Cameras = new Dictionary<string, IReadOnlySet<string>> { ["p-a"] = new HashSet<string>(["yard"]), ["p-b"] = new HashSet<string>(["yard"]) } }).Sql(sql, Context)));
        Assert.Equal(["f03", "f04"], Query(sql => Of(new UnknownFaceCondition()).Sql(sql, Context)));
        Assert.Equal(["f03", "f04"], [.. Events.Where(e => Of(new UnknownFaceCondition()).Passes(e, Context)).Select(e => e.Id)]);
        Assert.Empty(Query(sql => Of(new IdentityMatchCondition(["p-c"])).Sql(sql, Context)));
    }

    [Fact]
    public void A_read_that_says_whose_it_is_is_of_no_one_else_whatever_its_lists_say()
    {
        // The feed, a preview and a count ask the query form; the notices ask the other.
        foreach ((string who, List<string> found) in new[] { ("v-c", (List<string>)["v06"]), ("v-d", []) })
        {
            FilterConditions named = Of(new IdentityMatchCondition([who]));
            Assert.Equal(found, Query(sql => named.Sql(sql, Context)));
            Assert.Equal(found, Events.Where(e => named.Passes(e, Context)).Select(e => e.Id));
        }
    }

    [Fact]
    public void A_vehicle_passes_where_a_read_names_it_or_a_list_it_was_on_does_and_alerts_only_by_a_sure_read()
    {
        FilterConditions either = Of(new IdentityMatchCondition(["p-a", "v-a"]));
        Assert.Equal(["f00", "v00", "v01", "v02"], Query(sql => either.Sql(sql, Context)));
        Assert.Equal(["f00", "v00", "v01", "v02"], [.. Events.Where(e => either.Passes(e, Context)).Select(e => e.Id)]);

        // A reading that can alert leaves the unsure read out, in both forms, as a list's notice does.
        FilterContext alerting = Context with { Alerting = true };
        Assert.Equal(["f00", "v00", "v01"], Query(sql => either.Sql(sql, alerting)));
        Assert.Equal(["f00", "v00", "v01"], [.. Events.Where(e => either.Passes(e, alerting)).Select(e => e.Id)]);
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
            IReadOnlyDictionary<string, string> facts = TrackFactsOf(i, start, i % 5 == 4 ? [own[0]] : entered, away);
            events.Add((i % 5) switch
            {
                0 => new FilterEvent(id, camera, AnalysisSources.ServerAnalytics, "person", start, [new("person", score, entered, away)], facts),
                1 => new FilterEvent(id, camera, AnalysisSources.ServerAnalytics, "car", start, [new("car", score, entered, away)], WithLists(facts, i)),
                2 => new FilterEvent(id, camera, "onvif_profile_t", "motion", start, []),
                3 when i % 10 == 8 => new FilterEvent(id, camera, "onvif_profile_m", CameraEventKinds.LineCross, start, [], LineFactsOf(i, start)),
                3 => new FilterEvent(id, camera, "onvif_profile_m", "person", start, [new("person", null, entered)]),
                _ => new FilterEvent(id, camera, AnalysisSources.ServerAnalytics, "person", start, [new("car", score, [own[0]]), new("person", score, [], away)], facts),
            });
        }

        // Two weak detections, kept below the camera's threshold (detection.keep_weak): a person in the Porch at 0.25 and a car at 0.15.
        Dictionary<string, string> Weak(Dictionary<string, string> facts)
        {
            facts[WeakDetections.Data] = WeakDetections.Yes;
            return facts;
        }

        DateTimeOffset late = Base.AddMinutes(47 * 40);
        events.Add(new FilterEvent("w00", "door", AnalysisSources.ServerAnalytics, "person", late,
            [new("person", 0.25, ["z-porch"], Weak: true)], Weak(TrackFactsOf(5, late, ["z-porch"], away: false))));
        events.Add(new FilterEvent("w01", "yard", AnalysisSources.ServerAnalytics, "car", late.AddMinutes(47),
            [new("car", 0.15, [], Weak: true)], Weak(TrackFactsOf(6, late.AddMinutes(47), [], away: false))));

        // A faces module's face events, one per track, as its ingest writes them: a name with its word, another person's, a name
        // without its word (never a name), a suggestion (unknown, never a name), an unknown face, and a plate read naming a person's id with
        // no face at all.
        DateTimeOffset faces = late.AddMinutes(94);
        FilterEvent Face(int n, string camera, string kind, Dictionary<string, string> data) =>
            new($"f{n:00}", camera, AnalysisSources.ServerAnalytics, kind, faces.AddMinutes(47 * n), [], data);
        events.Add(Face(0, "door", "face", new() { [IdentityMatchCondition.DataKey] = "p-a", [ListMatchCondition.WordKey] = "likely", ["method"] = "face" }));
        events.Add(Face(1, "yard", "face", new() { [IdentityMatchCondition.DataKey] = "p-b", [ListMatchCondition.WordKey] = "high", ["method"] = "face" }));
        events.Add(Face(2, "door", "face", new() { [IdentityMatchCondition.DataKey] = "p-a", ["method"] = "face" }));
        events.Add(Face(3, "gate", "face", new() { [UnknownFaceCondition.DataKey] = "true", ["suggestion"] = """{"identityId":"p-a","confidence":0.6}""" }));
        events.Add(Face(4, "yard", "face", new() { [UnknownFaceCondition.DataKey] = "true" }));
        events.Add(Face(5, "door", "plate", new() { [IdentityMatchCondition.DataKey] = "p-c", [UnknownFaceCondition.DataKey] = "false" }));

        // A plates module's read events: the known vehicle a read matched, on no list; one from before reads named it, known by the list it was
        // on; an unsure read; and what is no list's identities at all, which names no one.
        FilterEvent Plate(int n, string camera, Dictionary<string, string> data) =>
            new($"v{n:00}", camera, AnalysisSources.ServerAnalytics, "plate", faces.AddMinutes(47 * (n + 6)), [], new Dictionary<string, string>(data) { [TextMatchCondition.DataKey] = "MM11MM1" });
        events.Add(Plate(0, "gate", new() { [IdentityMatchCondition.DataKey] = "v-a" }));
        events.Add(Plate(1, "yard", new() { [ListMatchCondition.IdentitiesKey] = """{"l-old":"v-a","l-other":"v-b"}""" }));
        events.Add(Plate(2, "gate", new() { [IdentityMatchCondition.DataKey] = "v-a", ["low"] = "true" }));
        events.Add(Plate(3, "gate", new() { [ListMatchCondition.IdentitiesKey] = """["v-a","v-b"]""" }));
        events.Add(Plate(4, "gate", new() { [ListMatchCondition.IdentitiesKey] = "not json v-a" }));
        events.Add(Plate(5, "gate", new() { [ListMatchCondition.IdentitiesKey] = """{"l-old":{"id":"v-a"}}""" }));

        events.Add(Plate(6, "gate", new() { [IdentityMatchCondition.DataKey] = "v-c", [ListMatchCondition.IdentitiesKey] = """{"l-old":"v-d"}""" }));

        // A module's results are on the track's own event: the best value of each attribute at the camera's bar, with its
        // probability and row; one with no value at all; one unreadable.
        void Enrich(string id, string attributes, string confidences, string rows)
        {
            int at = events.FindIndex(e => e.Id == id);
            events[at] = events[at] with
            {
                Data = new Dictionary<string, string>(events[at].Data, StringComparer.Ordinal)
                {
                    [EventEnrichment.KeyOf(Module)] = attributes == "not json" ? attributes
                        : $$"""{"{{AttributeCondition.DataKey}}":{{attributes}},"{{AttributeCondition.ConfidencesKey}}":{{confidences}},"{{AttributeCondition.RowsKey}}":{{rows}}}""",
                },
            };
        }

        Enrich("e00", """{"upper_color":"red","lower_color":"blue"}""", """{"upper_color":0.9,"lower_color":0.6}""", """["r-e00-u","r-e00-l"]""");
        Enrich("e05", """{"upper_color":"red"}""", """{"upper_color":0.55}""", """["r-e05-u"]""");
        Enrich("e10", """{"upper_color":"blue"}""", """{"upper_color":0.7}""", """["r-e10-u"]""");
        Enrich("e01", """{"color":"white"}""", """{"color":0.85}""", """["r-e01-c"]""");
        Enrich("e06", """{"color":"red"}""", """{"color":0.65}""", """["r-e06-c"]""");
        Enrich("e20", "{}", "{}", "[]");
        Enrich("e25", "not json", "not json", "not json");
        Enrich("e30", """{"upper_color":"red","direction":"left"}""", """{"upper_color":0.95,"direction":1}""", """["r-e30-u","r-e30-d"]""");
        // Every object's event knows its object, as the box reads it.
        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].Objects.Count > 0)
            {
                events[i] = events[i] with { ObjectId = $"{events[i].Id}-o0" };
            }
        }

        // Home and Away: each event's mode as it started, a third from before modes existed (none).
        return [.. events.Select((e, i) => e with { Mode = (i % 3) switch { 0 => null, 1 => BuiltInModes.Home, _ => BuiltInModes.Away } })];
    }

    /// <summary>
    /// The attribute rows of the fixture's objects, by id (<c>r-&lt;event&gt;-…</c>): the search key and the probability. Those of e36, e33 and e09
    /// are objects whose events were never enriched, read by the rows alone: its surest value counts, at its camera's bar (0.5, the yard's 0.45).
    /// </summary>
    private static readonly Dictionary<string, (string Key, double Confidence)> AttributeRows = new(StringComparer.Ordinal)
    {
        ["r-e00-u"] = ("upper_color:red", 0.9),
        ["r-e00-l"] = ("lower_color:blue", 0.6),
        ["r-e05-u"] = ("upper_color:red", 0.55),
        ["r-e05-unnamed"] = ("lower_color:green", 0.3),
        ["r-e10-u"] = ("upper_color:blue", 0.7),
        ["r-e01-c"] = ("color:white", 0.85),
        ["r-e06-c"] = ("color:red", 0.65),
        ["r-e30-u"] = ("upper_color:red", 0.95),
        ["r-e30-d"] = ("direction:left", 1),
        ["r-e36-u"] = ("upper_color:red", 0.8),
        ["r-e36-b"] = ("upper_color:blue", 0.6),
        ["r-e33-u"] = ("upper_color:red", 0.4),
        ["r-e09-u"] = ("upper_color:red", 0.47),
    };

    /// <summary>
    /// The facts of one of our tracks, varied with <paramref name="i"/>: a visit of each zone it entered, some long, some moving, some crowded;
    /// how long it was seen; its first confirmed step and when it moved, for some. Some visits come of age past 22:00 or into Sunday while
    /// the track started before, so a schedule read at the event's start would disagree.
    /// </summary>
    private static Dictionary<string, string> TrackFactsOf(int i, DateTimeOffset start, string[] zones, bool away)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal) { ["model"] = "yolo11n" };
        long startMs = start.ToUnixTimeMilliseconds();
        for (int z = 0; z < zones.Length; z++)
        {
            var visit = new ZoneVisitFact(startMs + ((i * 13 + z * 5) % 50 * 60_000), (i * 17 + z * 11) % 60 * 1000, (i + z) % 3 == 0, 1 + ((i / 4 + z) % 4),
                (i + z) % 6 == 5 ? null : 0.3 + ((i * 3 + z * 5) % 7 * 0.1), (i + z) % 5 == 4 ? null : 0.35 + ((i * 5 + z) % 6 * 0.1));
            EventFacts.AddVisit(facts, zones[z], visit);
        }

        facts[EventFacts.TrackKey] = new TrackFact(
            startMs,
            i * 11 % 90 * 1000,
            i % 2 == 0 ? startMs + 1000 : null,
            i % 3 != 1 ? startMs + (i % 4 * 20 * 60_000) : null,
            away ? startMs + 3000 : null,
            i % 3 == 2 ? null : 0.4 + (i % 5 * 0.1),
            i % 4 == 3 ? null : [.. zones.Take(i % 3)],
            i % 6 == 5 ? null : StepsOf(i, startMs, zones, away)).ToJson();
        return facts;
    }

    /// <summary>
    /// The track's steps, varied with <paramref name="i"/>: inside some of its zones or none, away or home, moving or not, a score that rises;
    /// some 40 min apart, so that a step falls past 22:00 or after N.
    /// </summary>
    private static List<StepFact> StepsOf(int i, long startMs, string[] zones, bool away)
    {
        var steps = new List<StepFact>();
        for (int k = 0; k < 1 + (i % 4); k++)
        {
            // The first step is outside every zone with a good score: before N it must not count for "from N on".
            string[] inside = k == 0 ? [] : [.. zones.Where((_, z) => (i + k + z) % 3 != 0)];
            steps.Add(new StepFact(startMs + (k * ((i % 3) + 1) * 13_000) + (k > 1 ? 40 * 60_000 : 0), inside, away && k % 2 == 1 || (i + k) % 9 == 0, k > 0 || i % 2 == 0,
                k == 0 ? 0.9 : 0.3 + ((i + (k * 2)) % 7 * 0.1)));
        }

        return steps;
    }

    /// <summary>
    /// The lists a read matched (<see cref="ListMatchCondition.DataKey"/>), varied with <paramref name="i"/>: one list, two, none,
    /// unreadable, not an array, or not written at all.
    /// </summary>
    private static Dictionary<string, string> WithLists(IReadOnlyDictionary<string, string> facts, int i)
    {
        var data = new Dictionary<string, string>(facts, StringComparer.Ordinal);
        string? lists = (i / 5 % 6) switch
        {
            0 => "[\"l-banned\"]",
            1 => "[\"l-banned\",\"l-vip\"]",
            2 => "[]",
            3 => "not json",
            4 => "{\"x\":\"l-vip\"}",
            _ => null,
        };
        if (lists is not null)
        {
            data[ListMatchCondition.DataKey] = lists;
        }

        // The read the event shows, by its text and its enrichments row: as read, with a similar character (Z read as 2), one
        // character short, another plate, or none.
        string? text = (i / 5 % 5) switch
        {
            0 => "QX7KZ93",
            1 => "QX7K293",
            2 => "QX7KZ9",
            3 => "WW1234",
            _ => null,
        };
        if (text is not null)
        {
            data[TextMatchCondition.DataKey] = text;
            data[TextMatchCondition.ReadKey] = $"n{i:00}";
        }

        return data;
    }

    /// <summary>A camera's line crossing: one of two lines, one way, the other, or the way not said.</summary>
    private static Dictionary<string, string> LineFactsOf(int i, DateTimeOffset start) => new(StringComparer.Ordinal)
    {
        [EventFacts.LinesKey] = EventFacts.LinesJson(
        [
            new LineFact(i % 20 == 8 ? "Gate line" : "Fence", LineCrossedCondition.FromCamera, (i / 10 % 3) switch
            {
                0 => LineCrossedCondition.AToB,
                1 => null,
                _ => LineCrossedCondition.BToA,
            }, start.ToUnixTimeMilliseconds()),
        ]),
    };

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, FilterEvent e)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms, weak, mode)
            VALUES ($id, $source, $kind, $camera, 'info', $start, NULL, 'fixture', $data, $start, $weak, $mode);
            """;
        command.Parameters.AddWithValue("$mode", (object?)e.Mode ?? DBNull.Value);
        command.Parameters.AddWithValue("$weak", WeakDetections.Of(e.Data) ? 1 : 0);
        command.Parameters.AddWithValue("$id", e.Id);
        command.Parameters.AddWithValue("$source", e.Source);
        command.Parameters.AddWithValue("$kind", e.Kind);
        command.Parameters.AddWithValue("$camera", (object?)e.CameraId ?? DBNull.Value);
        command.Parameters.AddWithValue("$start", e.Start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(e.Data));
        command.ExecuteNonQuery();
        foreach ((string rowId, (string key, double confidence)) in AttributeRows.Where(row => row.Key.StartsWith($"r-{e.Id}-", StringComparison.Ordinal)))
        {
            using SqliteCommand attribute = connection.CreateCommand();
            attribute.Transaction = transaction;
            attribute.CommandText = """
                INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
                VALUES ($id, $object, 'm', 'attribute', 'recorded', 'zero-shot', 'v1', '{}', $confidence, $key, $start, $start);
                """;
            attribute.Parameters.AddWithValue("$id", rowId);
            attribute.Parameters.AddWithValue("$object", $"{e.Id}-o0");
            attribute.Parameters.AddWithValue("$confidence", confidence);
            attribute.Parameters.AddWithValue("$key", key);
            attribute.Parameters.AddWithValue("$start", e.Start.ToUnixTimeMilliseconds());
            attribute.ExecuteNonQuery();
        }

        if (e.Data.TryGetValue(TextMatchCondition.ReadKey, out string? readId) && e.Data.TryGetValue(TextMatchCondition.DataKey, out string? text))
        {
            using SqliteCommand read = connection.CreateCommand();
            read.Transaction = transaction;
            read.CommandText = """
                INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
                VALUES ($id, $object, 'm', 'text', 'recorded', 'ocr', 'v1', $value, 0.9, $key, $start, $start);
                """;
            read.Parameters.AddWithValue("$id", readId);
            read.Parameters.AddWithValue("$object", $"{e.Id}-o0");
            read.Parameters.AddWithValue("$value", JsonSerializer.Serialize(new { text }));
            read.Parameters.AddWithValue("$key", Bullseye.Control.Domain.Tier2.EnrichmentText.Fold(text));
            read.Parameters.AddWithValue("$start", e.Start.ToUnixTimeMilliseconds());
            read.ExecuteNonQuery();
        }
        for (int n = 0; n < e.Objects.Count; n++)
        {
            FilterObject o = e.Objects[n];
            using SqliteCommand objectRow = connection.CreateCommand();
            objectRow.Transaction = transaction;
            objectRow.CommandText = """
                INSERT INTO objects (id, camera_id, source, label, start_ms, zones_entered, max_score, event_id, ptz_away, updated_ms, weak)
                VALUES ($id, $camera, $source, $label, $start, $zones, $score, $event, $away, $start, $weak);
                """;
            objectRow.Parameters.AddWithValue("$weak", o.Weak ? 1 : 0);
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
