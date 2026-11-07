using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The feed and Search take a filter (F5a): <c>feed?filter=</c> and <c>search/events?filter=</c> answer with the filter's query form,
/// and what they answer is what the filter's in-memory form (<see cref="FilterEvents.Read"/>, the live reader) lets through on the same events,
/// for an admin and for a user who sees one camera.
/// </summary>
public sealed class FilterRouteParityTests
{
    private static readonly DateTimeOffset Base = new(2026, 10, 11, 6, 0, 0, TimeSpan.Zero);

    /// <summary>A person of at least 0.5 in the gate's zone, or anything that stayed 10 s in the yard's; and only from 06:00 to 22:00, Berlin.</summary>
    private static object Conditions() => new
    {
        version = 1,
        all = new object[]
        {
            new
            {
                kind = "any_of",
                groups = new object[]
                {
                    new object[]
                    {
                        new { kind = "label", include = new[] { "person" }, leaveOut = Array.Empty<string>(), minConfidence = 0.5 },
                        new { kind = "zone", include = new[] { new { id = "z-gate" } }, leaveOut = Array.Empty<object>() },
                    },
                    new object[] { new { kind = "dwell", zones = new[] { new { id = "z-yard" } }, seconds = 10 } },
                },
            },
            new { kind = "time", days = Enumerable.Repeat(new string('0', 6) + new string('1', 16) + new string('0', 2), 7).ToArray() },
        },
    };

    [Fact]
    public async Task The_feed_and_search_answer_what_the_filters_live_reader_lets_through()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        List<string> ids = Seed(host);
        string filter = await FiltersApiTests.MakeAsync(host.Client, "Parity", "public", Conditions());
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        Filter stored = host.Services.GetRequiredService<FilterStore>().Find(filter)!;
        EventStore events = host.Services.GetRequiredService<EventStore>();
        string[] Expected(FilterReader reader) =>
        [
            .. ids.Where(id =>
            {
                (FilterEvent e, FilterContext context) = FilterEvents.Read(events.Find(id)!, host.Services.GetRequiredService<ObjectStore>(),
                    host.Services.GetRequiredService<ZoneStore>(), host.Services.GetRequiredService<SettingsStore>());
                return stored.Passes(e, reader, context);
            }).OrderByDescending(id => id, StringComparer.Ordinal),
        ];

        string[] admin = Expected(FilterReader.Admin);
        string[] gateOnly = Expected(new FilterReader(["gate"], false, []));
        Assert.True(admin.Length is > 3 and < 30, $"the filter should keep some events and leave out others: {admin.Length} of {ids.Count}");
        Assert.True(gateOnly.Length < admin.Length && gateOnly.Length > 0);

        Assert.Equal(admin, await FeedAsync(host.Client, filter));
        Assert.Equal(admin, await SearchAsync(host.Client, filter));
        Assert.Equal(gateOnly, await FeedAsync(vic, filter));
        Assert.Equal(gateOnly, await SearchAsync(vic, filter));

