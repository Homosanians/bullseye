using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Notifications;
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
        // The old rules routes with the built-in camera events rule, as until the camera alarms conversion (F8 item 7): held back here.
        ControlHostFixture host = await ControlHostFixture.StartAsync(CountedBox.Held);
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
        urgency = "critical",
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
        Assert.Equal(("People at the gate", true, false, "critical"), (rule.GetProperty("name").GetString(), rule.GetProperty("enabled").GetBoolean(),
            rule.GetProperty("push").GetBoolean(), rule.GetProperty("urgency").GetString()));
        Assert.False(rule.TryGetProperty("priority", out _));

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
    public async Task A_cached_app_s_priority_is_still_read_for_one_release_and_never_answered()
    {
        // Priority (normal or urgent) is the urgency's old name; urgent is critical, and the new name wins when both come.
        await using ControlHostFixture host = await HostAsync();
        object old = new { name = "Old app", trigger = new { kind = "enters" }, priority = "urgent" };
        object both = new { name = "Both names", trigger = new { kind = "enters" }, priority = "urgent", urgency = "normal" };

        JsonElement made = await JsonOf(await host.Client.PostAsJsonAsync(Rules, old));
        JsonElement second = await JsonOf(await host.Client.PostAsJsonAsync(Rules, both));
        using HttpResponseMessage wrong = await host.Client.PostAsJsonAsync(Rules, new { name = "Wrong", priority = "loud" });

        Assert.Equal(("critical", "normal"), (made.GetProperty("urgency").GetString(), second.GetProperty("urgency").GetString()));
        Assert.False(made.TryGetProperty("priority", out _));
        Assert.Equal(NoticeLevel.Critical, host.Services.GetRequiredService<AlertRuleStore>().Find(made.GetProperty("id").GetString()!)!.Urgency);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
        Assert.Equal(["priority"], ErrorPaths(await JsonOf(wrong)));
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
            urgency = "loud",
            schedule = new[] { "1" },
            conditions = new { zones = new { include = new[] { new { name = "Gate", id = "z-1" } } } },
        };

        using HttpResponseMessage response = await host.Client.PostAsJsonAsync(Rules, wrong);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(
            ["conditions.zones.include[0]", "minScore", "name", "schedule", "trigger.staysSeconds", "urgency"],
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
    public async Task Every_rule_change_is_audited_and_nothing_writes_an_arm_any_more()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);

        string id = (await JsonOf(await host.Client.PostAsJsonAsync(Rules, PeopleAtTheGate()))).GetProperty("id").GetString()!;
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}", PeopleAtTheGate("At the gate"))).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"{Rules}/order", new { ids = host.Services.GetRequiredService<AlertRuleStore>().List().Select(rule => rule.Id).Reverse() })).EnsureSuccessStatusCode();
        (await host.Client.DeleteAsync($"{Rules}/{id}")).EnsureSuccessStatusCode();
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);

        Assert.Equal(
            [
                "admin created the alert rule People at the gate.",
                "admin changed the alert rule At the gate.",
                "admin changed the order of the alert rules.",
                "admin deleted the alert rule At the gate.",
            ],
            rows.Where(row => row.Action == AuditActions.AlertRuleChanged).Select(row => row.Description));
        Assert.DoesNotContain(rows, row => row.Action == AuditActions.ArmedChanged);
    }
}
