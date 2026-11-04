using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The alert rule routes (1d Task 15b) against the in-memory host: who reads and writes rules, what is refused, and the audit.</summary>
public sealed class AlertRulesApiTests
{
    private const string Rules = "api/v1/alert-rules";

    private static readonly string[] PersonOnly = ["person"];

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

    private static string[] ErrorPaths(JsonElement problem) =>
        [.. problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()!)];

    private static object PeopleAtTheGate(string name = "People at the gate") => new
    {
        name,
        conditions = new { cameras = new { include = new[] { "gate" } }, labels = new { include = new[] { "person" } } },
        trigger = new { kind = "enters" },
        priority = "urgent",
    };

    [Fact]
    public async Task Only_an_admin_writes_rules()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        using HttpResponseMessage refused = await vic.PostAsJsonAsync(Rules, PeopleAtTheGate());
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(Rules, PeopleAtTheGate());

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        JsonElement rule = await JsonOf(made);
        string id = rule.GetProperty("id").GetString()!;
        Assert.Equal(("People at the gate", true, false, "urgent"), (rule.GetProperty("name").GetString(), rule.GetProperty("enabled").GetBoolean(),
            rule.GetProperty("push").GetBoolean(), rule.GetProperty("priority").GetString()));

        // Anyone signed in lists the rules: the matrix and the feed need their names.
        JsonElement listed = await JsonOf(await vic.GetAsync(Rules));
        Assert.Contains("People at the gate", listed.EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PutAsJsonAsync($"{Rules}/{id}", PeopleAtTheGate("Renamed"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.DeleteAsync($"{Rules}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PutAsJsonAsync($"{Rules}/order", new { ids = new[] { id } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PostAsJsonAsync($"{Rules}/preview", PeopleAtTheGate())).StatusCode);
        Assert.Equal("People at the gate", host.Services.GetRequiredService<AlertRuleStore>().Find(id)!.Name);

        using HttpResponseMessage renamed = await host.Client.PutAsJsonAsync($"{Rules}/{id}", PeopleAtTheGate("Renamed"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Rules}/{id}")).StatusCode);
        Assert.Null(host.Services.GetRequiredService<AlertRuleStore>().Find(id));
    }

    [Fact]
    public async Task A_rule_naming_a_camera_the_user_may_not_see_counts_it_and_never_names_it()
    {
        await using ControlHostFixture host = await HostAsync();
        object both = new { name = "Both", conditions = new { cameras = new { include = new[] { "gate", "yard" } } } };
        Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync(Rules, both)).StatusCode);
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement rule = (await JsonOf(await vic.GetAsync(Rules))).EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Both");

        Assert.Equal(["gate"], rule.GetProperty("conditions").GetProperty("cameras").GetProperty("include").EnumerateArray().Select(camera => camera.GetString()));
        Assert.Equal(1, rule.GetProperty("hiddenCameras").GetInt32());
        Assert.DoesNotContain("yard", rule.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_rule_names_its_field()
    {
        await using ControlHostFixture host = await HostAsync();
        Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync(Rules, PeopleAtTheGate())).StatusCode);
        object wrong = new
        {
            name = "PEOPLE AT THE GATE",
            trigger = new { kind = "stays", staysSeconds = 3 },
            minScore = 1.5,
            priority = "loud",
            schedule = new[] { "1" },
            conditions = new { zones = new { include = new[] { new { name = "Gate", id = "z-1" } } } },
        };

        using HttpResponseMessage response = await host.Client.PostAsJsonAsync(Rules, wrong);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            ["conditions.zones.include[0]", "minScore", "name", "priority", "schedule", "trigger.staysSeconds"],
            ErrorPaths(await JsonOf(response)).Order(StringComparer.Ordinal));
        Assert.Single(host.Services.GetRequiredService<AlertRuleStore>().List(), rule => rule.Builtin is null);
    }

    [Fact]
    public async Task The_built_in_rule_can_be_switched_off_but_not_deleted()
    {
        await using ControlHostFixture host = await HostAsync();
        JsonElement builtin = (await JsonOf(await host.Client.GetAsync(Rules))).EnumerateArray()
            .Single(item => item.GetProperty("builtin").ValueKind == JsonValueKind.String);
        string id = builtin.GetProperty("id").GetString()!;
        Dictionary<string, JsonElement> sent = builtin.Deserialize<Dictionary<string, JsonElement>>()!;
        sent["enabled"] = JsonSerializer.SerializeToElement(false);

        using HttpResponseMessage switched = await host.Client.PutAsJsonAsync($"{Rules}/{id}", sent);
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{Rules}/{id}");
        sent["conditions"] = JsonSerializer.SerializeToElement(new { labels = new { include = PersonOnly } });
        using HttpResponseMessage narrowed = await host.Client.PutAsJsonAsync($"{Rules}/{id}", sent);

        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, narrowed.StatusCode);
        Assert.Equal(["conditions"], ErrorPaths(await JsonOf(narrowed)));
        AlertRule kept = host.Services.GetRequiredService<AlertRuleStore>().Find(id)!;
        Assert.Equal((BuiltinRules.CameraEvents, false), (kept.Builtin, kept.Enabled));
    }

    [Fact]
    public async Task The_order_puts_every_rule_in_its_place()
    {
        await using ControlHostFixture host = await HostAsync();
        string first = (await JsonOf(await host.Client.PostAsJsonAsync(Rules, PeopleAtTheGate("First")))).GetProperty("id").GetString()!;
        string second = (await JsonOf(await host.Client.PostAsJsonAsync(Rules, PeopleAtTheGate("Second")))).GetProperty("id").GetString()!;
        string[] ids = [.. host.Services.GetRequiredService<AlertRuleStore>().List().Select(rule => rule.Id)];
        string[] reordered = [second, .. ids.Where(id => id != second)];

        using HttpResponseMessage missing = await host.Client.PutAsJsonAsync($"{Rules}/order", new { ids = new[] { second, first } });
        using HttpResponseMessage ordered = await host.Client.PutAsJsonAsync($"{Rules}/order", new { ids = reordered });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ordered.StatusCode);
        Assert.Equal(reordered, host.Services.GetRequiredService<AlertRuleStore>().List().Select(rule => rule.Id));
    }

    [Fact]
    public async Task Every_rule_change_and_every_arm_is_audited()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);

        string id = (await JsonOf(await host.Client.PostAsJsonAsync(Rules, PeopleAtTheGate()))).GetProperty("id").GetString()!;
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}", PeopleAtTheGate("At the gate"))).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"{Rules}/order", new { ids = host.Services.GetRequiredService<AlertRuleStore>().List().Select(rule => rule.Id).Reverse() })).EnsureSuccessStatusCode();
        (await host.Client.DeleteAsync($"{Rules}/{id}")).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync("api/v1/armed", new { armed = false })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync("api/v1/armed", new { armed = true })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync("api/v1/armed", new { schedule = Enumerable.Repeat(new string('1', 24), 7) })).EnsureSuccessStatusCode();
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.Equal(
            [
                "admin created the alert rule People at the gate.",
                "admin changed the alert rule At the gate.",
                "admin changed the order of the alert rules.",
                "admin deleted the alert rule At the gate.",
            ],
            rows.Where(row => row.Action == AuditActions.AlertRuleChanged).Select(row => row.Description));
        Assert.Equal(
            ["admin disarmed the box.", "admin armed the box.", "admin changed the arming schedule."],
            rows.Where(row => row.Action == AuditActions.ArmedChanged).Select(row => row.Description));
    }

    [Fact]
    public async Task Anyone_with_live_on_a_camera_arms_and_only_an_admin_sets_the_schedule()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        await ScopedUser.LiveOnly("nina").SignInAsync(host, nobody);

        Assert.True((await JsonOf(await ben.GetAsync("api/v1/armed"))).GetProperty("armed").GetBoolean());
        using HttpResponseMessage disarmed = await ben.PutAsJsonAsync("api/v1/armed", new { armed = false });
        using HttpResponseMessage outside = await nobody.PutAsJsonAsync("api/v1/armed", new { armed = true });
        using HttpResponseMessage schedule = await ben.PutAsJsonAsync("api/v1/armed", new { schedule = Enumerable.Repeat(new string('1', 24), 7) });

        Assert.Equal(HttpStatusCode.OK, disarmed.StatusCode);
        Assert.False((await JsonOf(disarmed)).GetProperty("armed").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, outside.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, schedule.StatusCode);
        Assert.False((await JsonOf(await host.Client.GetAsync("api/v1/armed"))).GetProperty("armed").GetBoolean());
    }
}
