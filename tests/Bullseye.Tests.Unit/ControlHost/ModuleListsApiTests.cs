using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The plates module's lists, known vehicles and reads, served by the core's lists API from the module's manifest, on a real
/// host. Plates are synthetic strings in a made-up format; crops are placeholder bytes.
/// </summary>
public sealed class ModuleListsApiTests
{
    private const string Lists = "api/v1/plates/lists";
    private const string Vehicles = "api/v1/plates/vehicles";
    private const string Reads = "api/v1/plates/reads";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();
    private static readonly string[] TwoTexts = ["QX7KZ93", "QX7KZ94"];
    private static readonly string[] OneText = ["WW1234"];

    private static async Task<ControlHostFixture> StartAsync(Action<IServiceCollection>? services = null)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services);
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        await host.SignInAsync();
        return host;
    }

    /// <summary>A vehicle track on a camera and its plate read, with its crop (and context picture) on the disk.</summary>
    private static string Read(ControlHostFixture host, string camera, string text, double confidence, int minutesAgo, bool context = true, bool low = false,
        string? format = null, string? country = null, string? script = null, string? windows = null)
    {
        DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);
        var objects = host.Services.GetRequiredService<ObjectStore>();
        string objectId = GlobalIds.New(start, Random);
        LogsHarness.PutObject(host.Services.GetRequiredService<LogDatabase>(), objects,
            new ObjectRow(objectId, camera, AnalysisSources.ServerAnalytics, DetectorLabels.Vehicle, null, start, start.AddSeconds(5), "event", 0.9, "t", null, null, start));
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        string id = enrichments.NewId();
        string crop = host.Services.GetRequiredService<EnrichmentCropStore>().Write("plates", camera, start, id, [0xFF, 0xD8, 1], context ? [0xFF, 0xD8, 2] : default);
        string normal = EnrichmentText.Normalize(text);
        Assert.True(enrichments.Add(new Enrichment(id, objectId, "plates", "plate", "recorded", "ocr", "v1", JsonSerializer.Serialize(new { text = normal, low, format, country, script }),
            confidence, EnrichmentText.Fold(normal), crop, start.AddSeconds(1), start, windows)));
        return id;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> NewList(ControlHostFixture host, string name) =>
        (await Json(await host.Client.PostAsJsonAsync(Lists, new { name }), HttpStatusCode.Created)).GetProperty("id").GetString()!;

    private static string[] Names(JsonElement items, string field = "name") => [.. items.GetProperty("items").EnumerateArray().Select(item => item.GetProperty(field).GetString()!)];

    [Fact]
    public async Task Add_to_list_from_a_read_reuses_the_vehicle_with_the_same_folded_text()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        string other = await NewList(host, "Watched");
        string first = Read(host, "gate", "QX70K93", 0.9, 30);
        // The same plate misread: O for 0 is folded alike, and a Cyrillic look-alike is read as its Latin twin.
        string second = Read(host, "gate", "QХ7OK93", 0.8, 20);

        JsonElement added = await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { readId = first }), HttpStatusCode.Created);
        JsonElement again = await Json(await host.Client.PostAsJsonAsync($"{Lists}/{other}/members", new { readId = second }), HttpStatusCode.Created);
        JsonElement typed = await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "qx7-0k93", vehicleName = "Grey van" }), HttpStatusCode.Created);

        string vehicle = added.GetProperty("identityId").GetString()!;
        Assert.Equal(vehicle, again.GetProperty("identityId").GetString());
        Assert.Equal(vehicle, typed.GetProperty("identityId").GetString());
        JsonElement vehicles = await host.Client.GetFromJsonAsync<JsonElement>(Vehicles);
        JsonElement only = Assert.Single(vehicles.GetProperty("items").EnumerateArray());
        Assert.Equal(["QX70K93"], only.GetProperty("texts").EnumerateArray().Select(text => text.GetString()));
        Assert.Equal(["Banned", "Watched"], only.GetProperty("lists").EnumerateArray().Select(each => each.GetProperty("name").GetString()));
        // A vehicle made from a read has no name: it is shown by its plate.
        Assert.Equal("QX70K93", only.GetProperty("name").GetString());
        Assert.Equal(1, (await host.Client.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items")[0].GetProperty("memberCount").GetInt32());

        // Both reads are on both lists and name the vehicle; the list filter finds them.
        JsonElement reads = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?list={list}");
        Assert.Equal([second, first], Names(reads, "id"));
        Assert.All(reads.GetProperty("items").EnumerateArray(), read => Assert.Equal(vehicle, read.GetProperty("vehicle").GetProperty("id").GetString()));
    }

    [Fact]
    public async Task A_list_entry_with_a_wildcard_matches_the_reads_it_stands_for()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Known");
        string read = Read(host, "gate", "QX7KZ93", 0.9, 30);
        Read(host, "gate", "WW1234", 0.9, 25);

        JsonElement member = await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX7K?93" }), HttpStatusCode.Created);
        using HttpResponseMessage star = await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX*" });

        Assert.Equal(["QX7K?93"], member.GetProperty("texts").EnumerateArray().Select(text => text.GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, star.StatusCode);
        Assert.Equal([read], Names(await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?list={list}"), "id"));
    }

    [Fact]
    public async Task A_read_is_of_the_vehicle_whose_plate_it_is_not_of_an_older_one_with_a_wildcard()
    {
        await using ControlHostFixture host = await StartAsync();
        Read(host, "gate", "QX7KZ93", 0.9, 30);
        string list = await NewList(host, "Known");
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX7KZ9?", vehicleName = "Any of them" }), HttpStatusCode.Created);
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX7KZ93", vehicleName = "Grey van" }), HttpStatusCode.Created);

        JsonElement read = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray());

        Assert.Equal("Grey van", read.GetProperty("vehicle").GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_read_of_a_vehicles_very_plate_is_on_no_list_of_another_known_by_a_wildcard()
    {
        await using ControlHostFixture host = await StartAsync();
        string very = Read(host, "gate", "QX7KZ93", 0.9, 30), like = Read(host, "gate", "QX7KZ95", 0.9, 20);
        string staff = await NewList(host, "Staff"), family = await NewList(host, "Family");
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{staff}/members", new { text = "QX7KZ9?", vehicleName = "Contractor" }), HttpStatusCode.Created);
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{family}/members", new { text = "QX7KZ93", vehicleName = "Grey van" }), HttpStatusCode.Created);

        JsonElement read = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetString() == very);

        Assert.Equal("Grey van", read.GetProperty("vehicle").GetProperty("name").GetString());
        Assert.Equal("Family", Assert.Single(read.GetProperty("lists").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal([like], Names(await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?list={staff}"), "id"));
    }

    [Fact]
    public async Task Of_two_vehicles_known_by_a_wildcard_the_page_names_the_one_the_reads_event_names()
    {
        await using ControlHostFixture host = await StartAsync();
        Read(host, "gate", "QX7KZ93", 0.9, 30);
        IdentityStore vehicles = host.Services.GetRequiredService<IdentityStore>();
        // The bus is the older vehicle, and got its wildcard after the truck did: plates are asked in the order they were added.
        Identity bus = vehicles.Create("plates", "plate", "Bus", "admin");
        Assert.NotNull(vehicles.AddMember("plates", bus.Id, "plate_text", "WW1234", EnrichmentText.Fold("WW1234")));
        host.Time.Advance(TimeSpan.FromSeconds(1));
        Identity truck = vehicles.Create("plates", "plate", "Truck", "admin");
        Assert.NotNull(vehicles.AddMember("plates", truck.Id, "plate_text", "QX7K?93", EnrichmentText.Fold("QX7K?93")));
        host.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.NotNull(vehicles.AddMember("plates", bus.Id, "plate_text", "QX7KZ9?", EnrichmentText.Fold("QX7KZ9?")));

        JsonElement read = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray());

        Assert.Equal("Truck", read.GetProperty("vehicle").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Removing_from_a_list_keeps_the_vehicle()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        string vehicle = (await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX7KZ93", vehicleName = "Grey van" }), HttpStatusCode.Created))
            .GetProperty("identityId").GetString()!;

        using HttpResponseMessage removed = await host.Client.DeleteAsync($"{Lists}/{list}/members/{vehicle}");
        using HttpResponseMessage again = await host.Client.DeleteAsync($"{Lists}/{list}/members/{vehicle}");

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>($"{Lists}/{list}/members")).GetProperty("items").EnumerateArray());
        JsonElement vehicles = await host.Client.GetFromJsonAsync<JsonElement>(Vehicles);
        Assert.Equal(["Grey van"], Names(vehicles));
        Assert.Empty(vehicles.GetProperty("items")[0].GetProperty("lists").EnumerateArray());
    }

    [Fact]
    public async Task Deleting_a_vehicle_removes_its_members_and_list_rows_and_is_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string list = await NewList(host, "Banned");
        JsonElement made = await Json(await host.Client.PostAsJsonAsync(Vehicles, new { name = "Grey van", texts = TwoTexts }), HttpStatusCode.Created);
        string vehicle = made.GetProperty("id").GetString()!;
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX7KZ94" }), HttpStatusCode.Created);
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        Sql(control, $"INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{list}', '{vehicle}', 'gate', 'plates', 1);");

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{Vehicles}/{vehicle}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(0, Rows(control, "identities"));
        Assert.Equal(0, Rows(control, "identity_members"));
        Assert.Equal(0, Rows(control, "list_members"));
        Assert.Equal(0, Rows(control, "list_cooldowns"));
        Assert.Equal(1, Rows(control, "lists"));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "identity_changed" && entry.Description.Contains("deleted \"Grey van\"", StringComparison.Ordinal));
        Assert.Contains(audit, entry => entry.Action == "list_changed" && entry.Description.Contains("made the list Banned", StringComparison.Ordinal));
        // The plate texts are personal data: no audit row carries one.
        Assert.DoesNotContain(audit, entry => entry.Description.Contains("QX7KZ9", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_crop_or_context_picture_of_a_masked_camera_is_masked_for_the_part_it_was_cut_from_and_one_of_unknown_place_is_not_shown()
    {
        var encoder = new FakeStillEncoder();
        await using ControlHostFixture host = await StartAsync(services => services.AddSingleton<Bullseye.Control.Host.Stills.IStillEncoder>(encoder));
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { Plates = true });
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Zone("p1", "Window", ZoneKind.PrivacyMask, [new ZonePoint(0, 0), new ZonePoint(0.5, 0), new ZonePoint(0.5, 1), new ZonePoint(0, 1)], [], null, null, "series-2")]));

        // The plate clear of the mask, its context cut wide enough to reach into it.
        string reaching = Read(host, "gate", "QX7KZ93", 0.9, 30, windows: Windows([0.7f, 0.4f, 0.1f, 0.05f], [0.3f, 0.1f, 0.6f, 0.8f]));
        // Cut by an older AI host: where is not known.
        string unknown = Read(host, "gate", "WW1234", 0.9, 20);
        string elsewhere = Read(host, "yard", "WW1235", 0.9, 15);

        byte[] crop = await host.Client.GetByteArrayAsync($"{Reads}/{reaching}/crop");
        byte[] context = await host.Client.GetByteArrayAsync($"{Reads}/{reaching}/context");

        // The crop meets no mask and is served as cut; the context picture has the mask laid over it on the box.
        Assert.Equal([0xFF, 0xD8, 1], crop);
        Assert.Equal([0xFF, 0xD8, 2, .. FakeStillEncoder.MaskedMark], context);
        Assert.StartsWith("data:image/png;base64,", Assert.Single(encoder.Masks), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Reads}/{unknown}/crop")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Reads}/{unknown}/context")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Reads}/{elsewhere}/crop")).StatusCode);
    }

    private static string Windows(float[] crop, float[] context) => EnrichmentWindows.Of(crop, context).Text!;

    [Fact]
    public async Task A_camera_scoped_user_sees_only_reads_of_their_cameras()
    {
        await using ControlHostFixture host = await StartAsync();
        string gate = Read(host, "gate", "QX7KZ93", 0.9, 30);
        string yard = Read(host, "yard", "WW1234", 0.9, 20);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.71"));
        await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

        Assert.Equal([yard, gate], Names(await host.Client.GetFromJsonAsync<JsonElement>(Reads), "id"));
        Assert.Equal([gate], Names(await viewer.GetFromJsonAsync<JsonElement>(Reads), "id"));
        Assert.Empty((await viewer.GetFromJsonAsync<JsonElement>($"{Reads}?camera=yard")).GetProperty("items").EnumerateArray());
        using HttpResponseMessage hidden = await viewer.GetAsync($"{Reads}/{yard}/crop");
        using HttpResponseMessage seen = await viewer.GetAsync($"{Reads}/{gate}/crop");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
        Assert.Equal("image/jpeg", seen.Content.Headers.ContentType?.MediaType);

        // A camera-scoped viewer never writes a list, nor sees the lists' members or the vehicles (their plates are every camera's): only the
        // reads of their cameras, each with the names of the lists it matched.
        string banned = await NewList(host, "Banned");
        string vehicle = (await Json(await host.Client.PostAsJsonAsync($"{Lists}/{banned}/members", new { readId = gate }), HttpStatusCode.Created))
            .GetProperty("identityId").GetString()!;
        await Json(await host.Client.PostAsJsonAsync($"{Lists}/{banned}/members", new { readId = yard }), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync(Lists, new { name = "Mine" })).StatusCode);
        Assert.Empty((await viewer.GetFromJsonAsync<JsonElement>(Lists)).GetProperty("items").EnumerateArray());
        Assert.Empty((await viewer.GetFromJsonAsync<JsonElement>(Vehicles)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.GetAsync($"{Lists}/{banned}/members")).StatusCode);
        JsonElement own = Assert.Single((await viewer.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray());
        Assert.Equal(["Banned"], own.GetProperty("lists").EnumerateArray().Select(list => list.GetProperty("name").GetString()));
        Assert.Equal(vehicle, own.GetProperty("vehicle").GetProperty("id").GetString());
        string body = await viewer.GetStringAsync(Reads);
        Assert.DoesNotContain("WW1234", body, StringComparison.Ordinal);
        Assert.Equal(2, (await host.Client.GetFromJsonAsync<JsonElement>(Vehicles)).GetProperty("items").GetArrayLength());

        // A live-only user has no plates by default (permissions layer 1): reads, lists and vehicles are refused.
        HttpClient live = host.NewBrowser(IPAddress.Parse("192.0.2.72"));
        await ScopedUser.LiveOnly("userc", "gate").SignInAsync(host, live);
        Assert.Equal(HttpStatusCode.Forbidden, (await live.GetAsync(Lists)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await live.GetAsync(Vehicles)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await live.GetAsync(Reads)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await live.GetAsync($"{Reads}/{gate}/crop")).StatusCode);
    }

    [Fact]
    public async Task A_typed_cyrillic_entry_matches_the_latin_read_through_the_api()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        string read = Read(host, "gate", "AB123C", 0.9, 30);
        Read(host, "gate", "XY987Z", 0.9, 20);

        // A, B and C typed in Cyrillic (U+0410, U+0412, U+0421): stored as their Latin twins and matched on the folded form.
        JsonElement member = await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "АВ123С" }), HttpStatusCode.Created);

        Assert.Equal(["AB123C"], member.GetProperty("texts").EnumerateArray().Select(text => text.GetString()));
        JsonElement only = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?list={list}")).GetProperty("items").EnumerateArray());
        Assert.Equal(read, only.GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_text_query_over_a_long_history_answers_quickly()
    {
        await using ControlHostFixture host = await StartAsync();
        const int Tracks = 20_000;
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(-20);
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < $tracks - 1)
                INSERT INTO objects (id, camera_id, source, label, start_ms, end_ms, updated_ms)
                SELECT printf('obj%08d', i), CASE i % 2 WHEN 0 THEN 'gate' ELSE 'yard' END, 'server_analytics', 'vehicle', $start + i * 60000, $start + i * 60000 + 5000, $start
                FROM n;
                WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < $tracks * 3 - 1)
                INSERT INTO enrichments (id, object_id, module, kind, source, model, model_version, value, confidence, search_key, at_ms, created_ms)
                SELECT printf('enr%08d', i), printf('obj%08d', i / 3), 'plates', 'plate', 'recorded', 'ocr', 'v1',
                       json_object('text', printf('ZZ%05d', i / 3), 'low', json('false')), 0.5 + (i % 3) * 0.1, printf('ZZ%05d', i / 3),
                       $start + (i / 3) * 60000 + 1000, $start
                FROM n;
                """;
            command.Parameters.AddWithValue("$tracks", Tracks);
            command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
            command.ExecuteNonQuery();

            // The search keys as the ingest writes them: folded.
            using Microsoft.Data.Sqlite.SqliteCommand fold = connection.CreateCommand();
            fold.Transaction = transaction;
            fold.CommandText = "UPDATE enrichments SET search_key = $key WHERE kind = 'plate' AND search_key = $text;";
            Microsoft.Data.Sqlite.SqliteParameter key = fold.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
            Microsoft.Data.Sqlite.SqliteParameter text = fold.Parameters.Add("$text", Microsoft.Data.Sqlite.SqliteType.Text);
            for (int i = 0; i < Tracks; i++)
            {
                text.Value = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ZZ{i:00000}");
                key.Value = EnrichmentText.Fold((string)text.Value);
                fold.ExecuteNonQuery();
            }

            return Tracks;
        });
        _ = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=ZZ00042");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        JsonElement exact = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=ZZ12345");
        JsonElement page = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?camera=gate");

        clock.Stop();
        Assert.Contains("ZZ12345", Names(exact, "text"));
        Assert.Equal(ModuleListsApi.PageSize, page.GetProperty("items").GetArrayLength());
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"two queries over {Tracks} tracks took {clock.Elapsed}");
    }

    [Fact]
    public async Task A_read_below_the_least_confidence_is_marked_low_as_it_was_recorded()
    {
        await using ControlHostFixture host = await StartAsync();
        string sure = Read(host, "gate", "QX7KZ93", 0.9, 30);
        string unsure = Read(host, "gate", "WW1234", 0.4, 20, low: true);

        JsonElement[] items = [.. (await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray()];

        Assert.Equal([unsure, sure], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal([true, false], items.Select(item => item.GetProperty("low").GetBoolean()));
    }

    [Fact]
    public async Task An_entry_saved_before_the_script_look_alikes_gets_today_s_key_once_at_start()
    {
        await using ControlHostFixture host = await StartAsync();
        var people = host.Services.GetRequiredService<IdentityStore>();
        Identity vehicle = people.Create("plates", "plate", null, "admin");

        // Invented, in no format: saved before 2026-11-15, when the Ukrainian І was kept as itself and keyed so (Q folds to 0).
        const string Saved = "AІ1QW";
        people.AddMember("plates", vehicle.Id, "plate_text", Saved, "AІ10W");
        Assert.Empty(people.FindByKey("plates", EnrichmentText.FoldPattern("AI1QW")));

        var refresh = host.Services.GetRequiredService<MemberKeyRefresh>();

        // The same entry typed today, in Latin or with the Ukrainian letter, now finds it; a second run changes nothing.
        Assert.Equal(1, refresh.Run());
        Assert.Equal([vehicle.Id], people.FindByKey("plates", EnrichmentText.FoldPattern("AI1QW")).Select(identity => identity.Id));
        Assert.Equal("A110W", Assert.Single(people.Members(vehicle.Id)).SearchKey);
        Assert.Equal(0, refresh.Run());
    }

    [Fact]
    public async Task A_track_s_consensus_read_is_its_read_in_the_list_and_on_the_card_and_its_surer_raw_read_stays_reachable()
    {
        await using ControlHostFixture host = await StartAsync();
        string raw = Read(host, "gate", "QX7KZ9", 0.97, 10);
        var reads = host.Services.GetRequiredService<TextReadStore>();
        TextRead voted = reads.Find("plates", "plate", raw)!;
        var enrichments = host.Services.GetRequiredService<EnrichmentStore>();
        string pooled = enrichments.NewId();
        Assert.True(enrichments.Add(new Enrichment(pooled, voted.ObjectId, "plates", "plate", "recorded", "ocr", "v1",
            JsonSerializer.Serialize(new { text = "QX7KZ93", low = false, consensus = 3 }), 0.8, EnrichmentText.Fold("QX7KZ93"), voted.CropRef,
            voted.At, voted.At, null)));

        JsonElement item = Assert.Single((await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray());

        Assert.Equal(pooled, item.GetProperty("id").GetString());
        Assert.Equal("QX7KZ93", item.GetProperty("text").GetString());
        Assert.Equal("QX7KZ93", reads.Find("plates", "plate", pooled)!.Text);
        Assert.Equal("QX7KZ9", reads.Find("plates", "plate", raw)!.Text);
    }

    [Fact]
    public async Task A_read_says_the_format_it_was_fitted_to_and_its_country()
    {
        await using ControlHostFixture host = await StartAsync();
        string older = Read(host, "gate", "QX7KZ93", 0.9, 30);
        string unknown = Read(host, "gate", "WW1234", 0.4, 20, format: "unknown");
        string fitted = Read(host, "gate", "ZQ1234", 0.9, 10, format: "zz-car", country: "ZZ", script: "cyrillic");

        JsonElement[] items = [.. (await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray()];

        Assert.Equal([fitted, unknown, older], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(["zz-car", "unknown", null], items.Select(item => item.GetProperty("format").GetString()));
        Assert.Equal(["ZZ", null, null], items.Select(item => item.GetProperty("country").GetString()));
        // The script a read is shown in (2026-11-15); Latin and older reads state none.
        Assert.Equal(["cyrillic", null, null], items.Select(item => item.GetProperty("script").GetString()));
    }

    [Fact]
    public async Task A_text_search_says_how_each_read_matched()
    {
        await using ControlHostFixture host = await StartAsync();
        string exact = Read(host, "gate", "QX7KZ93", 0.9, 30);
        // Z and 2 fold alike: the same plate, read with a similar character.
        string similar = Read(host, "gate", "QX7K293", 0.9, 25);
        string near = Read(host, "gate", "QX7KZ94", 0.9, 20);

        JsonElement found = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=qx7-kz93");
        JsonElement pattern = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=QX7K?93");
        JsonElement all = await host.Client.GetFromJsonAsync<JsonElement>(Reads);

        Dictionary<string, string?> matches = found.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetString()!, item => item.GetProperty("match").GetString());
        Assert.Equal("exact", matches[exact]);
        Assert.Equal("similar", matches[similar]);
        Assert.Equal("near", matches[near]);
        // A wildcard matches as written: the read a ? stands in for is exact.
        Assert.All(pattern.GetProperty("items").EnumerateArray(), item => Assert.Equal("exact", item.GetProperty("match").GetString()));
        // Without a text there is nothing to say.
        Assert.All(all.GetProperty("items").EnumerateArray(), item => Assert.Equal(JsonValueKind.Null, item.GetProperty("match").ValueKind));
    }

    [Fact]
    public async Task A_part_of_a_plate_finds_its_reads_exact_first_then_starting_holding_and_one_edit_off()
    {
        // Invented plates (a part of a plate finds something, and reads one character off it; I look through them myself).
        await using ControlHostFixture host = await StartAsync();
        string similar = Read(host, "gate", "IZ34", 0.9, 60);      // the text itself once folded: I as 1, Z as 2
        string prefix = Read(host, "gate", "1234XY7", 0.9, 50);    // starts with it
        string older = Read(host, "gate", "K1234XY", 0.9, 40);     // holds it
        string part = Read(host, "gate", "A1234BC77", 0.9, 30);    // holds it, newer
        string lookAlike = Read(host, "gate", "A7234BC77", 0.9, 20); // 7 read for 1
        string near = Read(host, "gate", "A124BC77", 0.9, 10);     // a character missing
        Read(host, "gate", "W9876", 0.9, 1);

        JsonElement[] items = [.. (await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=1234")).GetProperty("items").EnumerateArray()];

        Assert.Equal([similar, prefix, part, older, lookAlike, near], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(["similar", "part", "part", "part", "near", "near"], items.Select(item => item.GetProperty("match").GetString()));
        // Where the part, or the part one edit off, sits in the text as stored, so the list can mark it; nothing for a whole-plate match.
        (int, int) PartOf(JsonElement item) => (item.GetProperty("part").GetProperty("start").GetInt32(), item.GetProperty("part").GetProperty("length").GetInt32());
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("part").ValueKind);
        Assert.Equal((0, 4), PartOf(items[1]));
        Assert.Equal((1, 4), PartOf(items[2]));
        Assert.Equal((1, 4), PartOf(items[4]));
        Assert.Equal((1, 3), PartOf(items[5]));

        // Three characters find parts only; two are not looked for as a part.
        Assert.DoesNotContain(lookAlike, Names(await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=123"), "id"));
        Assert.DoesNotContain(part, Names(await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=12"), "id"));
    }

    [Fact]
    public async Task A_read_s_text_is_indexed_as_it_is_written_and_leaves_the_index_with_its_track()
    {
        await using ControlHostFixture host = await StartAsync();
        string read = Read(host, "gate", "A1234BC77", 0.9, 10);
        var reads = host.Services.GetRequiredService<TextReadStore>();
        Assert.Equal([new TextReadFound(read, (int)TextSearchMatch.Part)], reads.Search("1234", new TextReadScope(["plate"])));

        string objectId = reads.Find("plates", "plate", read)!.ObjectId;
        Assert.True(host.Services.GetRequiredService<EnrichmentStore>().ForObject(objectId).Count > 0);
        using (SqliteConnection connection = host.Services.GetRequiredService<LogDatabase>().Connect())
        using (SqliteCommand delete = connection.CreateCommand())
        {
            delete.CommandText = "DELETE FROM enrichments WHERE object_id = $object;";
            delete.Parameters.AddWithValue("$object", objectId);
            delete.ExecuteNonQuery();
        }

        Assert.Empty(reads.Search("1234", new TextReadScope(["plate"]))!);
    }

    [Fact]
    public async Task Reads_holding_a_part_page_after_the_exact_ones_without_repeating_a_read()
    {
        await using ControlHostFixture host = await StartAsync();
        string exact = Read(host, "gate", "X00", 0.9, 500);
        string[] parts = [.. Enumerable.Range(0, ModuleListsApi.PageSize + 3).Select(i => Read(host, "gate", $"QX{i:0000}", 0.9, 200 - i))];

        JsonElement first = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=X00");
        string next = first.GetProperty("next").GetString()!;
        JsonElement second = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=X00&cursor={Uri.EscapeDataString(next)}");

        string[] seen = [.. Names(first, "id"), .. Names(second, "id")];
        Assert.Equal(exact, seen[0]);
        Assert.Equal([exact, .. parts.Reverse()], seen);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
    }

    [Fact]
    public async Task A_read_whose_crop_went_to_the_cap_says_so_and_its_picture_answers_404()
    {
        await using ControlHostFixture host = await StartAsync();
        string kept = Read(host, "gate", "QX7KZ93", 0.9, 30);
        string bare = Read(host, "gate", "WW1234", 0.9, 25, context: false);
        string gone = Read(host, "gate", "AB5678", 0.9, 20);
        string reference = host.Services.GetRequiredService<EnrichmentStore>().ForObject(
            (await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items")[0].GetProperty("objectId").GetString()!)[0].CropRef!;
        host.Services.GetRequiredService<EnrichmentCropStore>().Delete([reference]);

        JsonElement[] items = [.. (await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray()];

        Assert.Equal([gone, bare, kept], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal([false, true, true], items.Select(item => item.GetProperty("cropKept").GetBoolean()));
        Assert.Equal([false, false, true], items.Select(item => item.GetProperty("contextKept").GetBoolean()));
        Assert.Equal($"api/v1/plates/reads/{kept}/crop", items[2].GetProperty("cropUrl").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Reads}/{gone}/crop")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Reads}/{bare}/context")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Reads}/{kept}/context")).StatusCode);
    }

    [Fact]
    public async Task Reads_page_newest_first_and_the_text_filter_takes_wildcards_and_one_edit()
    {
        await using ControlHostFixture host = await StartAsync();
        string[] made = [.. Enumerable.Range(0, ModuleListsApi.PageSize + 3).Select(i => Read(host, "gate", $"QX{i:0000}", 0.9, 200 - i))];
        string near = Read(host, "gate", "ZZ7KZ93", 0.9, 5);
        Read(host, "gate", "ZZ7KZ93", 0.5, 4); // a weaker read of another track; still its own track's best

        JsonElement first = await host.Client.GetFromJsonAsync<JsonElement>(Reads);
        string next = first.GetProperty("next").GetString()!;
        JsonElement second = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?cursor={Uri.EscapeDataString(next)}");

        Assert.Equal(ModuleListsApi.PageSize, first.GetProperty("items").GetArrayLength());
        Assert.Equal(5, second.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("next").ValueKind);
        Assert.Equal(made[0], Names(second, "id")[^1]);
        Assert.Equal([made[52], made[42], made[32], made[22], made[12], made[2]], Names(await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=QX00%3F2"), "id"));
        Assert.Contains(near, Names(await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?text=ZZ7KZ9"), "id"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.GetAsync($"{Reads}?cursor=nonsense")).StatusCode);
    }

    [Fact]
    public async Task Reads_of_the_tracks_asked_for_are_their_best_reads_alone()
    {
        await using ControlHostFixture host = await StartAsync();
        string first = Read(host, "gate", "QX7KZ93", 0.9, 30);
        Read(host, "gate", "WW1234", 0.9, 20);
        string third = Read(host, "gate", "QX7KZ94", 0.9, 10);
        var reads = host.Services.GetRequiredService<TextReadStore>();
        string ObjectOf(string id) => reads.Find("plates", "plate", id)!.ObjectId;

        JsonElement asked = await host.Client.GetFromJsonAsync<JsonElement>($"{Reads}?object={ObjectOf(first)}&object={ObjectOf(third)}");

        Assert.Equal([third, first], Names(asked, "id"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await host.Client.GetAsync($"{Reads}?{string.Join('&', Enumerable.Range(0, ModuleListsApi.MaxObjects + 1).Select(n => $"object=o{n}"))}")).StatusCode);
    }

    [Fact]
    public async Task List_names_are_unique_per_module()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        string other = await NewList(host, "VIP");

        using HttpResponseMessage twice = await host.Client.PostAsJsonAsync(Lists, new { name = "Banned" });
        using HttpResponseMessage renamed = await host.Client.PutAsJsonAsync($"{Lists}/{other}", new { name = "Banned" });
        using HttpResponseMessage blank = await host.Client.PostAsJsonAsync(Lists, new { name = "  " });
        // Another module's list of the same name does not count.
        host.Services.GetRequiredService<ListStore>().Create("faces", "Staff");
        using HttpResponseMessage same = await host.Client.PostAsJsonAsync(Lists, new { name = "Staff" });

        JsonElement problem = await Json(twice, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("name", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, renamed.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, blank.StatusCode);
        Assert.Equal(HttpStatusCode.Created, same.StatusCode);
        Assert.Equal(["Banned", "Staff", "VIP"], Names(await host.Client.GetFromJsonAsync<JsonElement>(Lists)));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Lists}/{host.Services.GetRequiredService<ListStore>().List("faces")[0].Id}/members")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Lists}/{list}", new { name = "Banned plates" })).StatusCode);
    }

    [Fact]
    public async Task Creating_a_list_creates_its_filter_with_the_creators_subscription_on()
    {
        await using ControlHostFixture host = await StartAsync();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        // A person's public filter of the list's name is there already: the list's own is the module's, so it keeps the name.
        Assert.NotNull(filters.AddPublic(admin.Id, "Banned", FilterConditions.Everything).Filter);

        JsonElement made = await Json(await host.Client.PostAsJsonAsync(Lists, new { name = "Banned" }), HttpStatusCode.Created);

        string list = made.GetProperty("id").GetString()!;
        string rule = made.GetProperty("ruleId").GetString()!;
        Filter filter = filters.Find(rule)!;
        Assert.Equal("Banned", filter.Name);
        Assert.Equal(FilterVisibility.Public, filter.Visibility);
        Assert.Equal([list], Assert.IsType<ListMatchCondition>(Assert.Single(filter.Conditions!.All)).Lists);
        Subscription mine = host.Services.GetRequiredService<SubscriptionStore>().Of(admin.Id, rule)!;
        Assert.True(mine.FollowsLevel);
        Assert.Equal(0, mine.Nudge);
        Assert.Null(mine.PausedUntil);
        Assert.Equal(rule, host.Services.GetRequiredService<ListStore>().Get(list)!.RuleId);

        // Deleting the list takes its filter and the subscriptions to it.
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Lists}/{list}")).StatusCode);
        Assert.Null(filters.Find(rule));
        Assert.Null(host.Services.GetRequiredService<SubscriptionStore>().Of(admin.Id, rule));
    }

    [Fact]
    public async Task A_list_and_its_filter_are_deleted_in_one_transaction()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        string rule = lists.Get(list)!.RuleId!;

        // A failure while the filter goes keeps the list too.
        Assert.Throws<InvalidOperationException>(() => lists.Delete(list, (connection, transaction, before) =>
        {
            ListFilters.Delete(connection, transaction, before.RuleId);
            throw new InvalidOperationException("The disk is gone.");
        }));

        Assert.NotNull(lists.Get(list));
        Assert.NotNull(host.Services.GetRequiredService<FilterStore>().Find(rule));
    }

    [Fact]
    public async Task Renaming_a_list_renames_its_filter_while_the_filter_still_bears_the_old_name()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        string rule = host.Services.GetRequiredService<ListStore>().Get(list)!.RuleId!;

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Lists}/{list}", new { name = "Blacklist" })).StatusCode);
        Assert.Equal("Blacklist", filters.Find(rule)!.Name);

        // An admin named the filter themselves while that was allowed: the list's next name is the filter's too, as nothing else can rename it.
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE filters SET name = 'Cars to stop' WHERE id = $id;";
            command.Parameters.AddWithValue("$id", rule);
            return command.ExecuteNonQuery();
        });
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Lists}/{list}", new { name = "Stop list" })).StatusCode);
        Assert.Equal("Stop list", filters.Find(rule)!.Name);
    }

    [Fact]
    public async Task A_list_made_by_no_signed_in_user_still_gets_its_filter_with_no_subscription()
    {
        await using ControlHostFixture host = await StartAsync();
        ListStore lists = host.Services.GetRequiredService<ListStore>();

        IdentityList list = lists.Create("plates", "Banned", born: (connection, transaction, made) => ListFilters.Make(connection, transaction, made, null, []))!;

        Assert.NotNull(host.Services.GetRequiredService<FilterStore>().Find(list.RuleId!));
        Assert.Empty(host.Services.GetRequiredService<SubscriptionStore>().List(null, list.RuleId));
    }

    [Fact]
    public async Task Lists_made_before_their_filters_get_one_at_start_with_every_admin_subscribed()
    {
        await using ControlHostFixture host = await StartAsync();
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        IdentityList old = lists.Create("plates", "Banned")!;
        string viaApp = await NewList(host, "VIP");
        string viaAppRule = lists.Get(viaApp)!.RuleId!;
        ListFilterBackfill backfill = host.Services.GetRequiredService<ListFilterBackfill>();

        Assert.Equal(1, backfill.Run());
        Assert.Equal(0, backfill.Run());

        string rule = lists.Get(old.Id)!.RuleId!;
        Filter filter = host.Services.GetRequiredService<FilterStore>().Find(rule)!;
        Assert.Equal([old.Id], Assert.IsType<ListMatchCondition>(Assert.Single(filter.Conditions!.All)).Lists);
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        Assert.True(host.Services.GetRequiredService<SubscriptionStore>().Of(admin.Id, rule)!.FollowsLevel);
        Assert.Equal(viaAppRule, lists.Get(viaApp)!.RuleId);
    }

    [Theory]
    [InlineData("plates")]
    [InlineData("faces")]
    public async Task A_list_whose_filter_is_gone_gets_it_back_at_start_and_tells_nobody_unasked(string module)
    {
        await using ControlHostFixture host = await StartAsync();
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        IdentityList Made(string name) => lists.Create(module, name, born: (connection, transaction, made) => ListFilters.Make(connection, transaction, made, admin.Id, [admin.Id]))!;
        IdentityList lost = Made("Banned");
        IdentityList healthy = Made("VIP");
        Subscription follows = subscriptions.Of(admin.Id, healthy.RuleId!)!;
        Filter kept = filters.Find(healthy.RuleId!)!;
        // As an earlier version let anyone do: the filter deleted, the list still naming it.
        Sql(control, $"DELETE FROM filters WHERE id = '{lost.RuleId}';");
        ListFilterBackfill backfill = host.Services.GetRequiredService<ListFilterBackfill>();

        Assert.Equal(1, backfill.Run());

        string rule = lists.Get(lost.Id)!.RuleId!;
        Filter back = filters.Find(rule)!;
        Assert.NotEqual(lost.RuleId, rule);
        Assert.Equal("Banned", back.Name);
        Assert.Equal(module, back.Module);
        Assert.Equal(FilterVisibility.Public, back.Visibility);
        Assert.Equal([lost.Id], Assert.IsType<ListMatchCondition>(Assert.Single(back.Conditions!.All)).Lists);
        // Whoever deleted it may have wanted silence: no phone starts by itself.
        Assert.Empty(subscriptions.List(null, rule));

        // A healthy list, its filter and its followers are as they were, and a second start changes nothing.
        Assert.Equal(0, backfill.Run());
        Assert.Equal(rule, lists.Get(lost.Id)!.RuleId);
        Assert.Empty(subscriptions.List(null, rule));
        Assert.Equal(healthy.RuleId, lists.Get(healthy.Id)!.RuleId);
        Assert.Equivalent(kept, filters.Find(healthy.RuleId!));
        Assert.Equivalent(follows, subscriptions.Of(admin.Id, healthy.RuleId!));
    }

    [Fact]
    public async Task A_list_that_names_a_persons_private_filter_gets_one_of_its_own_and_the_persons_stays()
    {
        await using ControlHostFixture host = await StartAsync();
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        IdentityList list = lists.Create("plates", "Banned")!;
        (Filter? mine, _, _) = filters.AddPrivate(admin.Id, "Banned", new FilterConditions([new ListMatchCondition([list.Id])]));
        Assert.True(lists.Update(list.Id, "Banned", null, mine!.Id));

        Assert.Equal(1, host.Services.GetRequiredService<ListFilterBackfill>().Run());

        string rule = lists.Get(list.Id)!.RuleId!;
        Assert.Equal("plates", filters.Find(rule)!.Module);
        Assert.Equal(admin.Id, filters.Find(mine.Id)!.OwnerUserId);
    }

    [Fact]
    public async Task An_old_alert_rule_of_a_list_filters_id_neither_changes_nor_deletes_the_filter()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        string rule = host.Services.GetRequiredService<ListStore>().Get(list)!.RuleId!;
        string conditions = filters.Find(rule)!.Conditions!.ToJson();
        var old = new Bullseye.Control.Domain.Alerts.AlertRule(rule, "Old rule", true, null, RuleConditions.Any, RuleTrigger.Enters, null, null, NoticeLevel.Normal, true, null, false, false, null, [], 0);

        control.Write((connection, transaction) =>
        {
            using (SqliteCommand done = connection.CreateCommand())
            {
                done.Transaction = transaction;
                done.CommandText = $"INSERT INTO meta (key, value) VALUES ('{FilterMigration.DoneKey}', '1') ON CONFLICT (key) DO NOTHING;";
                done.ExecuteNonQuery();
            }

            FilterSync.Rule(connection, transaction, old, null, DateTimeOffset.UtcNow);
            return 0;
        });
        Assert.Equal("Banned", filters.Find(rule)!.Name);
        Assert.Equal(conditions, filters.Find(rule)!.Conditions!.ToJson());

        control.Write((connection, transaction) =>
        {
            FilterSync.RuleGone(connection, transaction, rule);
            return 0;
        });
        Assert.NotNull(filters.Find(rule));
    }

    [Fact]
    public async Task The_list_match_condition_is_absent_while_plates_are_off()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        JsonElement conditions = JsonDocument.Parse(new FilterConditions([new ListMatchCondition([list]), new CameraCondition(Pick.Only("gate"))]).ToJson()).RootElement;
        JsonElement plates = (await host.Client.GetFromJsonAsync<JsonElement>("api/v1/modules")).EnumerateArray()
            .Single(module => module.GetProperty("id").GetString() == "plates");

        using HttpResponseMessage on = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Banned at the gate", visibility = "public", conditions });
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = false });
        using HttpResponseMessage off = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Banned anywhere", visibility = "public", conditions });

        // The module says which condition it adds, so the editor offers it only while the module is on.
        Assert.Equal(["list_match", "identity_match", "text_match"], plates.GetProperty("contributes").GetProperty("filterConditions").EnumerateArray().Select(kind => kind.GetString()));
        // And what it knows by name, for the condition's row: its title, where it is read and the page it is kept on.
        Assert.Equal("""{"label":"Vehicles","read":"vehicles","route":"/plates/vehicles"}""", plates.GetProperty("contributes").GetProperty("byName").GetRawText());
        Assert.Equal(HttpStatusCode.Created, on.StatusCode);
        JsonElement problem = await Json(off, HttpStatusCode.UnprocessableEntity);
        Assert.Equal("conditions", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Contains("Licence plates", problem.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_answer_409_while_plates_are_off_and_reads_still_answer()
    {
        await using ControlHostFixture host = await StartAsync();
        string list = await NewList(host, "Banned");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = false });

        using HttpResponseMessage write = await host.Client.PostAsJsonAsync(Lists, new { name = "VIP" });
        using HttpResponseMessage member = await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { text = "QX7KZ93" });

        Assert.Equal(Problems.ModuleOff, (await Json(write, HttpStatusCode.Conflict)).GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.Conflict, member.StatusCode);
        Assert.Equal(["Banned"], Names(await host.Client.GetFromJsonAsync<JsonElement>(Lists)));
    }

    [Fact]
    public async Task Module_delete_all_needs_the_confirmation_token_and_is_audited()
    {
        await using ControlHostFixture host = await StartAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string list = await NewList(host, "Banned");
        string read = Read(host, "gate", "QX7KZ93", 0.9, 30);
        string vehicle = (await Json(await host.Client.PostAsJsonAsync($"{Lists}/{list}/members", new { readId = read }), HttpStatusCode.Created))
            .GetProperty("identityId").GetString()!;
        await Json(await host.Client.PostAsJsonAsync(Vehicles, new { name = "Grey van", texts = OneText }), HttpStatusCode.Created);
        ControlDatabase control = host.Services.GetRequiredService<ControlDatabase>();
        Sql(control, $"INSERT INTO list_cooldowns (list_id, identity_id, camera_id, module, last_push_ms) VALUES ('{list}', '{vehicle}', 'gate', 'plates', 1);");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = false });

        using HttpResponseMessage unconfirmed = await host.Client.DeleteAsync("api/v1/modules/plates/data");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unconfirmed.StatusCode);
        Assert.Equal(1, Rows(control, "lists"));

        using HttpResponseMessage confirmed = await host.Client.DeleteAsync("api/v1/modules/plates/data?confirm=plates");

        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        foreach (string table in new[] { "lists", "list_members", "list_cooldowns", "identities", "identity_members" })
        {
            Assert.Equal(0, Rows(control, table));
        }

        // The filter born with the list went with it, its subscriptions too.
        Assert.DoesNotContain(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Name == "Banned");

        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>(Reads)).GetProperty("items").EnumerateArray());
        Assert.Empty((await host.Client.GetFromJsonAsync<JsonElement>(Vehicles)).GetProperty("items").EnumerateArray());
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(audit, entry => entry.Action == "module_data_deleted");
    }

    private static int Rows(ControlDatabase control, string table) => control.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own table name.
        command.CommandText = $"SELECT count(*) FROM {table}";
#pragma warning restore CA2100
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    });

    private static void Sql(ControlDatabase control, string sql) => control.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // A test's own statements.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteNonQuery();
    });
}
