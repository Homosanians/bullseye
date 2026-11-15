using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The zones routes against the in-memory host: who may read and change a camera's zones, and what a change keeps.</summary>
public sealed class ZonesApiTests
{
    private const string GateZones = "api/v1/devices/gate/zones";

    private static readonly object[] TwoZones =
    [
        new
        {
            name = "Drive",
            kind = "alert",
            points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.9, y = 0.1 }, new { x = 0.5, y = 0.9 } },
            labels = new[] { "person", "vehicle" },
            schedule = Enumerable.Repeat("000000001111111111000000", 7).ToArray(),
            minBoxHeight = (double?)null,
            color = "zone-blue",
        },
        new
        {
            name = "Tree",
            kind = "exclude",
            points = new[] { new { x = 0.0, y = 0.0 }, new { x = 0.2, y = 0.0 }, new { x = 0.2, y = 0.3 } },
            labels = Array.Empty<string>(),
            schedule = (string[]?)null,
            minBoxHeight = (double?)6.5,
            color = "zone-green",
        },
    ];

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        return host;
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>A problem body without <c>traceId</c> and <c>instance</c>, its keys in order, as text.</summary>
    private static string WithoutRequest(JsonElement problem) =>
        JsonSerializer.Serialize(problem.EnumerateObject()
            .Where(property => property.Name is not ("traceId" or "instance"))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(property => property.Name, property => property.Value));

    [Fact]
    public async Task A_point_without_both_coordinates_is_refused_on_that_point()
    {
        await using ControlHostFixture host = await HostAsync();
        object[] zones =
        [
            new { name = "Drive", kind = "exclude", points = new object[] { new { x = 0.1, y = 0.1 }, new { x = 0.5 }, new { } }, labels = Array.Empty<string>(), color = "zone-blue" },
        ];

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(GateZones, zones);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            ["zones[0].points[1]", "zones[0].points[2]"],
            (await JsonOf(response)).GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        Assert.Empty(host.Services.GetRequiredService<ZoneStore>().List("gate"));
    }

    [Fact]
    public async Task The_document_lets_a_new_zone_be_sent_without_an_id()
    {
        await using ControlHostFixture host = await HostAsync();

        await host.SignInAsync();
        JsonElement document = JsonDocument.Parse(await host.Client.GetStringAsync("openapi/v1.json")).RootElement;
        JsonElement items = document.GetProperty("paths").GetProperty("/api/v1/devices/{id}/zones").GetProperty("put")
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("items");
        // The items are written in place or as a reference to a component.
        if (items.TryGetProperty("$ref", out JsonElement reference))
        {
            items = document.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1]);
        }

        string[] required = [.. items.GetProperty("required").EnumerateArray().Select(name => name.GetString()!)];

        Assert.DoesNotContain("id", required);
        Assert.Contains("name", required);
    }

    [Fact]
    public async Task A_viewer_reads_the_zones_of_a_camera_in_scope()
    {
        await using ControlHostFixture host = await HostAsync();
        using HttpResponseMessage saved = await host.Client.PutAsJsonAsync(GateZones, TwoZones);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        using HttpResponseMessage response = await vic.GetAsync(GateZones);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement zones = await JsonOf(response);
        Assert.Equal(["Drive", "Tree"], zones.EnumerateArray().Select(zone => zone.GetProperty("name").GetString()));
        // Sent as an older client sends them (alert, exclude, a zone's labels and hours): read with the kinds named by what they do,
        // and a zone carries no labels or schedule.
        JsonElement drive = zones[0];
        Assert.Equal("zone", drive.GetProperty("kind").GetString());
        Assert.Equal(0.9, drive.GetProperty("points")[1].GetProperty("x").GetDouble());
        Assert.Equal(0, drive.GetProperty("labels").GetArrayLength());
        // Null for one release, so an open tab from before still loads the zones.
        Assert.Equal(JsonValueKind.Null, drive.GetProperty("schedule").ValueKind);
        Assert.Equal(JsonValueKind.Null, drive.GetProperty("minBoxHeight").ValueKind);
        Assert.Equal(0, drive.GetProperty("usedBy").GetArrayLength());
        Assert.Equal("object_mask", zones[1].GetProperty("kind").GetString());
        Assert.Equal(6.5, zones[1].GetProperty("minBoxHeight").GetDouble());
        Assert.Equal("zone-green", zones[1].GetProperty("color").GetString());

        // Every zone was given an id of the box's, and a camera with no zones answers an empty list.
        Assert.All(zones.EnumerateArray(), zone => Assert.Equal(32, zone.GetProperty("id").GetString()!.Length));
        Assert.Equal(0, (await JsonOf(await host.Client.GetAsync("api/v1/devices/yard/zones"))).GetArrayLength());
    }

    [Fact]
    public async Task A_viewer_cannot_change_a_zone()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        HttpClient ed = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, ed);

        using HttpResponseMessage refused = await vic.PutAsJsonAsync(GateZones, TwoZones);
        using HttpResponseMessage allowed = await ed.PutAsJsonAsync(GateZones, TwoZones);

        // The viewer sees the camera, so the answer is a missing right, not a missing camera.
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(2, host.Services.GetRequiredService<ZoneStore>().List("gate").Count);
    }

    [Fact]
    public async Task A_camera_outside_the_scope_answers_like_an_unknown_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        using (HttpResponseMessage saved = await host.Client.PutAsJsonAsync("api/v1/devices/yard/zones", TwoZones))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        HttpClient ed = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, ed);

        using HttpResponseMessage hiddenRead = await ed.GetAsync("api/v1/devices/yard/zones");
        using HttpResponseMessage hiddenWrite = await ed.PutAsJsonAsync("api/v1/devices/yard/zones", Array.Empty<object>());
        using HttpResponseMessage unknown = await ed.GetAsync("api/v1/devices/nowhere/zones");

        Assert.Equal(HttpStatusCode.NotFound, hiddenRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hiddenWrite.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        // The two bodies are the same but for what names the request itself.
        string unknownBody = WithoutRequest(await JsonOf(unknown));
        Assert.Equal(unknownBody, WithoutRequest(await JsonOf(hiddenRead)));
        Assert.Equal(unknownBody, WithoutRequest(await JsonOf(hiddenWrite)));

        // Nothing of the hidden camera's zones was changed.
        Assert.Equal(2, host.Services.GetRequiredService<ZoneStore>().List("yard").Count);
    }

    [Fact]
    public async Task A_list_that_breaks_a_rule_is_refused_with_a_field_error_on_each_problem_and_nothing_is_kept()
    {
        await using ControlHostFixture host = await HostAsync();
        object[] broken =
        [
            new { name = "Drive", kind = "motion_mask", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 1.5, y = 0.1 }, new { x = 0.5, y = 0.9 } }, labels = new[] { "person" }, color = "zone-blue" },
            new { name = "drive", kind = "zone", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.9, y = 0.1 }, new { x = 0.5, y = 0.9 } }, labels = new[] { "person" }, color = "zone-blue" },
        ];

        using HttpResponseMessage response = await host.Client.PutAsJsonAsync(GateZones, broken);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        JsonElement problem = await JsonOf(response);
        Assert.Equal("urn:bullseye:problem:validation", problem.GetProperty("type").GetString());
        Assert.Equal(
            ["zones[0].points[1]", "zones[0].labels", "zones[1].name"],
            problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        Assert.Empty(host.Services.GetRequiredService<ZoneStore>().List("gate"));
    }

    [Fact]
    public async Task A_zone_sent_back_with_its_id_keeps_it_and_one_left_out_is_gone()
    {
        await using ControlHostFixture host = await HostAsync();
        JsonElement first = await JsonOf(await host.Client.PutAsJsonAsync(GateZones, TwoZones));
        string driveId = first[0].GetProperty("id").GetString()!;
        object kept = JsonSerializer.Deserialize<Dictionary<string, object>>(first[0].GetRawText())!;

        JsonElement second = await JsonOf(await host.Client.PutAsJsonAsync(GateZones, new[] { kept }));

        Assert.Equal(driveId, Assert.Single(second.EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal([ZoneKind.Zone], host.Services.GetRequiredService<ZoneStore>().List("gate").Select(zone => zone.Kind));
    }


    [Fact]
    public async Task Each_zone_lists_the_filters_that_refer_to_it_that_the_user_may_use()
    {
        await using ControlHostFixture host = await HostAsync();
        JsonElement saved = await JsonOf(await host.Client.PutAsJsonAsync(GateZones, TwoZones));
        string drive = saved[0].GetProperty("id").GetString()!;
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        string admin = accounts.ListUsers().Single(user => user.Role == Role.Admin).Id;
        string vicId = accounts.ListUsers().Single(user => user.Name == "vic").Id;
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        static FilterConditions Of(params FilterCondition[] conditions) => new(conditions);

        filters.AddPublic(admin, "Drive by id", Of(new ZoneCondition(Pick.Only(ZonePick.ById(drive)))));
        filters.AddPublic(admin, "Drives anywhere", Of(new AnyOfCondition([[new DwellCondition([ZonePick.ByName("DRIVE")], 30)]])));
        filters.AddPublic(admin, "Yard drives", Of(new CameraCondition(Pick.Only("yard")), new ZoneCondition(Pick.Only(ZonePick.ByName("Drive")))));
        filters.AddPublic(admin, "Not the drive", Of(new ZoneCondition(new Pick<ZonePick>([], [ZonePick.ById(drive)]))));
        static AnyOfCondition EitherCamera(string one, string other) => new([[new CameraCondition(Pick.Only(one))], [new CameraCondition(Pick.Only(other))]]);
        filters.AddPublic(admin, "Yard or porch drives", Of(EitherCamera("yard", "porch"), new ZoneCondition(Pick.Only(ZonePick.ByName("Drive")))));
        filters.AddPublic(admin, "Yard or gate drives", Of(EitherCamera("yard", "gate"), new ZoneCondition(Pick.Only(ZonePick.ByName("Drive")))));
        filters.AddPrivate(admin, "My drive", Of(new ZoneCondition(Pick.Only(ZonePick.ById(drive)))));
        filters.AddPrivate(vicId, "Vic's drive", Of(new ZoneCondition(Pick.Only(ZonePick.ById(drive)))));

        static string[] UsedBy(JsonElement zone) => [.. zone.GetProperty("usedBy").EnumerateArray().Select(user => user.GetProperty("name").GetString()!).Order(StringComparer.Ordinal)];

        // A pick by id or by name (any case, inside an OR group too), to include or to leave out; a name pick on a filter that leaves
        // this camera out is not this zone, and an OR group of cameras covers it when one branch takes it. Never another user's
        // private filter.
        JsonElement read = await JsonOf(await host.Client.GetAsync(GateZones));
        Assert.Equal(["Drive by id", "Drives anywhere", "My drive", "Not the drive", "Yard or gate drives"], UsedBy(read[0]));
        Assert.Empty(UsedBy(read[1]));
        JsonElement vicRead = await JsonOf(await vic.GetAsync(GateZones));
        Assert.Equal(["Drive by id", "Drives anywhere", "Not the drive", "Vic's drive", "Yard or gate drives"], UsedBy(vicRead[0]));
    }
}
