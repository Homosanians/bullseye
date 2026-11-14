using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The zones routes against the in-memory host: who may read and change a camera's zones, and what a change keeps.</summary>
public sealed class ZonesApiTests
{
    private const string GateZones = "api/v1/devices/gate/zones";

    private static readonly string[] PersonOnly = ["person"];

    private static readonly string[] Days = [.. Enumerable.Repeat("000000001111111111000000", 7)];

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
        JsonElement drive = zones[0];
        Assert.Equal("alert", drive.GetProperty("kind").GetString());
        Assert.Equal(0.9, drive.GetProperty("points")[1].GetProperty("x").GetDouble());
        Assert.Equal(["person", "vehicle"], drive.GetProperty("labels").EnumerateArray().Select(label => label.GetString()));
        Assert.Equal(7, drive.GetProperty("schedule").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, drive.GetProperty("minBoxHeight").ValueKind);
        Assert.Equal(6.5, zones[1].GetProperty("minBoxHeight").GetDouble());
        Assert.Equal(JsonValueKind.Null, zones[1].GetProperty("schedule").ValueKind);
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
            new { name = "Drive", kind = "exclude", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 1.5, y = 0.1 }, new { x = 0.5, y = 0.9 } }, labels = new[] { "person" }, color = "zone-blue" },
            new { name = "drive", kind = "alert", points = new[] { new { x = 0.1, y = 0.1 }, new { x = 0.9, y = 0.1 }, new { x = 0.5, y = 0.9 } }, labels = new[] { "person" }, color = "zone-blue" },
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
        Assert.Equal([ZoneKind.Alert], host.Services.GetRequiredService<ZoneStore>().List("gate").Select(zone => zone.Kind));
    }

    [Fact]
    public async Task Saving_the_zones_tab_after_a_rule_edit_keeps_the_rules_labels_and_schedule()
    {
        await using ControlHostFixture host = await HostAsync();
        JsonElement first = await JsonOf(await host.Client.PutAsJsonAsync(GateZones, TwoZones));
        string ruleId = first[0].GetProperty("ruleId").GetString()!;
        AlertRuleStore rules = host.Services.GetRequiredService<AlertRuleStore>();
        Rule rule = rules.List().Single(one => one.Id == ruleId);
        // The rule is edited in Rules: animals only, at all hours.
        host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            rules.Update(connection, transaction, rule with { Conditions = rule.Conditions with { Labels = new Pick<string>(["animal"], []) }, Schedule = null });
            return 0;
        });

        // A tab read before the edit sends the old labels and hours back unchanged: the save goes through, the rule keeps its edit.
        Dictionary<string, object> stale = JsonSerializer.Deserialize<Dictionary<string, object>>(first[0].GetRawText())!;
        using HttpResponseMessage staleSave = await host.Client.PutAsJsonAsync(GateZones, new object[] { stale });
        Assert.Equal(HttpStatusCode.OK, staleSave.StatusCode);
        Assert.Equal(["animal"], rules.List().Single(one => one.Id == ruleId).Conditions.Labels.Include);

        // The zones tab reads the rule's labels and schedule, and sends them back as it read them.
        JsonElement read = await JsonOf(await host.Client.GetAsync(GateZones));
        Assert.Equal(["animal"], read[0].GetProperty("labels").EnumerateArray().Select(label => label.GetString()));
        Assert.Equal(JsonValueKind.Null, read[0].GetProperty("schedule").ValueKind);
        object[] back = [.. read.EnumerateArray().Select(zone => (object)JsonSerializer.Deserialize<Dictionary<string, object>>(zone.GetRawText())!)];
        using HttpResponseMessage saved = await host.Client.PutAsJsonAsync(GateZones, back);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Rule after = rules.List().Single(one => one.Id == ruleId);
        Assert.Equal(["animal"], after.Conditions.Labels.Include);
        Assert.Null(after.Schedule);

        // Other labels or hours on that zone are refused, at the field, pointing to the rule.
        Dictionary<string, object> changed = JsonSerializer.Deserialize<Dictionary<string, object>>(read[0].GetRawText())!;
        changed["labels"] = PersonOnly;
        changed["schedule"] = Days;
        using HttpResponseMessage refused = await host.Client.PutAsJsonAsync(GateZones, new object[] { changed });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        JsonElement problem = await JsonOf(refused);
        Assert.Equal(
            ["zones[0].labels", "zones[0].schedule"],
            problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        Assert.Contains("Drive", problem.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(["animal"], rules.List().Single(one => one.Id == ruleId).Conditions.Labels.Include);
    }
}