        // The preview: "would have matched N times in the last 24 h", the newest first.
        DateTimeOffset since = host.Services.GetRequiredService<TimeProvider>().GetUtcNow() - TimeSpan.FromHours(24);
        string[] lastDay = [.. admin.Where(id => events.Find(id)!.StartUtc >= since)];
        JsonElement preview = await FiltersApiTests.JsonOf(await host.Client.GetAsync($"api/v1/filters/{filter}/preview"));
        Assert.True(lastDay.Length > 0 && lastDay.Length < admin.Length);
        Assert.Equal(lastDay.Length, preview.GetProperty("count").GetInt32());
        Assert.Equal(lastDay, preview.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("eventId").GetString()));
        // Each row is its event's whole clip window: its end, and its camera's effective pre-roll and post-roll (the event player's window).
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.All(preview.GetProperty("rows").EnumerateArray(), row =>
        {
            BoxEvent e = events.Find(row.GetProperty("eventId").GetString()!)!;
            var own = settings.Resolve(e.CameraId!).Settings;
            Assert.Equal(e.EndUtc, row.GetProperty("end").GetDateTimeOffset());
            Assert.Equal(((long)own.PreRoll.TotalMilliseconds, (long)own.PostRoll.TotalMilliseconds),
                (row.GetProperty("preRollMs").GetInt64(), row.GetProperty("postRollMs").GetInt64()));
        });
        Assert.Equal(
            gateOnly.Count(id => events.Find(id)!.StartUtc >= since),
            (await FiltersApiTests.JsonOf(await vic.GetAsync($"api/v1/filters/{filter}/preview"))).GetProperty("count").GetInt32());

        // The draft preview (E2's editor, before saving): the same answer for the same conditions, through each reader's scope.
        JsonElement draft = await FiltersApiTests.JsonOf(await host.Client.PostAsJsonAsync("api/v1/filters/preview", new { conditions = Conditions() }));
        Assert.Equal(preview.ToString(), draft.ToString());
        Assert.Equal(
            gateOnly.Count(id => events.Find(id)!.StartUtc >= since),
            (await FiltersApiTests.JsonOf(await vic.PostAsJsonAsync("api/v1/filters/preview", new { conditions = Conditions() }))).GetProperty("count").GetInt32());
        using HttpResponseMessage unreadable = await vic.PostAsJsonAsync("api/v1/filters/preview", new { conditions = new { version = 9, all = Array.Empty<object>() } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unreadable.StatusCode);
        Assert.Equal(["conditions"], FiltersApiTests.ErrorPaths(await FiltersApiTests.JsonOf(unreadable)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.NewBrowser(IPAddress.Parse("192.0.2.40")).PostAsJsonAsync("api/v1/filters/preview", new { conditions = Conditions() })).StatusCode);

        // A filter the reader may not use is not found.
        string mine = await FiltersApiTests.MakeAsync(host.Client, "Admin's own");
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync($"api/v1/feed?show=all&filter={mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await vic.GetAsync($"api/v1/search/events?filter={mine}")).StatusCode);
    }

    /// <summary>
    /// The listed difference: an event that holds two objects. The query form reads every object of the event; the live reader
    /// (<see cref="FilterEvents.Read"/>, F3's and F4's) reads its first only (<c>ObjectStore.FullByEvent</c>). Our detector writes one object
    /// per event, so live events never differ; this pins the difference so that a change to either side is seen.
    /// </summary>
    [Fact]
    public async Task An_event_with_two_objects_is_found_by_the_query_through_either_and_by_the_live_reader_through_its_first()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        DateTimeOffset start = Base.AddHours(40);
        string two = EventIds.Prefix(start) + "000000000000ffff";
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            Insert(connection, transaction, two, "gate", AnalysisSources.ServerAnalytics, "car", start, []);
            InsertObject(connection, transaction, two, "gate", "car", start, ["z-gate"], 0.9, "a");
            InsertObject(connection, transaction, two, "gate", "person", start, ["z-gate"], 0.8, "b");
            return 0;
        });
        object people = new
        {
            version = 1,
            all = new object[]
            {
                new { kind = "label", include = new[] { "person" }, leaveOut = Array.Empty<string>(), minConfidence = 0.5 },
                new { kind = "zone", include = new[] { new { id = "z-gate" } }, leaveOut = Array.Empty<object>() },
            },
        };
        string filter = await FiltersApiTests.MakeAsync(host.Client, "People at the gate", "public", people);

        (FilterEvent e, FilterContext context) = FilterEvents.Read(host.Services.GetRequiredService<EventStore>().Find(two)!, host.Services.GetRequiredService<ObjectStore>(),
            host.Services.GetRequiredService<ZoneStore>(), host.Services.GetRequiredService<SettingsStore>());

        Assert.False(host.Services.GetRequiredService<FilterStore>().Find(filter)!.Passes(e, FilterReader.Admin, context));
        Assert.Equal([two], await FeedAsync(host.Client, filter));
        Assert.Equal([two], await SearchAsync(host.Client, filter));
    }

    private static async Task<string[]> FeedAsync(HttpClient client, string filter)
    {
        var ids = new List<string>();
        string? before = null;
        do
        {
            JsonElement page = await FiltersApiTests.JsonOf(await client.GetAsync($"api/v1/feed?show=all&limit=7&filter={filter}{(before is null ? "" : $"&before={before}")}"));
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("eventId").GetString()!));
            before = page.TryGetProperty("next", out JsonElement next) ? next.GetString() : null;
        }
        while (before is not null);
        return [.. ids];
    }

    private static async Task<string[]> SearchAsync(HttpClient client, string filter)
    {
        var ids = new List<string>();
        string? before = null;
        do
        {
            JsonElement page = await FiltersApiTests.JsonOf(await client.GetAsync($"api/v1/search/events?limit=7&filter={filter}{(before is null ? "" : $"&before={before}")}"));
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("event").GetProperty("id").GetString()!));
            before = page.TryGetProperty("next", out JsonElement next) ? next.GetString() : null;
        }
        while (before is not null);
        return [.. ids];
    }

    /// <summary>
    /// 48 closed events on the gate and the yard, one an hour: our detector's people and cars with scores from 0.3 up, in the camera's zone or
    /// not, some with a visit of the zone that lasted 0 to 23 s; and the cameras' own motion.
    /// </summary>
    private static List<string> Seed(ControlHostFixture host)
    {
        var ids = new List<string>();
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            for (int i = 0; i < 48; i++)
            {
                DateTimeOffset start = Base.AddMinutes(61 * i);
                string id = EventIds.Prefix(start) + $"{i:x16}";
                string camera = i % 2 == 0 ? "gate" : "yard";
                string zone = camera == "gate" ? "z-gate" : "z-yard";
                bool motion = i % 6 == 5;
                string label = i % 3 == 1 ? "car" : "person";
                bool inZone = i % 4 != 3;
                var data = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!motion && inZone)
                {
                    EventFacts.AddVisit(data, zone, new ZoneVisitFact(start.ToUnixTimeMilliseconds() + 1000, i % 24 * 1000, true, 1));
                }

                Insert(connection, transaction, id, camera, motion ? "onvif_profile_t" : AnalysisSources.ServerAnalytics, motion ? "motion" : label, start, data);
                if (!motion)
                {
                    InsertObject(connection, transaction, id, camera, label, start, inZone ? [zone] : [], 0.3 + (i % 7 * 0.1));
                }

                ids.Add(id);
            }

            return 0;
        });
        return ids;
    }

    private static void Insert(SqliteConnection connection, SqliteTransaction transaction, string id, string camera, string source, string kind, DateTimeOffset start, Dictionary<string, string> data)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms)
            VALUES ($id, $source, $kind, $camera, 'info', $start, $end, 'fixture', $data, $start);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$source", source);
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", start.ToUnixTimeMilliseconds() + 30_000);
        command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(data));
        command.ExecuteNonQuery();
    }

    private static void InsertObject(SqliteConnection connection, SqliteTransaction transaction, string eventId, string camera, string label, DateTimeOffset start, string[] zones, double score, string suffix = "o")
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, zones_entered, max_score, event_id, ptz_away, updated_ms)
            VALUES ($id, $camera, $source, $label, $start, $end, $zones, $score, $event, 0, $start);
            """;
        command.Parameters.AddWithValue("$id", eventId + suffix);
        command.Parameters.AddWithValue("$camera", camera);
        command.Parameters.AddWithValue("$source", AnalysisSources.ServerAnalytics);
        command.Parameters.AddWithValue("$label", label);
        command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$end", start.ToUnixTimeMilliseconds() + 30_000);
        command.Parameters.AddWithValue("$zones", JsonSerializer.Serialize(zones));
        command.Parameters.AddWithValue("$score", score);
        command.Parameters.AddWithValue("$event", eventId);
        command.ExecuteNonQuery();
    }
}
