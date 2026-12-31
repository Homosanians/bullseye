using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Search asks a module's conditions in its own words, <c>text</c> and <c>list</c>, read as the filter's <c>text_match</c> and
/// <c>list_match</c>, only while a module that adds them is on; a result names the object it is about. Plates are synthetic
/// strings in a made-up format.
/// </summary>
public sealed class ModuleSearchTests
{
    private const string Search = "api/v1/search/events";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        await host.SignInAsync();
        return host;
    }

    /// <summary>A vehicle track, its read and the track's read event, as the module's ingest writes them; the event's id.</summary>
    private static string ReadEvent(ControlHostFixture host, string text, int minutesAgo, params string[] lists)
    {
        DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);
        string objectId = GlobalIds.New(start, Random);
        LogsHarness.PutObject(host.Services.GetRequiredService<LogDatabase>(), host.Services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, "gate", AnalysisSources.ServerAnalytics, DetectorLabels.Vehicle, null, start, start.AddSeconds(5), "event", 0.9, "t", null, null, start));
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        string readId = enrichments.NewId();
        string normal = EnrichmentText.Normalize(text);
        Assert.True(enrichments.Add(new Enrichment(readId, objectId, "plates", "plate", "recorded", "ocr", "v1", JsonSerializer.Serialize(new { text = normal }),
            0.9, EnrichmentText.Fold(normal), null, start.AddSeconds(1), start)));
        string eventId = EventIds.New(start, Random);
        host.Services.GetRequiredService<EventStore>().Insert(new BoxEvent(eventId, AnalysisSources.ServerAnalytics, "plate", "gate", EventSeverity.Info, start,
            start.AddSeconds(5), "Licence plates: read", new Dictionary<string, string>
            {
                [TextMatchCondition.DataKey] = normal,
                [TextMatchCondition.ReadKey] = readId,
                ["objectId"] = objectId,
                ["confidence"] = "0.9",
                [ListMatchCondition.DataKey] = JsonSerializer.Serialize(lists),
            }));
        return eventId;
    }

    [Fact]
    public async Task A_filter_by_name_finds_and_counts_no_read_that_is_another_vehicles()
    {
        await using ControlHostFixture host = await StartAsync();
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        IdentityStore vehicles = host.Services.GetRequiredService<IdentityStore>();
        string Vehicle(string name, string text)
        {
            Identity made = vehicles.Create("plates", "plate", name, "admin");
            Assert.NotNull(vehicles.AddMember("plates", made.Id, "plate_text", text, EnrichmentText.Fold(text)));
            return made.Id;
        }

        string contractor = Vehicle("Contractor", "QX7KZ9?"), van = Vehicle("Grey van", "QX7KZ93");
        string staff = lists.Create("plates", "Staff")!.Id;
        string read = ReadEvent(host, "QX7KZ93", 5, staff);
        BoxEvent held = host.Services.GetRequiredService<EventStore>().Find(read)!;
        host.Services.GetRequiredService<EventStore>().Update(held with
        {
            Data = new Dictionary<string, string>(held.Data)
            {
                [IdentityMatchCondition.DataKey] = van,
                [ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { [staff] = contractor }),
            },
        });

        foreach ((string who, int count) in new[] { (van, 1), (contractor, 0) })
        {
            using HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/filters",
                new { name = who, visibility = "private", conditions = new { version = 1, all = new object[] { new { kind = "identity_match", identities = new[] { who } } } } });
            Assert.Equal(HttpStatusCode.Created, made.StatusCode);
            string filter = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
            Assert.Equal(count, (await Found(host, $"filter={filter}")).Length);
            Assert.Equal(count, (await host.Client.GetFromJsonAsync<JsonElement>($"api/v1/filters/{filter}/preview")).GetProperty("count").GetInt32());
            Assert.Equal(count, (await host.Client.GetFromJsonAsync<JsonElement>($"api/v1/feed?show=all&filter={filter}")).GetProperty("items").GetArrayLength());
            JsonElement summary = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/filters/summary");
            Assert.Equal(count, Assert.Single(summary.EnumerateArray(), row => row.GetProperty("filterId").GetString() == filter).GetProperty("count").GetInt32());
        }
    }

    private static async Task<string[]> Found(ControlHostFixture host, string query)
    {
        JsonElement page = await host.Client.GetFromJsonAsync<JsonElement>($"{Search}?{query}");
        return [.. page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("event").GetProperty("id").GetString()!)];
    }

    [Fact]
    public async Task Text_finds_reads_by_wildcard_with_similar_characters_and_one_character_off()
    {
        await using ControlHostFixture host = await StartAsync();
        string asRead = ReadEvent(host, "QX7KZ93", 30);
        string similar = ReadEvent(host, "QX7K293", 20);
        string shorter = ReadEvent(host, "QX7KZ9", 10);
        string other = ReadEvent(host, "WW1234", 5);

        Assert.Equal([shorter, similar, asRead], await Found(host, "text=QX7KZ93"));
        Assert.Equal([similar, asRead], await Found(host, "text=" + Uri.EscapeDataString("qx7k?93")));
        Assert.Equal([other], await Found(host, "text=" + Uri.EscapeDataString("WW*")));
    }

    [Fact]
    public async Task List_finds_the_reads_on_any_of_the_lists_and_both_together_narrow()
    {
        await using ControlHostFixture host = await StartAsync();
        string banned = ReadEvent(host, "QX7KZ93", 30, "l-banned");
        string vip = ReadEvent(host, "WW1234", 20, "l-vip");
        ReadEvent(host, "QX7KZ94", 10);

        Assert.Equal([banned], await Found(host, "list=l-banned"));
        Assert.Equal([vip, banned], await Found(host, "list=l-banned&list=l-vip"));
        Assert.Equal([banned], await Found(host, "list=l-banned&list=l-vip&text=QX7KZ93"));
    }

    [Fact]
    public async Task Text_finds_a_part_of_a_plate_from_three_characters_with_look_alikes()
    {
        // Invented plates (a part of a plate finds something).
        await using ControlHostFixture host = await StartAsync();
        string middle = ReadEvent(host, "A123BC77", 30);
        string start = ReadEvent(host, "123XY7", 20);
        ReadEvent(host, "W9876", 10);

        Assert.Equal([start, middle], await Found(host, "text=123"));
        // Lower case, Cyrillic В and С, and B read as 8 are one text.
        Assert.Equal([middle], await Found(host, "text=" + Uri.EscapeDataString("3вс7")));
        Assert.Equal([middle], await Found(host, "text=38C"));
        // Two characters are not looked for as a part: only a plate of about that length would match.
        Assert.Empty(await Found(host, "text=12"));
    }

    [Fact]
    public async Task Text_from_four_characters_finds_reads_one_edit_off_a_part_and_a_saved_filter_does_not()
    {
        // Invented plates (reads miss a character or swap one for a look-alike).
        await using ControlHostFixture host = await StartAsync();
        string swapped = ReadEvent(host, "A7234BC77", 30);   // 7 read for 1
        string missing = ReadEvent(host, "A124BC77", 20);    // a character missing
        string held = ReadEvent(host, "K1234XY", 10);
        ReadEvent(host, "W9876", 5);

        // Near matches are asked for (near=true); Search keeps its time order: newest first.
        Assert.Equal([held], await Found(host, "text=1234"));
        Assert.Equal([held, missing, swapped], await Found(host, "text=1234&near=true"));
        // A saved filter's text_match is whole, as its alerts are: none of them is the plate 1234.
        Assert.False(new TextMatchCondition("1234").Passes(
            new FilterEvent("e", "gate", "server_analytics", "plate", DateTimeOffset.UnixEpoch, [], new Dictionary<string, string> { [TextMatchCondition.DataKey] = "A7234BC77" }),
            new FilterContext([], TimeZoneInfo.Utc)));
    }

    [Fact]
    public async Task A_result_names_the_object_it_is_about()
    {
        await using ControlHostFixture host = await StartAsync();
        ReadEvent(host, "QX7KZ93", 30);

        JsonElement page = await host.Client.GetFromJsonAsync<JsonElement>($"{Search}?text=QX7KZ93");
        string objectId = page.GetProperty("items")[0].GetProperty("details").GetProperty("objectId").GetString()!;

        Assert.Equal(objectId, host.Services.GetRequiredService<TextReadStore>().Page("plates", "plate", ["gate"], null, null, null, null, null, 1)[0].ObjectId);
    }

    [Theory]
    [InlineData("text=%2A", "text")]
    [InlineData("text=-%20-", "text")]
    [InlineData("text=" + "QX7KZ93QX7KZ93QX7KZ93QX7KZ93QX7KZ93", "text")]
    public async Task A_text_with_nothing_to_look_for_is_refused_at_its_field(string query, string field)
    {
        await using ControlHostFixture host = await StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync($"{Search}?{query}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task Text_and_list_are_refused_while_no_module_that_adds_them_is_on()
    {
        await using ControlHostFixture host = await StartAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = false });

        using HttpResponseMessage text = await host.Client.GetAsync($"{Search}?text=QX7KZ93");
        using HttpResponseMessage list = await host.Client.GetAsync($"{Search}?list=l-banned");

        // Module off is its own problem, naming a module that offers the condition, so the page says that and not that the plate is
        // wrong: plates for text; plates or faces for a list no module owns yet (both offer lists).
        foreach ((HttpResponseMessage response, string field, string[] modules) in new[] { (text, "text", new[] { "plates" }), (list, "list", new[] { "plates", "faces" }) })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            JsonElement problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("urn:bullseye:problem:module-off", problem.GetProperty("type").GetString());
            Assert.Contains(problem.GetProperty("module").GetString(), modules);
            Assert.Equal(field, problem.GetProperty("errors")[0].GetProperty("path").GetString());
        }
    }
}
