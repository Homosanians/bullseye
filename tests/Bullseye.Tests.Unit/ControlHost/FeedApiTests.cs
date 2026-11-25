using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Search;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The Alerts feed (1d Task 15d) against the in-memory host: rows, order, groups, filters, marks, False alarm and Why.</summary>
public sealed class FeedApiTests
{
    private const string Feed = "api/v1/feed";

    private static readonly string[] PersonOnly = ["person"];
    private static readonly string[] GateOnly = ["gate"];

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();
    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        Zones(host, "gate", ("z-gate-street", "Street"), ("z-gate-drive", "Dune"));
        Zones(host, "yard", ("z-yard-street", "street"), ("z-yard-lawn", "Lawn"));
        await host.SignInAsync();
        return host;
    }

    private static void Zones(ControlHostFixture host, string camera, params (string Id, string Name)[] zones) =>
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace(camera,
            [.. zones.Select((zone, n) => new Zone(zone.Id, zone.Name, ZoneKind.Zone, Square, ["person"], null, null, $"zone-{n + 1}"))]));

    /// <summary>A tracked object of our detector, its event and its review item; ended at <paramref name="end"/> when given.</summary>
    private static (string EventId, string ObjectId) Seen(ControlHostFixture host, string camera, TimeSpan after, string label = "person", string[]? zones = null, TimeSpan? lasting = null)
    {
        DateTimeOffset start = host.Time.GetUtcNow() + after;
        DateTimeOffset? end = lasting is { } span ? start + span : null;
        var e = new BoxEvent(EventIds.New(start, Random), AnalysisSources.ServerAnalytics, label, camera, EventSeverity.Info, start, end, $"Detector: {label}", new Dictionary<string, string>());
        host.Events.Insert(e);
        string id = GlobalIds.New(start, Random);
        ObjectStore objects = host.Services.GetRequiredService<ObjectStore>();
        LogsHarness.PutObject(host.Services.GetRequiredService<LogDatabase>(), objects, new ObjectRow(id, camera, AnalysisSources.ServerAnalytics, label, null, start, end, end is null ? null : "event", 0.9, "t-" + id, e.Id, "i-" + id, start, ZonesEntered: zones ?? []));
        objects.Upsert(new ReviewItemRow("i-" + id, camera, start, end, "alert"));
        return (e.Id, id);
    }

    private static string Alert(ControlHostFixture host, (string EventId, string ObjectId) seen, string rule = "r-gate", string urgency = "normal", string[]? zones = null, bool verdict = true)
    {
        BoxEvent e = host.Events.Find(seen.EventId)!;
        AlertMatchStore matches = host.Services.GetRequiredService<AlertMatchStore>();
        string id = matches.Add(rule, rule == "r-gate" ? "People at the gate" : "Rule " + rule, urgency, e.CameraId!, e.Id, seen.ObjectId, "i-" + seen.ObjectId, e.StartUtc, MatchTriggers.Enters, zones ?? [])!;

        // F5b: the box has switched, so a row's urgency is its event's kept verdict, as the rules' reader keeps it when a critical rule's filter passes it.
        if (urgency == "critical" && verdict)
        {
            host.Services.GetRequiredService<VerdictStore>().Note(e.Id, new StoredVerdict(new RuleVerdict(NoticeLevel.Critical, false), [rule], [rule]));
        }
        if (e.EndUtc is { } end)
        {
            matches.End(e.Id, end);
        }

        return id;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string query)
    {
        using HttpResponseMessage response = await client.GetAsync(Feed + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static string[] Ids(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];

    [Fact]
    public async Task A_car_standing_at_the_gate_is_one_row_with_its_duration()
    {
        await using ControlHostFixture host = await HostAsync();
        string row = Alert(host, Seen(host, "gate", TimeSpan.Zero, "vehicle", ["z-gate-drive"], lasting: TimeSpan.FromMinutes(5)), zones: ["z-gate-drive"]);

        JsonElement item = Assert.Single((await GetAsync(host.Client, "")).GetProperty("items").EnumerateArray());

        Assert.Equal((row, "alert", "vehicle", "People at the gate"), (item.GetProperty("id").GetString(), item.GetProperty("show").GetString(),
            item.GetProperty("label").GetString(), item.GetProperty("ruleName").GetString()));
        Assert.Equal(TimeSpan.FromMinutes(5), item.GetProperty("end").GetDateTimeOffset() - item.GetProperty("start").GetDateTimeOffset());
        Assert.Equal(["z-gate-drive"], item.GetProperty("zones").EnumerateArray().Select(zone => zone.GetString()));
    }

    [Fact]
    public async Task Groups_count_rows_per_rule_and_unreviewed_per_user()
    {
        await using ControlHostFixture host = await HostAsync();
        string first = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(2)));
        Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(3)));
        Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(4)), rule: "r-other");
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.PutAsync($"{Feed}/{first}/reviewed", null)).StatusCode);
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        static (string, int, int)[] Groups(JsonElement page) =>
            [.. page.GetProperty("groups").EnumerateArray().Select(group => (group.GetProperty("ruleId").GetString()!, group.GetProperty("count").GetInt32(), group.GetProperty("unreviewed").GetInt32())).OrderBy(group => group.Item1)];

        Assert.Equal([("r-gate", 3, 2), ("r-other", 1, 1)], Groups(await GetAsync(host.Client, "")));
        Assert.Equal([("r-gate", 2, 2), ("r-other", 1, 1)], Groups(await GetAsync(vic, "")));
        Assert.Equal(3, Ids(await GetAsync(host.Client, "?reviewed=unreviewed")).Length);
        Assert.Single(Ids(await GetAsync(host.Client, "?rule=r-other")));
        Assert.Equal(3, JsonDocument.Parse(await host.Client.GetStringAsync($"{Feed}/unreviewed-count")).RootElement.GetProperty("count").GetInt32());
        Assert.Equal(3, JsonDocument.Parse(await vic.GetStringAsync($"{Feed}/unreviewed-count")).RootElement.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task After_the_switch_a_rows_urgency_is_its_events_verdict_and_one_from_before_keeps_its_matchs()
    {
        // F5b: the critical lane reads the rules' kept verdict, not alert_matches.urgency. A row from before the switch has no verdict and keeps
        // the urgency its match was given; a row after it with no verdict is normal (no rule acted on its event).
        await using ControlHostFixture host = await HostAsync();
        string before = Alert(host, Seen(host, "gate", TimeSpan.FromMinutes(-10)), urgency: "critical", verdict: false);
        string matchOnly = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)), urgency: "critical", verdict: false);
        string ruled = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(2)), urgency: "critical");

        Assert.Equal([ruled, before], Ids(await GetAsync(host.Client, "?urgency=critical")));
        Assert.Equal([matchOnly], Ids(await GetAsync(host.Client, "?urgency=normal")));
        Assert.Equal(["critical", "critical", "normal"], (await GetAsync(host.Client, "")).GetProperty("items").EnumerateArray().Select(row => row.GetProperty("urgency").GetString()));
        Assert.Equal([ruled, before, matchOnly], Ids(await GetAsync(host.Client, "")));
    }

    [Fact]
    public async Task Critical_rows_come_first()
    {
        await using ControlHostFixture host = await HostAsync();
        string urgentOld = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)), urgency: "critical");
        string urgentNew = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(2)), urgency: "critical");
        string normalOld = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(3)));
        string normalNew = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(4)));

        // Paged two at a time, then one at a time: each row once, urgent first, then newest.
        List<string> seen = [];
        foreach (int limit in new[] { 1, 2 })
        {
            seen.Clear();
            string? next = null;
            do
            {
                JsonElement page = await GetAsync(host.Client, $"?limit={limit}" + (next is null ? "" : $"&before={next}"));
                seen.AddRange(Ids(page));
                next = page.TryGetProperty("next", out JsonElement more) ? more.GetString() : null;
            }
            while (next is not null);

            Assert.Equal([urgentNew, urgentOld, normalNew, normalOld], seen);
        }

        Assert.Equal([urgentNew, urgentOld], Ids(await GetAsync(host.Client, "?urgency=critical")));

        // A cached app of before a project decision still asks priority=urgent for one release.
        Assert.Equal([urgentNew, urgentOld], Ids(await GetAsync(host.Client, "?priority=urgent")));
        Assert.Equal([normalNew, normalOld], Ids(await GetAsync(host.Client, "?priority=normal")));
    }

    [Fact]
    public async Task Each_row_carries_its_cameras_effective_pre_roll_and_post_roll()
    {
        await using ControlHostFixture host = await HostAsync();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.True(settings.SaveGlobal(new SettingsLayer { PreRoll = TimeSpan.FromSeconds(7), PostRoll = TimeSpan.FromSeconds(12) }).IsSaved);
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { PreRoll = TimeSpan.FromSeconds(2), PostRoll = TimeSpan.FromSeconds(20) }).IsSaved);
        Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1), lasting: TimeSpan.FromSeconds(5)));
        Seen(host, "yard", TimeSpan.FromSeconds(2), lasting: TimeSpan.FromSeconds(5));

        static (string?, long, long) Rolls(JsonElement item) =>
            (item.GetProperty("cameraId").GetString(), item.GetProperty("preRollMs").GetInt64(), item.GetProperty("postRollMs").GetInt64());
        foreach (string show in new[] { "alerts", "detections", "all" })
        {
            JsonElement[] items = [.. (await GetAsync(host.Client, "?show=" + show)).GetProperty("items").EnumerateArray()];
            Assert.Contains(("gate", 2_000L, 20_000L), items.Select(Rolls));
            Assert.All(items.Select(Rolls), rolls => Assert.Equal(rolls.Item1 == "gate" ? (2_000L, 20_000L) : (7_000L, 12_000L), (rolls.Item2, rolls.Item3)));
            if (show != "alerts")
            {
                Assert.Contains(("yard", 7_000L, 12_000L), items.Select(Rolls));
            }
        }
    }

    [Fact]
    public async Task Detections_never_list_motion_or_system_events()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string person) = Seen(host, "gate", TimeSpan.FromSeconds(1), lasting: TimeSpan.FromSeconds(5));
        DateTimeOffset at = host.Time.GetUtcNow().AddSeconds(2);
        var motion = new BoxEvent(EventIds.New(at, Random), "onvif_profile_s", "motion", "gate", EventSeverity.Info, at, at.AddSeconds(3), "Motion", new Dictionary<string, string>());
        var offline = LogsHarness.Event(EventIds.New(at.AddSeconds(1), Random), at.AddSeconds(1), at.AddSeconds(4), camera: "gate");
        host.Events.Insert(motion);
        host.Events.Insert(offline);

        Assert.Equal([person], Ids(await GetAsync(host.Client, "?show=detections")));
        string[] all = Ids(await GetAsync(host.Client, "?show=all"));
        Assert.Contains(motion.Id, all);
        Assert.Contains(offline.Id, all);
        Assert.Equal([motion.Id], Ids(await GetAsync(host.Client, "?show=all&notLabel=person&notSource=system")));
    }

    [Fact]
    public async Task A_corrected_camera_clock_is_never_in_the_feed()
    {
        // Bullseye corrects the clock itself; the entry is for the camera's log, not an event of the feed.
        await using ControlHostFixture host = await HostAsync();
        DateTimeOffset at = host.Time.GetUtcNow().AddSeconds(1);
        var corrected = new BoxEvent(EventIds.New(at, Random), EventSources.System, SystemEventKinds.CameraClockRateCorrected, "gate", EventSeverity.Info, at, at,
            "Gate main stream: its clock runs at 0.50 times real time; Bullseye corrects the timestamps.", new Dictionary<string, string> { ["role"] = "main" });
        BoxEvent offline = LogsHarness.Event(EventIds.New(at.AddSeconds(1), Random), at.AddSeconds(1), at.AddSeconds(4), camera: "gate");
        host.Events.Insert(corrected);
        host.Events.Insert(offline);

        Assert.Equal([offline.Id], Ids(await GetAsync(host.Client, "?show=all")));
        Assert.NotNull(host.Events.Find(corrected.Id));

        // The log keeps it as it is; System, History asks without it unless its kind is chosen.
        static async Task<string[]> EventIdsAsync(HttpClient client, string query) =>
            [.. JsonDocument.Parse(await client.GetStringAsync("api/v1/events" + query)).RootElement.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
        Assert.Equal([offline.Id, corrected.Id], await EventIdsAsync(host.Client, "?source=system&camera=gate"));
        Assert.Equal([offline.Id], await EventIdsAsync(host.Client, "?source=system&notKind=camera_clock_rate_corrected"));
    }

    [Fact]
    public async Task An_event_row_names_its_object_so_a_read_folds_into_its_tracks_card()
    {
        // 1g D4: a track's event is its object's event_id; a module's read names the object in its data. The web folds by it.
        await using ControlHostFixture host = await HostAsync();
        (string person, string objectId) = Seen(host, "gate", TimeSpan.FromSeconds(1), lasting: TimeSpan.FromSeconds(5));
        DateTimeOffset at = host.Time.GetUtcNow().AddSeconds(2);
        var read = new BoxEvent(EventIds.New(at, Random), AnalysisSources.ServerAnalytics, "plate", "gate", EventSeverity.Info, at, at.AddSeconds(4), "Licence plates: seen",
            new Dictionary<string, string> { ["objectId"] = objectId });
        var motion = new BoxEvent(EventIds.New(at.AddSeconds(1), Random), "onvif_profile_s", "motion", "gate", EventSeverity.Info, at.AddSeconds(1), at.AddSeconds(3), "Motion", new Dictionary<string, string>());
        host.Events.Insert(read);
        host.Events.Insert(motion);

        static string? Text(JsonElement item, string name) =>
            item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        JsonElement[] items = [.. (await GetAsync(host.Client, "?show=all")).GetProperty("items").EnumerateArray()];
        Assert.Equal(new Dictionary<string, string?> { [motion.Id] = null, [read.Id] = objectId, [person] = objectId },
            items.ToDictionary(item => Text(item, "id")!, item => Text(item, "objectId")));

        // The track's card carries its object's label, so the module's read slot knows the track is one it reads.
        Assert.Equal(new Dictionary<string, string?> { [motion.Id] = null, [read.Id] = "person", [person] = "person" },
            items.ToDictionary(item => Text(item, "id")!, item => Text(item, "label")));
    }

    [Fact]
    public async Task A_retired_appearance_event_is_in_no_list_while_it_waits_for_retention()
    {
        await using ControlHostFixture host = await HostAsync();
        (string person, string objectId) = Seen(host, "gate", TimeSpan.FromSeconds(1), lasting: TimeSpan.FromSeconds(5));
        DateTimeOffset at = host.Time.GetUtcNow().AddSeconds(2);
        var old = new BoxEvent(EventIds.New(at, Random), AnalysisSources.ServerAnalytics, "appearance", "gate", EventSeverity.Info, at, at.AddSeconds(4), "Smart search: seen",
            new Dictionary<string, string> { ["objectId"] = objectId });
        host.Events.Insert(old);

        JsonElement[] items = [.. (await GetAsync(host.Client, "?show=all")).GetProperty("items").EnumerateArray()];

        Assert.Equal([person], items.Select(item => item.GetProperty("id").GetString()));
        Assert.NotNull(host.Events.Find(old.Id));
        Assert.DoesNotContain(host.Events.List(new EventQuery(null, null, null, null, null, null, 50)), e => e.Id == old.Id);
        Assert.DoesNotContain(host.Events.Kinds(), kind => kind.Kind == "appearance");
    }

    [Fact]
    public async Task All_events_leave_out_a_cameras_status_reports_and_page_without_them()
    {
        // A camera's status reports (its processor load) are in Logs, never in the feed. The box's own events stay.
        await using ControlHostFixture host = await HostAsync();
        DateTimeOffset at = host.Time.GetUtcNow();
        BoxEvent Camera(int second, string kind) =>
            new(EventIds.New(at.AddSeconds(second), Random), CameraEventSources.ProfileT, kind, "gate", EventSeverity.Info, at.AddSeconds(second), at.AddSeconds(second + 1), kind, new Dictionary<string, string>());
        BoxEvent cpuOld = Camera(1, "vendor.Monitoring/ProcessorUsage");
        BoxEvent motion = Camera(2, CameraEventKinds.Motion);
        (string person, _) = Seen(host, "gate", TimeSpan.FromSeconds(3), lasting: TimeSpan.FromSeconds(5));
        BoxEvent cpuNew = Camera(4, "vendor.Monitoring/ProcessorUsage");
        BoxEvent offline = LogsHarness.Event(EventIds.New(at.AddSeconds(5), Random), at.AddSeconds(5), at.AddSeconds(6), camera: "gate");
        host.Events.Insert(cpuOld);
        host.Events.Insert(motion);
        host.Events.Insert(cpuNew);
        host.Events.Insert(offline);

        Assert.Equal([offline.Id, person, motion.Id], Ids(await GetAsync(host.Client, "?show=all")));
        Assert.Equal([person, motion.Id], Ids(await GetAsync(host.Client, "?show=all&notSource=system")));

        // Two at a time: a status report takes no place in a page, and the last page says there is no more.
        JsonElement first = await GetAsync(host.Client, "?show=all&limit=2");
        Assert.Equal([offline.Id, person], Ids(first));
        JsonElement second = await GetAsync(host.Client, $"?show=all&limit=2&before={first.GetProperty("next").GetString()}");
        Assert.Equal([motion.Id], Ids(second));
        Assert.False(second.TryGetProperty("next", out JsonElement more) && more.ValueKind == JsonValueKind.String);
    }

    [Fact]
    public async Task Leave_out_street_on_two_cameras_keeps_everything_else()
    {
        await using ControlHostFixture host = await HostAsync();
        Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1), zones: ["z-gate-street"]));
        Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(2), zones: ["z-yard-street", "z-yard-lawn"]));
        string drive = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(3), zones: ["z-gate-drive"]));
        string lawn = Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(4), zones: ["z-yard-lawn"]));
        string anywhere = Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(5)));

        Assert.Equal([anywhere, lawn, drive], Ids(await GetAsync(host.Client, "?notZone=name:Street")));
        Assert.Equal(3, Ids(await GetAsync(host.Client, "?show=detections&notZone=name:street")).Length);
    }

    [Fact]
    public async Task A_zone_name_picks_that_zone_on_every_camera_and_a_camera_given_one_later_joins()
    {
        await using ControlHostFixture host = await HostAsync();
        MediaLinkTests.AddCamera(host, "porch");
        string gate = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1), zones: ["z-gate-street"]));
        string yard = Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(2), zones: ["z-yard-street"]));
        string porch = Alert(host, Seen(host, "porch", TimeSpan.FromSeconds(3), zones: ["z-porch-street"]));
        Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(4), zones: ["z-gate-drive"]));

        Assert.Equal([yard, gate], Ids(await GetAsync(host.Client, "?zone=name:Street")));

        Zones(host, "porch", ("z-porch-street", "STREET"));

        Assert.Equal([porch, yard, gate], Ids(await GetAsync(host.Client, "?zone=name:Street")));
        Assert.Equal([gate], Ids(await GetAsync(host.Client, "?zone=z-gate-street")));
    }

    [Fact]
    public async Task A_false_alarm_marks_reviewed_and_keeps_the_object_in_the_dataset()
    {
        await using ControlHostFixture host = await HostAsync();
        string row = Alert(host, Seen(host, "gate", TimeSpan.FromDays(-10), lasting: TimeSpan.FromSeconds(5)));
        WrongDetectionStore wrong = host.Services.GetRequiredService<WrongDetectionStore>();
        HttpClient lin = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.LiveOnly("lin", "gate").SignInAsync(host, lin);

        Assert.Equal(HttpStatusCode.Forbidden, (await lin.PostAsync($"{Feed}/{row}/false-alarm", null)).StatusCode);
        using HttpResponseMessage marked = await host.Client.PostAsync($"{Feed}/{row}/false-alarm", null);

        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        JsonElement answer = JsonDocument.Parse(await marked.Content.ReadAsStringAsync()).RootElement;
        Assert.True(answer.GetProperty("reviewed").GetBoolean());
        Assert.True(answer.GetProperty("recorded").GetBoolean());
        Assert.True((await GetAsync(host.Client, "")).GetProperty("items")[0].GetProperty("reviewed").GetBoolean());
        Assert.Equal(1, wrong.Size().Count);

        // The events purge takes the row and its object; the dataset keeps its copy.
        host.Events.Purge(host.Time.GetUtcNow().AddDays(-1), keepAtMost: 1000);
        Assert.Empty(Ids(await GetAsync(host.Client, "")));
        Assert.Equal(1, wrong.Size().Count);
    }

    [Fact]
    public async Task Undo_of_a_false_alarm_puts_the_row_back_and_takes_it_out_of_the_dataset()
    {
        await using ControlHostFixture host = await HostAsync();
        string row = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"{Feed}/{row}/false-alarm", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Feed}/{row}/false-alarm")).StatusCode);

        Assert.False((await GetAsync(host.Client, "")).GetProperty("items")[0].GetProperty("reviewed").GetBoolean());
        Assert.Equal(0, host.Services.GetRequiredService<WrongDetectionStore>().Size().Count);
    }

    [Fact]
    public async Task Why_names_the_rule_the_zone_and_why_it_did_not_push()
    {
        await using ControlHostFixture host = await HostAsync();
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/alert-rules", new
        {
            name = "Street watch",
            conditions = new { zones = new { include = new[] { new { name = "Street" } } }, labels = new { include = PersonOnly } },
        });
        string rule = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        string row = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1), zones: ["z-gate-street"]), rule: rule, zones: ["z-gate-street"]);

        JsonElement why = JsonDocument.Parse(await host.Client.GetStringAsync($"{Feed}/{row}/why")).RootElement;

        Assert.Equal(("Street watch", true), (why.GetProperty("ruleName").GetString(), why.GetProperty("ruleExists").GetBoolean()));
        Assert.Contains("Street", why.GetProperty("conditions").GetString(), StringComparison.Ordinal);
        JsonElement zone = Assert.Single(why.GetProperty("matched").GetProperty("zones").EnumerateArray());
        Assert.Equal(("z-gate-street", "Street"), (zone.GetProperty("id").GetString(), zone.GetProperty("name").GetString()));
        Assert.Equal(("not-sent", "push-off"), (why.GetProperty("push").GetProperty("state").GetString(), why.GetProperty("push").GetProperty("reasons")[0].GetString()));

        // The rule deleted: the row still says its name as it matched.
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/alert-rules/{rule}")).StatusCode);
        JsonElement gone = JsonDocument.Parse(await host.Client.GetStringAsync($"{Feed}/{row}/why")).RootElement;
        Assert.Equal(("Rule " + rule, false), (gone.GetProperty("ruleName").GetString(), gone.GetProperty("ruleExists").GetBoolean()));
        Assert.Equal("rule-deleted", gone.GetProperty("push").GetProperty("reasons")[0].GetString());
    }

    [Fact]
    public async Task A_camera_scoped_user_sees_and_marks_only_rows_of_their_cameras()
    {
        await using ControlHostFixture host = await HostAsync();
        string gate = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        string yard = Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(2)));
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        Assert.Equal([gate], Ids(await GetAsync(vic, "")));
        Assert.Equal(HttpStatusCode.NotFound, (await vic.PutAsync($"{Feed}/{yard}/reviewed", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync($"{Feed}/{yard}/why")).StatusCode);
        using HttpResponseMessage many = await vic.PostAsJsonAsync($"{Feed}/reviewed", new { ids = new[] { gate, yard } });

        Assert.Equal(1, JsonDocument.Parse(await many.Content.ReadAsStringAsync()).RootElement.GetProperty("marked").GetInt32());
        Assert.Equal(2, Ids(await GetAsync(host.Client, "?reviewed=unreviewed")).Length);
    }

    [Fact]
    public async Task Mark_all_marks_what_the_filter_keeps_before_the_time_given()
    {
        await using ControlHostFixture host = await HostAsync();
        Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        string yard = Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(2)));
        string later = Alert(host, Seen(host, "gate", TimeSpan.FromMinutes(5)));

        using HttpResponseMessage all = await host.Client.PostAsJsonAsync($"{Feed}/reviewed", new
        {
            before = host.Time.GetUtcNow().AddMinutes(1),
            filter = new { cameras = new { include = GateOnly } },
        });

        Assert.Equal(1, JsonDocument.Parse(await all.Content.ReadAsStringAsync()).RootElement.GetProperty("marked").GetInt32());
        Assert.Equal([later, yard], Ids(await GetAsync(host.Client, "?reviewed=unreviewed")));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync($"{Feed}/reviewed", new { })).StatusCode);
    }

    [Fact]
    public async Task Mark_all_through_a_saved_filter_marks_only_what_that_feed_shows()
    {
        await using ControlHostFixture host = await HostAsync();
        string gate = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        string yard = Alert(host, Seen(host, "yard", TimeSpan.FromSeconds(2)));
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/filters", new
        {
            name = "Gate",
            conditions = new { version = 1, all = new object[] { new { kind = "camera", include = GateOnly, leaveOut = Array.Empty<string>() } } },
        });
        string filter = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        using HttpResponseMessage all = await host.Client.PostAsJsonAsync($"{Feed}/reviewed?filter={filter}", new { before = host.Time.GetUtcNow().AddMinutes(1) });

        Assert.Equal(1, JsonDocument.Parse(await all.Content.ReadAsStringAsync()).RootElement.GetProperty("marked").GetInt32());
        Assert.Equal([yard], Ids(await GetAsync(host.Client, "?reviewed=unreviewed")));
        Assert.NotEqual(gate, yard);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsJsonAsync($"{Feed}/reviewed?filter=nothing", new { before = host.Time.GetUtcNow() })).StatusCode);
    }

    [Fact]
    public async Task The_intelligence_page_counts_the_dataset_and_only_an_admin_clears_it()
    {
        await using ControlHostFixture host = await HostAsync();
        string row = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync($"{Feed}/{row}/false-alarm", null)).StatusCode);
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        static async Task<int> CountAsync(HttpClient client) =>
            JsonDocument.Parse(await client.GetStringAsync("api/v1/intelligence")).RootElement.GetProperty("wrongDetections").GetProperty("count").GetInt32();

        Assert.Equal(1, await CountAsync(host.Client));
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.DeleteAsync("api/v1/intelligence/wrong-detections")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync("api/v1/intelligence/wrong-detections")).StatusCode);
        Assert.Equal(0, await CountAsync(host.Client));
    }

    [Fact]
    public async Task A_deleted_user_s_reviewed_marks_go_with_them_and_their_false_alarms_stay()
    {
        await using ControlHostFixture host = await HostAsync();
        string row = Alert(host, Seen(host, "gate", TimeSpan.FromSeconds(1)));
        HttpClient cora = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        string id = await ScopedUser.Custom("cora", Bullseye.Control.Domain.Access.Permissions.Live | Bullseye.Control.Domain.Access.Permissions.Playback, "gate").SignInAsync(host, cora);
        Assert.Equal(HttpStatusCode.OK, (await cora.PostAsync($"{Feed}/{row}/false-alarm", null)).StatusCode);
        Assert.Equal([row], host.Services.GetRequiredService<AlertMarkStore>().MarkedOf(id, [row]));

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/users/{id}")).StatusCode);

        Assert.Empty(host.Services.GetRequiredService<AlertMarkStore>().MarkedOf(id, [row]));
        Assert.Equal(1, host.Services.GetRequiredService<WrongDetectionStore>().Size().Count);
    }

    [Fact]
    public async Task A_refused_query_names_its_parameter()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage refused = await host.Client.GetAsync($"{Feed}?show=everything&limit=0&notZone=&urgency=loud");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        string[] paths = [.. JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()!)];
        Assert.Equal(["limit", "notZone", "show", "urgency"], paths.Distinct().Order());
    }

    [Fact]
    public async Task All_events_take_the_time_of_day_window_as_the_search_does()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "time.zone": "Europe/Berlin" }""")!);
        BoxEvent Motion(string start, string end) =>
            new(EventIds.New(DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture), Random), CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", EventSeverity.Info,
                DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.Parse(end, System.Globalization.CultureInfo.InvariantCulture), "motion", new Dictionary<string, string>());
        BoxEvent night = Motion("2026-10-06T01:00:00+02:00", "2026-10-06T01:00:05+02:00");
        BoxEvent day = Motion("2026-10-06T13:00:00+02:00", "2026-10-06T13:00:05+02:00");
        host.Events.Insert(night);
        host.Events.Insert(day);

        Assert.Equal([night.Id], Ids(await GetAsync(host.Client, "?show=all&timeOfDayFrom=20:00&timeOfDayTo=02:30")));
        using HttpResponseMessage refused = await host.Client.GetAsync(Feed + "?show=all&timeOfDayFrom=20:00");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
    }

    [Theory]
    [InlineData("alerts")]
    [InlineData("detections")]
    public async Task Alerts_and_detections_take_the_time_of_day_window(string show)
    {
        await using ControlHostFixture host = await HostAsync();
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "time.zone": "UTC" }""")!);
        DateTimeOffset now = host.Time.GetUtcNow();
        // One alert an hour for a day: the window of the hour an hour and a half ago holds one of them.
        for (int hour = 1; hour <= 24; hour++)
        {
            Alert(host, Seen(host, "gate", TimeSpan.FromHours(-hour), lasting: TimeSpan.FromSeconds(5)));
        }

        DateTimeOffset two = now.AddHours(-2);
        string from = two.AddMinutes(-10).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        string to = two.AddMinutes(10).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        string[] ids = Ids(await GetAsync(host.Client, $"?show={show}&timeOfDayFrom={from}&timeOfDayTo={to}"));

        Assert.Single(ids);
        Assert.Equal(24, Ids(await GetAsync(host.Client, $"?show={show}&limit=100")).Length);
    }

    [Fact]
    public async Task Each_feed_list_reads_only_the_windows_candidates_in_dotnet()
    {
        await using ControlHostFixture host = await HostAsync();
        // A person a minute for a day and a half: 2,160 detections, each an alert; 02:00 to 02:20 holds about 40 of them.
        for (int minute = 1; minute <= 2_160; minute++)
        {
            Alert(host, Seen(host, "gate", TimeSpan.FromMinutes(-minute), lasting: TimeSpan.FromSeconds(5)));
        }

        Assert.True(TimeOfDayWindow.TryParse("02:00", "02:20", out TimeOfDayWindow? window, out _));
        FeedStore feed = host.Services.GetRequiredService<FeedStore>();
        var query = new FeedQuery("ann", null, FeedFilter.Any.Resolve([]), FeedFilter.Any.Rules, null, false, null, null, null, 50)
        {
            TimeOfDay = new TimeOfDayClause(window!, TimeZoneInfo.Utc, host.Time.GetUtcNow()),
        };
        foreach (FeedShow show in new[] { FeedShow.Alerts, FeedShow.Detections, FeedShow.All })
        {
            (IReadOnlyList<FeedRow> rows, _) = feed.Page(show, query);

            Assert.NotEmpty(rows);
            Assert.All(rows, row => Assert.InRange(row.Start.Hour * 60 + row.Start.Minute, 120, 139));
            Assert.True(TimeOfDaySql.LastChecked <= 100, $"{show}: checked {TimeOfDaySql.LastChecked} of 2,160 rows in .NET");
        }
    }
}
