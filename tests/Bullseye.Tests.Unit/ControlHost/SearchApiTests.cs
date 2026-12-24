using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Media;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Search;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SearchApiTests
{
    private const string TimeOfDayWording = "Give both timeOfDayFrom and timeOfDayTo as HH:mm (00:00 to 23:59), and not the same time.";

    private static readonly string[] ViewerNames = ["admin", "viewer-all", "viewer-gate", "live-gate", "viewer-except-yard"];

    public static IEnumerable<object[]> Viewers => ViewerNames.Select(name => new object[] { name });

    private static ScopedUser? ViewerOf(string name) => name switch
    {
        "admin" => null,
        "viewer-all" => new ScopedUser("val", Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly), CameraScope.All, CameraScope.None),
        "viewer-gate" => ScopedUser.ViewOnly("vig", "gate"),
        "live-gate" => ScopedUser.LiveOnly("lig", "gate"),
        "viewer-except-yard" => new ScopedUser("vey", Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly), CameraScope.AllExcept("yard"), CameraScope.None),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static async Task<ControlHostFixture> HostAsync(string viewer, bool seed = true, Action<IServiceCollection>? services = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services);
        if (ViewerOf(viewer) is { } scoped)
        {
            await scoped.SignInAsync(host, host.Client);
        }
        else
        {
            await host.SignInAsync();
        }

        if (seed)
        {
            EventLogSeed.Fill(host.Events);
        }

        return host;
    }

    private static async Task<JsonElement> GetAsync(ControlHostFixture host, string path)
    {
        using HttpResponseMessage response = await host.Client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static string[] Ids(JsonElement page, bool hits = true) =>
        [.. page.GetProperty("items").EnumerateArray().Select(item => (hits ? item.GetProperty("event") : item).GetProperty("id").GetString()!)];

    /// <summary>Every id of a search, following <c>next</c>.</summary>
    private static async Task<List<string>> SearchAllAsync(ControlHostFixture host, string query, int limit)
    {
        List<string> ids = [];
        string? before = null;
        for (int guard = 0; guard < 5_000; guard++)
        {
            string path = $"api/v1/search/events?limit={limit}" + (query.Length > 0 ? "&" + query : string.Empty) + (before is null ? string.Empty : "&before=" + before);
            JsonElement page = await GetAsync(host, path);
            ids.AddRange(Ids(page));
            if (!page.TryGetProperty("next", out JsonElement next))
            {
                return ids;
            }

            before = next.GetString();
        }

        throw new InvalidOperationException("A search never ended.");
    }

    /// <summary>Every id of the event list, as the Logs screen reads it: by <c>next</c>, or by the last id of a full page.</summary>
    private static async Task<List<string>> ListAllAsync(ControlHostFixture host, int limit)
    {
        List<string> ids = [];
        string? before = null;
        for (int guard = 0; guard < 5_000; guard++)
        {
            JsonElement page = await GetAsync(host, $"api/v1/events?limit={limit}" + (before is null ? string.Empty : "&before=" + before));
            string[] items = Ids(page, hits: false);
            ids.AddRange(items);
            if (page.TryGetProperty("next", out JsonElement next))
            {
                before = next.GetString();
            }
            else if (items.Length == limit)
            {
                before = items[^1];
            }
            else
            {
                return ids;
            }
        }

        throw new InvalidOperationException("A list never ended.");
    }

    private static BoxEvent Raise(ControlHostFixture host, string source, string kind, string? camera, DateTimeOffset start, DateTimeOffset? end, Dictionary<string, string>? data = null)
    {
        var made = new BoxEvent(EventIds.Prefix(start) + Guid.NewGuid().ToString("N")[..16], source, kind, camera, EventSeverity.Info, start, end, "m", data ?? []);
        host.Events.Insert(made);
        return made;
    }

    [Theory]
    [MemberData(nameof(Viewers))]
    public async Task For_every_user_of_the_matrix_search_returns_exactly_the_detections_the_event_list_returns(string viewer)
    {
        await using ControlHostFixture host = await HostAsync(viewer);
        using var readings = new MeterReadings(host.Services.GetRequiredService<Meter>());

        List<string> listed = await DetectionsListedAsync(host, 500);
        List<string> found = await SearchAllAsync(host, string.Empty, 200);

        Assert.NotEmpty(listed);
        Assert.Equal(listed, found);
        Assert.Equal(0, readings.Sum("bullseye.search.events.guard_dropped"));
    }

    [Fact]
    public async Task The_guard_drops_nothing_for_any_viewer_of_the_matrix()
    {
        foreach (object[] viewer in Viewers)
        {
            await using ControlHostFixture host = await HostAsync((string)viewer[0]);
            using var readings = new MeterReadings(host.Services.GetRequiredService<Meter>());

            foreach (string query in new[] { string.Empty, "source=system", "camera=gate", "type=onvif_profile_m.person", "source=onvif_profile_t&source=system" })
            {
                await SearchAllAsync(host, query, 50);
            }

            Assert.Equal(0, readings.Sum("bullseye.search.events.guard_dropped"));
        }
    }

    [Fact]
    public async Task Each_result_carries_its_cameras_effective_pre_roll_and_post_roll()
    {
        await using ControlHostFixture host = await HostAsync("admin");
        var settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.True(settings.SaveGlobal(new SettingsLayer { PreRoll = TimeSpan.FromSeconds(7), PostRoll = TimeSpan.FromSeconds(12) }).IsSaved);
        MediaLinkTests.AddCamera(host, "gate");
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { PreRoll = TimeSpan.FromSeconds(2) }).IsSaved);

        JsonElement page = await GetAsync(host, "api/v1/search/events?limit=200");

        JsonElement[] items = [.. page.GetProperty("items").EnumerateArray()];
        static string? Camera(JsonElement item) => item.GetProperty("event").GetProperty("cameraId").GetString();
        static (long, long) Rolls(JsonElement item) => (item.GetProperty("preRollMs").GetInt64(), item.GetProperty("postRollMs").GetInt64());
        Assert.Contains(items, item => Camera(item) == "gate");
        Assert.Contains(items, item => Camera(item) is not null and not "gate");
        Assert.All(items.Where(item => Camera(item) == "gate"), item => Assert.Equal((2_000L, 12_000L), Rolls(item)));
        Assert.All(items.Where(item => Camera(item) is not null and not "gate"), item => Assert.Equal((7_000L, 12_000L), Rolls(item)));
    }

    [Fact]
    public async Task One_event_by_its_id_is_the_result_a_search_gives_with_its_cameras_rolls()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        var settings = host.Services.GetRequiredService<SettingsStore>();
        MediaLinkTests.AddCamera(host, "gate");
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { PreRoll = TimeSpan.FromSeconds(2), PostRoll = TimeSpan.FromSeconds(9) }).IsSaved);
        DateTimeOffset now = host.Time.GetUtcNow();
        BoxEvent person = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-1), now.AddMinutes(-59), new() { ["objectClass"] = "person" });

        JsonElement searched = (await GetAsync(host, "api/v1/search/events")).GetProperty("items")[0];
        JsonElement one = await GetAsync(host, $"api/v1/search/events/{person.Id}");

        Assert.Equal(searched.ToString(), one.ToString());
        Assert.Equal((2_000L, 9_000L), (one.GetProperty("preRollMs").GetInt64(), one.GetProperty("postRollMs").GetInt64()));
    }

    [Fact]
    public async Task One_event_no_longer_kept_and_one_the_user_may_not_see_are_both_404()
    {
        await using ControlHostFixture host = await HostAsync("viewer-gate", seed: false);
        DateTimeOffset now = host.Time.GetUtcNow();
        BoxEvent yard = Raise(host, "onvif_profile_m", "person", "yard", now.AddHours(-1), now.AddMinutes(-59));
        BoxEvent gate = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-1), now.AddMinutes(-59));

        foreach (string id in new[] { yard.Id, EventIds.Prefix(now) + "0000000000000000", new string('a', 65) })
        {
            using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/search/events/{id}");
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(gate.Id, (await GetAsync(host, $"api/v1/search/events/{gate.Id}")).GetProperty("event").GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_type_filter_matches_its_source_only()
    {
        await using ControlHostFixture host = await HostAsync("admin");

        JsonElement page = await GetAsync(host, "api/v1/search/events?limit=200&type=onvif_profile_m.person");

        JsonElement[] items = [.. page.GetProperty("items").EnumerateArray()];
        Assert.NotEmpty(items);
        Assert.All(items, item =>
        {
            Assert.Equal("onvif_profile_m", item.GetProperty("event").GetProperty("source").GetString());
            Assert.Equal("person", item.GetProperty("event").GetProperty("kind").GetString());
        });

        // Both sources have `person`: the other one is left out on purpose, and is found by its own pair.
        Assert.NotEmpty(await SearchAllAsync(host, "type=onvif_profile_t.person", 200));
    }

    [Fact]
    public async Task A_source_filter_matches_every_kind_of_that_source_and_no_other()
    {
        await using ControlHostFixture host = await HostAsync("admin");
        IReadOnlyList<BoxEvent> all = await AllEventsAsync(host);

        List<string> found = await SearchAllAsync(host, "source=onvif_profile_t", 200);

        Assert.Equal(all.Where(e => e.Source == "onvif_profile_t" && EventLogSeed.IsDetection(e)).Select(e => e.Id), found);
        Assert.Contains(found, id => all.Single(e => e.Id == id).Kind == EventLogSeed.VendorKind);
    }

    [Fact]
    public async Task Cameras_and_types_combine_as_and_and_types_and_sources_as_or()
    {
        await using ControlHostFixture host = await HostAsync("admin");
        IReadOnlyList<BoxEvent> all = await AllEventsAsync(host);

        List<string> cameraAndType = await SearchAllAsync(host, "camera=gate&type=onvif_profile_m.person&type=onvif_profile_t.motion", 200);
        List<string> typeOrSource = await SearchAllAsync(host, "source=onvif_profile_m&type=onvif_profile_t.motion", 200);

        Assert.Equal(all.Where(e => e.CameraId == "gate" && ((e.Source == "onvif_profile_m" && e.Kind == "person") || (e.Source == "onvif_profile_t" && e.Kind == "motion"))).Select(e => e.Id), cameraAndType);
        Assert.Equal(all.Where(e => e.Source == "onvif_profile_m" || (e.Source == "onvif_profile_t" && e.Kind == "motion")).Select(e => e.Id), typeOrSource);
    }

    [Fact]
    public async Task A_camera_outside_the_scope_named_in_the_query_answers_like_an_unknown_camera()
    {
        await using ControlHostFixture host = await HostAsync("viewer-gate");

        string outside = await host.Client.GetStringAsync("api/v1/search/events?camera=yard");
        string unknown = await host.Client.GetStringAsync("api/v1/search/events?camera=nosuchcamera");
        string both = await host.Client.GetStringAsync("api/v1/search/events?camera=yard&camera=nosuchcamera");

        Assert.Equal("{\"items\":[],\"total\":{\"count\":0,\"more\":false}}", outside);
        Assert.Equal(outside, unknown);
        Assert.Equal(outside, both);
    }

    [Fact]
    public async Task The_count_counts_only_rows_the_user_may_see()
    {
        await using ControlHostFixture host = await HostAsync("viewer-gate");
        IReadOnlyList<BoxEvent> all = await AllEventsAsync(host);
        int visible = all.Count(e => e.CameraId == "gate" && EventLogSeed.IsDetection(e));

        JsonElement first = await GetAsync(host, "api/v1/search/events?limit=5");
        JsonElement second = await GetAsync(host, $"api/v1/search/events?limit=5&before={first.GetProperty("next").GetString()}");

        Assert.Equal(visible, first.GetProperty("total").GetProperty("count").GetInt32());
        Assert.False(first.GetProperty("total").GetProperty("more").GetBoolean());
        Assert.False(second.TryGetProperty("total", out _));
    }

    [Fact]
    public async Task The_count_stops_at_a_thousand_and_says_there_are_more()
    {
        await using ControlHostFixture host = await HostAsync("admin");

        JsonElement first = await GetAsync(host, "api/v1/search/events?limit=5");

        Assert.Equal(1000, first.GetProperty("total").GetProperty("count").GetInt32());
        Assert.True(first.GetProperty("total").GetProperty("more").GetBoolean());
    }

    [Fact]
    public async Task Events_of_a_deleted_camera_are_found_exactly_when_the_event_list_shows_them()
    {
        await using ControlHostFixture host = await HostAsync("viewer-except-yard", seed: false);
        EventLogSeed.Fill(host.Events, count: 300);
        BoxEvent gone = Raise(host, "onvif_profile_m", "person", "deleted-camera", EventLogSeed.Now.AddHours(-1), EventLogSeed.Now.AddHours(-1).AddSeconds(5));

        List<string> listed = await DetectionsListedAsync(host, 500);
        List<string> found = await SearchAllAsync(host, string.Empty, 50);

        Assert.Contains(gone.Id, listed);
        Assert.Equal(listed, found);
        Assert.Contains(gone.Id, await SearchAllAsync(host, "camera=deleted-camera", 50));
    }

    [Theory]
    [MemberData(nameof(EventLogSeed.ShapeNames), MemberType = typeof(EventLogSeed))]
    public async Task Paging_through_every_shape_returns_each_visible_row_once(string shapeName)
    {
        EventLogSeed.Shape shape = EventLogSeed.ShapeOf(shapeName);
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        IReadOnlyList<BoxEvent> seeded = EventLogSeed.Fill(host.Events);
        // Search finds detections only: the server's own events of a shape (a whole `source=system`) are dropped.
        string[] expected = [.. seeded.Where(e => shape.Matches(e) && EventLogSeed.IsDetection(e)).Select(e => e.Id)];

        List<string> pages = await SearchAllAsync(host, shape.Query, 7);
        List<string> full = await SearchAllAsync(host, shape.Query, 200);

        Assert.Equal(pages.Count, pages.Distinct().Count());
        Assert.Equal(expected, pages);
        Assert.Equal(expected, full);
    }

    [Fact]
    public async Task A_search_never_finds_a_camera_status_report_even_when_it_is_asked_for()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        DateTimeOffset at = host.Time.GetUtcNow().AddHours(-1);
        BoxEvent motion = Raise(host, CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", at, at.AddSeconds(5));
        Raise(host, CameraEventSources.ProfileT, "vendor.Monitoring/OperatingTime/LastReboot", "gate", at.AddMinutes(1), at.AddMinutes(1).AddSeconds(1));
        BoxEvent person = Raise(host, CameraEventSources.ProfileM, "person", "gate", at.AddMinutes(2), at.AddMinutes(2).AddSeconds(5));

        // The default is the camera's alarms and analytics.
        Assert.Equal([person.Id, motion.Id], await SearchAllAsync(host, string.Empty, 50));
        // An old address that names a status report drops it: alone, it is the default; with others, they are searched.
        Assert.Equal([person.Id, motion.Id], await SearchAllAsync(host, "type=onvif_profile_t.vendor.Monitoring/OperatingTime/LastReboot", 50));
        Assert.Equal([motion.Id], await SearchAllAsync(host, "type=onvif_profile_t.vendor.Monitoring/OperatingTime/LastReboot&type=onvif_profile_t.motion", 50));
        // A whole source is its alarms.
        Assert.Equal([motion.Id], await SearchAllAsync(host, "source=onvif_profile_t", 50));
    }

    [Fact]
    public async Task A_source_that_holds_only_status_reports_finds_nothing()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        DateTimeOffset at = host.Time.GetUtcNow().AddHours(-1);
        Raise(host, CameraEventSources.ProfileT, "vendor.Monitoring/ProcessorUsage", "gate", at, at.AddSeconds(1));
        Raise(host, CameraEventSources.ProfileT, "vendor.Monitoring/OperatingTime/LastReboot", "gate", at.AddMinutes(1), null);
        Raise(host, CameraEventSources.ProfileM, "person", "gate", at.AddMinutes(2), at.AddMinutes(2).AddSeconds(5));

        Assert.Empty(await SearchAllAsync(host, "source=onvif_profile_t", 50));
    }

    [Theory]
    [InlineData("viewer-gate")]
    [InlineData("admin")]
    public async Task The_server_own_events_are_never_found_by_anyone_even_when_an_address_names_them(string who)
    {
        await using ControlHostFixture host = await HostAsync(who, seed: false);
        DateTimeOffset at = host.Time.GetUtcNow().AddHours(-1);
        Raise(host, EventSources.System, SystemEventKinds.RecorderUnreachable, null, at, null);
        Raise(host, EventSources.System, SystemEventKinds.StorageProblem, null, at.AddMinutes(1), null);
        Raise(host, EventSources.System, SystemEventKinds.CameraOffline, "gate", at.AddMinutes(2), null);
        BoxEvent person = Raise(host, CameraEventSources.ProfileM, "person", "gate", at.AddMinutes(3), at.AddMinutes(3).AddSeconds(5));

        Assert.Equal([person.Id], await SearchAllAsync(host, string.Empty, 50));
        Assert.Equal([person.Id], await SearchAllAsync(host, "camera=gate", 50));
        // An old address that names them drops them, whole source or one kind: what is left is searched.
        Assert.Equal([person.Id], await SearchAllAsync(host, "source=system", 50));
        Assert.Equal([person.Id], await SearchAllAsync(host, "type=system.recorder_unreachable", 50));
        Assert.Equal([person.Id], await SearchAllAsync(host, "source=system&type=onvif_profile_m.person", 50));
        Assert.Empty(await SearchAllAsync(host, "source=system&type=onvif_profile_t.motion", 50));
    }

    [Fact]
    public async Task A_log_of_server_events_only_finds_nothing()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        DateTimeOffset at = host.Time.GetUtcNow().AddHours(-1);
        Raise(host, EventSources.System, SystemEventKinds.StorageProblem, null, at, null);

        JsonElement page = await GetAsync(host, "api/v1/search/events");

        Assert.Empty(Ids(page));
        Assert.Equal(0, page.GetProperty("total").GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task A_hit_that_ended_before_the_footage_is_expired_one_inside_it_is_available_and_an_open_one_never_is_expired()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        DateTimeOffset now = host.Time.GetUtcNow();
        long oldest = now.AddHours(-2).ToUnixTimeMilliseconds();
        host.Media.Extent = _ => new ExtentReply
        {
            Streams =
            {
                new StreamExtent { Role = StreamRole.Sub, Range = new TimeRange { StartUnixMs = oldest, EndUnixMs = now.ToUnixTimeMilliseconds() } },
                new StreamExtent { Role = StreamRole.Main, Range = new TimeRange { StartUnixMs = oldest + 3_600_000, EndUnixMs = now.ToUnixTimeMilliseconds() } },
            },
        };
        BoxEvent old = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-5), now.AddHours(-3));
        BoxEvent inside = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-1), now.AddMinutes(-59));
        BoxEvent crossing = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-3), now.AddHours(-1));
        BoxEvent open = Raise(host, "onvif_profile_t", "motion", "gate", now.AddHours(-6), null);

        JsonElement page = await GetAsync(host, "api/v1/search/events");

        Dictionary<string, string> footage = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("event").GetProperty("id").GetString()!, item => item.GetProperty("footage").GetString()!);
        Assert.Equal("expired", footage[old.Id]);
        Assert.Equal("available", footage[inside.Id]);
        Assert.Equal("available", footage[crossing.Id]);
        Assert.Equal("available", footage[open.Id]);

        // A camera without any footage: what ended is expired, what has not ended is not.
        host.Time.Advance(TimeSpan.FromMinutes(1));
        host.Media.Extent = _ => new ExtentReply();
        JsonElement none = await GetAsync(host, "api/v1/search/events");
        Dictionary<string, string> without = none.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("event").GetProperty("id").GetString()!, item => item.GetProperty("footage").GetString()!);
        Assert.Equal("expired", without[inside.Id]);
        Assert.Equal("available", without[open.Id]);
    }

    [Fact]
    public async Task A_user_without_playback_on_the_camera_gets_not_allowed_for_its_events()
    {
        await using ControlHostFixture host = await HostAsync("live-gate", seed: false);
        DateTimeOffset now = host.Time.GetUtcNow();
        Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-1), now.AddMinutes(-59));
        bool asked = false;
        host.Media.Extent = _ =>
        {
            asked = true;
            return new ExtentReply();
        };

        JsonElement page = await GetAsync(host, "api/v1/search/events");

        Assert.Equal("not-allowed", page.GetProperty("items")[0].GetProperty("footage").GetString());
        Assert.False(asked);
    }

    [Fact]
    public async Task Search_answers_while_the_media_core_is_away()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        DateTimeOffset now = host.Time.GetUtcNow();
        BoxEvent one = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-1), now.AddMinutes(-59));
        host.Media.Down = true;

        JsonElement page = await GetAsync(host, "api/v1/search/events");

        Assert.Equal([one.Id], Ids(page));
        Assert.Equal("unknown", page.GetProperty("items")[0].GetProperty("footage").GetString());

        // Kept for 5 s only: when the core is back, the next search after that knows.
        host.Media.Down = false;
        host.Time.Advance(TimeSpan.FromSeconds(6));
        host.Media.Extent = _ => new ExtentReply();
        Assert.Equal("expired", (await GetAsync(host, "api/v1/search/events")).GetProperty("items")[0].GetProperty("footage").GetString());
    }

    [Fact]
    public async Task Details_come_from_the_documented_data_keys_and_a_confidence_out_of_range_is_left_out()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        DateTimeOffset now = host.Time.GetUtcNow();
        BoxEvent good = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-2), now.AddHours(-2).AddSeconds(5), new() { ["rule"] = "Fence", ["objectClass"] = "person", ["confidence"] = "0.75", ["timeSource"] = "camera" });
        BoxEvent bad = Raise(host, "onvif_profile_m", "person", "gate", now.AddHours(-1), now.AddHours(-1).AddSeconds(5), new() { ["confidence"] = "1.5", ["timeSource"] = "guess" });
        BoxEvent none = Raise(host, "onvif_profile_t", "motion", "gate", now.AddMinutes(-30), now.AddMinutes(-29), new() { ["confidence"] = "high" });

        JsonElement page = await GetAsync(host, "api/v1/search/events");

        Dictionary<string, JsonElement> details = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("event").GetProperty("id").GetString()!, item => item.GetProperty("details"));
        Assert.Equal(["rule", "objectClass", "confidence", "timeSource"], details[good.Id].EnumerateObject().Select(p => p.Name));
        Assert.Equal(("Fence", "person", 0.75, "camera"), (details[good.Id].GetProperty("rule").GetString(), details[good.Id].GetProperty("objectClass").GetString(), details[good.Id].GetProperty("confidence").GetDouble(), details[good.Id].GetProperty("timeSource").GetString()));
        Assert.All(new[] { bad.Id, none.Id }, id =>
        {
            Assert.Equal(JsonValueKind.Null, details[id].GetProperty("confidence").ValueKind);
            Assert.Equal(JsonValueKind.Null, details[id].GetProperty("timeSource").ValueKind);
            Assert.Equal(JsonValueKind.Null, details[id].GetProperty("rule").ValueKind);
        });
    }

    [Theory]
    [InlineData("camera=Gate", "camera", "Must be a camera id.")]
    [InlineData("camera=a%20b", "camera", "Must be a camera id.")]
    [InlineData("type=person", "type", "Must be a source and a kind, such as onvif_profile_m.person.")]
    [InlineData("type=.person", "type", "Must be a source and a kind, such as onvif_profile_m.person.")]
    [InlineData("type=onvif_profile_m.", "type", "Must be a source and a kind, such as onvif_profile_m.person.")]
    [InlineData("from=yesterday", "from", "from must be a time such as 2026-10-13T08:00:00Z.")]
    [InlineData("to=soon", "to", "to must be a time such as 2026-10-13T08:00:00Z.")]
    [InlineData("limit=0", "limit", "Must be a whole number from 1 to 200.")]
    [InlineData("limit=201", "limit", "Must be a whole number from 1 to 200.")]
    [InlineData("limit=many", "limit", "Must be a whole number from 1 to 200.")]
    [InlineData("limit=-1", "limit", "Must be a whole number from 1 to 200.")]
    [InlineData("from=2026-10-13T08:00:00Z&to=2026-10-13T07:00:00Z", "to", "Must be after from.")]
    [InlineData("from=2026-10-13T08:00:00Z&to=2026-10-13T08:00:00Z", "to", "Must be after from.")]
    [InlineData("timeOfDayFrom=20:00", "timeOfDayTo", TimeOfDayWording)]
    [InlineData("timeOfDayTo=02:30", "timeOfDayFrom", TimeOfDayWording)]
    [InlineData("timeOfDayFrom=8pm&timeOfDayTo=02:30", "timeOfDayFrom", TimeOfDayWording)]
    [InlineData("timeOfDayFrom=20:00&timeOfDayTo=20:00", "timeOfDayTo", TimeOfDayWording)]
    public async Task Bad_parameters_are_422_with_the_contract_wording(string query, string field, string message)
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);

        await AssertInvalidAsync(host, query, field, message);
    }

    [Fact]
    public async Task More_cameras_or_types_than_the_limit_are_422()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);

        await AssertInvalidAsync(host, string.Join('&', Enumerable.Range(0, 65).Select(i => $"camera=cam-{i}")), "camera", "At most 64 cameras.");
        await AssertInvalidAsync(host, string.Join('&', Enumerable.Range(0, 65).Select(i => $"type=onvif_profile_m.k{i}")), "type", "At most 64 types.");
        await AssertInvalidAsync(host, string.Join('&', Enumerable.Range(0, 65).Select(i => $"source=s{i}")), "source", "At most 64 sources.");
        await AssertInvalidAsync(host, "before=" + new string('a', 65), "before", "Must be an event id.");
        using HttpResponseMessage fine = await host.Client.GetAsync("api/v1/search/events?" + string.Join('&', Enumerable.Range(0, 64).Select(i => $"camera=cam-{i}")));
        Assert.Equal(HttpStatusCode.OK, fine.StatusCode);
    }

    [Fact]
    public async Task A_request_without_a_session_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/search/events");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_answer_carries_server_timing()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/search/events");

        Assert.True(response.Headers.TryGetValues("Server-Timing", out IEnumerable<string>? values));
        Assert.Matches(@"^search;dur=\d+(\.\d)?$", Assert.Single(values));
    }

    [Fact]
    public async Task No_log_line_holds_a_filter_value()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        Raise(host, "onvif_profile_m", "person", "front-gate", host.Time.GetUtcNow().AddHours(-1), host.Time.GetUtcNow().AddMinutes(-59));

        await GetAsync(host, "api/v1/search/events?camera=front-gate&type=onvif_profile_m.person");
        await GetAsync(host, "api/v1/search/events?source=onvif_profile_m&from=2026-10-12T00:00:00Z");

        // What the box writes: the production rules keep Microsoft's own categories at Warning and above, and its "Request starting"
        // line (which holds the query string) is Information, so it is not written there. The fixture captures every line; this keeps what production would.
        string text = string.Join('\n', host.Logs.Lines
            .Where(line => !line.Category.StartsWith("Microsoft", StringComparison.Ordinal) || line.Level >= Microsoft.Extensions.Logging.LogLevel.Warning)
            .Select(line => line.ToString()));
        Assert.NotEmpty(host.Logs.Lines);
        Assert.DoesNotContain("front-gate", text, StringComparison.Ordinal);
        Assert.DoesNotContain("person", text, StringComparison.Ordinal);
        Assert.DoesNotContain("onvif_profile_m", text, StringComparison.Ordinal);
    }

    private static async Task AssertInvalidAsync(ControlHostFixture host, string query, string field, string message)
    {
        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/search/events?" + query);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("urn:bullseye:problem:validation", problem.GetProperty("type").GetString());
        Assert.Contains(problem.GetProperty("errors").EnumerateArray(), error => error.GetProperty("path").GetString() == field && error.GetProperty("message").GetString() == message);
    }

    /// <summary>Everything in the log, newest first, read as an admin would through the store (the seeded mix plus anything raised).</summary>
    /// <summary>The ids of the event list (what Logs shows the user) that are detections, the only rows a search finds.</summary>
    private static async Task<List<string>> DetectionsListedAsync(ControlHostFixture host, int limit)
    {
        Dictionary<string, BoxEvent> byId = (await AllEventsAsync(host)).ToDictionary(e => e.Id, StringComparer.Ordinal);
        return [.. (await ListAllAsync(host, limit)).Where(id => EventLogSeed.IsDetection(byId[id]))];
    }

    private static Task<IReadOnlyList<BoxEvent>> AllEventsAsync(ControlHostFixture host) =>
        Task.FromResult(host.Events.List(new Bullseye.Control.Host.Store.EventQuery(null, null, null, null, null, null, 10_000)));

    private static void SetZone(ControlHostFixture host, string zone) =>
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>($$"""{ "time.zone": "{{zone}}" }""")!);

    private static DateTimeOffset Wall(string local) => DateTimeOffset.Parse(local, System.Globalization.CultureInfo.InvariantCulture);

    private static BoxEvent Person(ControlHostFixture host, string start, string end) =>
        Raise(host, CameraEventSources.ProfileM, "person", "gate", Wall(start), Wall(end));

    [Fact]
    public async Task Every_day_from_20_to_02_30_finds_what_overlaps_the_window_across_midnight_on_the_boxs_wall_clock()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        SetZone(host, "Europe/Berlin");
        BoxEvent evening = Person(host, "2026-10-05T21:00:00+02:00", "2026-10-05T21:00:10+02:00");
        BoxEvent smallHours = Person(host, "2026-10-06T02:10:00+02:00", "2026-10-06T02:11:00+02:00");
        BoxEvent afternoon = Person(host, "2026-10-06T14:00:00+02:00", "2026-10-06T14:01:00+02:00");
        // Started before the window opened and still going in it.
        BoxEvent intoIt = Person(host, "2026-10-06T19:55:00+02:00", "2026-10-06T20:05:00+02:00");
        BoxEvent morning = Person(host, "2026-10-07T02:31:00+02:00", "2026-10-07T02:40:00+02:00");

        const string Window = "timeOfDayFrom=20:00&timeOfDayTo=02:30";
        Assert.Equal([intoIt.Id, smallHours.Id, evening.Id], await SearchAllAsync(host, Window, 50));
        // Paged one at a time: the same rows, each once.
        Assert.Equal([intoIt.Id, smallHours.Id, evening.Id], await SearchAllAsync(host, Window, 1));
        JsonElement first = await GetAsync(host, "api/v1/search/events?" + Window);
        Assert.Equal(3, first.GetProperty("total").GetProperty("count").GetInt32());
        Assert.Equal(5, (await SearchAllAsync(host, string.Empty, 50)).Count);
        _ = afternoon;
        _ = morning;
    }

    [Fact]
    public async Task A_window_combined_with_a_day_range_keeps_both()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        SetZone(host, "Europe/Berlin");
        BoxEvent fifth = Person(host, "2026-10-05T22:00:00+02:00", "2026-10-05T22:00:05+02:00");
        BoxEvent sixth = Person(host, "2026-10-06T22:00:00+02:00", "2026-10-06T22:00:05+02:00");
        Person(host, "2026-10-06T12:00:00+02:00", "2026-10-06T12:00:05+02:00");
        Person(host, "2026-10-08T22:00:00+02:00", "2026-10-08T22:00:05+02:00");

        // The 5th and the 6th, whole days in Berlin.
        string range = "from=2026-10-04T22:00:00Z&to=2026-10-06T22:00:00Z";
        Assert.Equal([sixth.Id, fifth.Id], await SearchAllAsync(host, range + "&timeOfDayFrom=20:00&timeOfDayTo=02:30", 50));
    }

    [Fact]
    public async Task On_the_day_the_clocks_go_forward_the_window_is_read_on_the_wall_clock()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        SetZone(host, "Europe/Berlin");
        // 29 March 2026: 02:00 becomes 03:00. 01:00 to 04:00 is two hours of real time that day.
        BoxEvent inside = Person(host, "2026-03-29T03:30:00+02:00", "2026-03-29T03:31:00+02:00");
        Person(host, "2026-03-29T04:10:00+02:00", "2026-03-29T04:11:00+02:00");
        BoxEvent dayBefore = Person(host, "2026-03-28T03:30:00+01:00", "2026-03-28T03:31:00+01:00");

        Assert.Equal([inside.Id, dayBefore.Id], await SearchAllAsync(host, "timeOfDayFrom=01:00&timeOfDayTo=04:00", 50));
    }

    [Fact]
    public async Task An_event_still_going_is_found_by_a_window_it_reached()
    {
        await using ControlHostFixture host = await HostAsync("admin", seed: false);
        SetZone(host, "UTC");
        DateTimeOffset now = host.Time.GetUtcNow();
        // In UTC: an open event that started an hour ago is in a window round its start, and in none that ended before it.
        BoxEvent open = Raise(host, CameraEventSources.ProfileM, "person", "gate", now.AddHours(-1), null);
        string from = now.AddHours(-1).AddMinutes(-5).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        string to = now.AddHours(-1).AddMinutes(5).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal([open.Id], await SearchAllAsync(host, string.Empty, 50));
        Assert.Equal([open.Id], await SearchAllAsync(host, $"timeOfDayFrom={from}&timeOfDayTo={to}", 50));
        string before = now.AddHours(-3).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        string beforeEnd = now.AddHours(-2).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Empty(await SearchAllAsync(host, $"timeOfDayFrom={before}&timeOfDayTo={beforeEnd}", 50));
    }

    /// <summary>
    /// The detector's event does not name its object in its data, so the search names the one whose best frame is kept: it stands in for
    /// footage that is not there. None is named for an object with no picture, nor to a viewer who may not see recordings.
    /// </summary>
    [Theory]
    [InlineData("admin", true)]
    [InlineData("viewer-gate", true)]
    [InlineData("live-gate", false)]
    public async Task A_detection_names_the_object_whose_picture_is_kept(string viewer, bool named)
    {
        await using ControlHostFixture host = await HostAsync(viewer, seed: false);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(-10);
        var objects = host.Services.GetRequiredService<ObjectStore>();
        string Detection(int second, string? picture)
        {
            DateTimeOffset at = start.AddSeconds(second);
            string eventId = EventIds.New(at, RandomNumberGenerator.Create());
            host.Events.Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, DetectorLabels.Person, "gate", EventSeverity.Info, at, at.AddSeconds(5),
                "Detector: person", new Dictionary<string, string>()));
            string objectId = GlobalIds.New(at, RandomNumberGenerator.Create());
            Assert.NotNull(objects.UpsertDetector(new ObjectRow(objectId, "gate", AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, at, at.AddSeconds(5),
                ObjectStore.EndedByEvent, 0.9, "t" + second, eventId, null, at, BestFrameAt: picture is null ? null : at, BestFrameRef: picture)));
            return objectId;
        }

        string kept = Detection(0, "gate/kept.jpg");
        Detection(30, null);

        JsonElement[] items = [.. (await GetAsync(host, "api/v1/search/events")).GetProperty("items").EnumerateArray()];

        Assert.Equal(2, items.Length);
        Assert.False(items[0].GetProperty("details").TryGetProperty("keptPictureOf", out _));
        Assert.Equal(named, items[1].GetProperty("details").TryGetProperty("keptPictureOf", out JsonElement of));
        if (named)
        {
            Assert.Equal(kept, of.GetString());
        }
    }
}
