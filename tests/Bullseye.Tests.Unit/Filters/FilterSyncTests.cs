using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The old routes for one release (R9, F5a's ruling): <c>alert-rules*</c> and <c>feed-views*</c> keep their own tables, and each write also
/// writes the matching filter, its rules, or the subscription's pause.
/// </summary>
public sealed class FilterSyncTests
{
    private const string Rules = "api/v1/alert-rules";

    private static readonly string[] Push = ["push"];
    private static readonly string[] Person = ["person"];
    private static readonly string[] Car = ["car"];
    private static readonly string[] Gate = ["gate"];
    private static readonly string[] GateAndYard = ["gate", "yard"];

    private static object Rule(string name, string urgency = "critical", bool enabled = true, string camera = "gate") => new
    {
        name,
        enabled,
        conditions = new { cameras = new { include = new[] { camera } }, labels = new { include = Person } },
        trigger = new { kind = "enters" },
        urgency,
    };

    [Fact]
    public async Task A_rule_written_through_the_old_routes_is_its_filter_with_its_rules()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        FilterRuleStore rules = host.Services.GetRequiredService<FilterRuleStore>();
        AlertRuleStore alertRules = host.Services.GetRequiredService<AlertRuleStore>();

        string id = (await FiltersApiTests.JsonOf(await host.Client.PostAsJsonAsync(Rules, Rule("At the gate")))).GetProperty("id").GetString()!;
        Filter made = filters.Find(id)!;

        Assert.Equal(("At the gate", FilterVisibility.Public, 1), (made.Name, made.Visibility, made.Revision));
        Assert.Equal(FilterMigrationMap.WithFacts(alertRules.Find(id)!).ToJson(), made.Conditions!.ToJson());
        Assert.Equal(
            [(FilterRuleKinds.KeepFootage, true), (FilterRuleKinds.Urgency, true)],
            rules.Of(id).Select(rule => (rule.Kind, rule.On)).OrderBy(pair => pair.Kind, StringComparer.Ordinal));
        Assert.Equal(new UrgencyParams(NoticeLevel.Critical), rules.Of(id).Single(rule => rule.Kind == FilterRuleKinds.Urgency).Params);
        Assert.Equal(FilterRuleMigration.IdOf(id, FilterRuleKinds.Urgency), rules.Of(id).Single(rule => rule.Kind == FilterRuleKinds.Urgency).Id);

        // Renamed only: the revision stays; switched off: both rules off; a camera changed: the revision rises.
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}", Rule("Gate people", "normal"))).EnsureSuccessStatusCode();
        Assert.Equal(("Gate people", 1), (filters.Find(id)!.Name, filters.Find(id)!.Revision));
        Assert.Equal(new UrgencyParams(NoticeLevel.Normal), rules.Of(id).Single(rule => rule.Kind == FilterRuleKinds.Urgency).Params);
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}", Rule("Gate people", "normal", enabled: false))).EnsureSuccessStatusCode();
        Assert.All(rules.Of(id), rule => Assert.False(rule.On));
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}", Rule("Gate people", "normal", camera: "yard"))).EnsureSuccessStatusCode();
        Assert.Equal(2, filters.Find(id)!.Revision);
        Assert.Equal(2, rules.Of(id).Count);

        // F5b: the box has switched, so the new tables are the truth: the filters routes write the rule's filter and its rules like any other
        // (no 409 any more), and the old route reads them back; its own writes still sync.
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}", new { name = "Mine now", conditions = FiltersApiTests.Everything })).EnsureSuccessStatusCode();
        string priority = rules.Of(id).Single(rule => rule.Kind == FilterRuleKinds.Urgency).Id;
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}/rules/{priority}", new { @params = new { level = "urgent" }, on = true })).EnsureSuccessStatusCode();
        JsonElement read = (await FiltersApiTests.JsonOf(await host.Client.GetAsync(Rules))).EnumerateArray().Single(rule => rule.GetProperty("id").GetString() == id);
        Assert.Equal(("Mine now", "critical"), (read.GetProperty("name").GetString(), read.GetProperty("urgency").GetString()));
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}", Rule("Gate people again", "normal", camera: "yard"))).EnsureSuccessStatusCode();
        Assert.Equal("Gate people again", filters.Find(id)!.Name);

        // Deleted through the filters route, its old row goes with it: the old route no longer shows it, and nothing brings it back.
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/filters/{id}")).StatusCode);
        Assert.Null(filters.Find(id));
        Assert.Empty(rules.Of(id));
        Assert.Null(alertRules.Find(id));
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Rules}/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_view_written_through_the_old_routes_is_its_owners_private_filter()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement view = await FiltersApiTests.JsonOf(await vic.PostAsJsonAsync("api/v1/feed-views", new { name = "Gate cars", filter = new { cameras = new { include = Gate }, labels = new { include = Car } } }));
        string id = view.GetProperty("id").GetString()!;
        Filter made = filters.Find(id)!;

        Assert.Equal(("Gate cars", vicId, FilterVisibility.Private), (made.Name, made.OwnerUserId, made.Visibility));
        Assert.Contains(filters.Places(vicId), place => place.FilterId == id);
        (await vic.PutAsJsonAsync($"api/v1/feed-views/{id}", new { name = "Gate cars", filter = new { cameras = new { include = GateAndYard } } })).EnsureSuccessStatusCode();
        Assert.Equal(2, filters.Find(id)!.Revision);

        // F5b, the owner's ruling: once switched, a view with a rule or priority list becomes a filter without those lists, with a note that
        // says so (urgent events have their own lane); it is never pending again.
        string withRules = (await FiltersApiTests.JsonOf(await vic.PostAsJsonAsync("api/v1/feed-views", new { name = "Urgent", filter = new { priority = "urgent" } }))).GetProperty("id").GetString()!;
        Assert.Equal("Critical limit removed: critical events have their own lane.", filters.Find(withRules)!.Note);
        JsonElement listed = await FiltersApiTests.JsonOf(await vic.GetAsync($"api/v1/filters/{withRules}"));
        Assert.Equal("Critical limit removed: critical events have their own lane.", listed.GetProperty("note").GetString());
        using (Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<ControlDatabase>().Connect())
        {
            Assert.DoesNotContain(withRules, FilterMigration.PendingViews(connection, null));
        }

        // F5b: once switched, a view's filter may be deleted through the filters route, and its view goes with it.
        Assert.Equal(HttpStatusCode.NoContent, (await vic.DeleteAsync($"api/v1/filters/{id}")).StatusCode);
        Assert.Null(filters.Find(id));
        Assert.Null(host.Services.GetRequiredService<FeedViewStore>().Find(vicId, id));
        Assert.Equal(HttpStatusCode.NotFound, (await vic.DeleteAsync($"api/v1/feed-views/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_mute_pauses_only_the_users_own_subscription_and_never_turns_the_rules_off_an_admins_neither()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        string id = (await FiltersApiTests.JsonOf(await host.Client.PostAsJsonAsync(Rules, Rule("At the gate")))).GetProperty("id").GetString()!;
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        (await vic.PutAsJsonAsync($"api/v1/filters/{id}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"api/v1/filters/{id}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        FilterRuleStore rules = host.Services.GetRequiredService<FilterRuleStore>();
        Subscription Vics() => subscriptions.List(vicId, id).Single();
        Subscription Admins() => subscriptions.List(null, id).Single(subscription => subscription.UserId != vicId);

        (await vic.PutAsJsonAsync($"{Rules}/{id}/mute", new { minutes = 60 })).EnsureSuccessStatusCode();
        Assert.NotNull(Vics().PausedUntil);
        Assert.Null(Admins().PausedUntil);
        Assert.NotEmpty(rules.Of(id));
        Assert.All(rules.Of(id), rule => Assert.Null(rule.OffUntil));

        // A mute is notifications only, for everyone, admins included; priority and keep footage stay on.
        (await vic.DeleteAsync($"{Rules}/{id}/mute")).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"{Rules}/{id}/mute", new { minutes = 30 })).EnsureSuccessStatusCode();
        Assert.NotNull(Admins().PausedUntil);
        Assert.Null(Vics().PausedUntil);
        Assert.NotEmpty(rules.Of(id));
        Assert.All(rules.Of(id), rule => Assert.True(rule.On && rule.OffUntil is null));

        (await host.Client.DeleteAsync($"{Rules}/{id}/mute")).EnsureSuccessStatusCode();
        Assert.All(subscriptions.List(null, id), subscription => Assert.Null(subscription.PausedUntil));
    }

    [Fact]
    public async Task A_mute_of_the_built_in_rule_pauses_the_users_camera_event_subscriptions_as_F3_read_it()
    {
        // The built-in rule as it was until the camera alarms conversion (F8 item 7): held back here.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(ControlHost.CountedBox.Held);
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        string builtIn = host.Services.GetRequiredService<AlertRuleStore>().List().Single(rule => rule.Builtin == BuiltinRules.CameraEvents).Id;
        string cameraEvent = SystemFilters.IdOf(NotificationTriggers.All.First(SystemFilters.IsCameraEvent));
        string offline = SystemFilters.IdOf(NotificationTriggers.All.First(trigger => !SystemFilters.IsCameraEvent(trigger)));
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        foreach (string filter in new[] { cameraEvent, offline })
        {
            (await vic.PutAsJsonAsync($"api/v1/filters/{filter}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        }

        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        (await vic.PutAsJsonAsync($"{Rules}/{builtIn}/mute", new { minutes = 60 })).EnsureSuccessStatusCode();
        Assert.NotNull(subscriptions.List(vicId, cameraEvent).Single().PausedUntil);
        Assert.Null(subscriptions.List(vicId, offline).Single().PausedUntil);

        (await vic.DeleteAsync($"{Rules}/{builtIn}/mute")).EnsureSuccessStatusCode();
        Assert.Null(subscriptions.List(vicId, cameraEvent).Single().PausedUntil);
    }

    [Fact]
    public async Task A_rule_named_like_another_public_filter_is_saved_and_its_filter_gets_a_number()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        await FiltersApiTests.MakeAsync(host.Client, "Yard people", "public");

        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(Rules, Rule("Yard people", camera: "yard"));
        string id = (await FiltersApiTests.JsonOf(made)).GetProperty("id").GetString()!;

        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal("Yard people", host.Services.GetRequiredService<AlertRuleStore>().Find(id)!.Name);
        Assert.Equal("Yard people (2)", host.Services.GetRequiredService<FilterStore>().Find(id)!.Name);
    }

    [Fact]
    public async Task A_mute_never_shortens_a_pause_and_its_end_clears_only_the_pause_it_made()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        string id = (await FiltersApiTests.JsonOf(await host.Client.PostAsJsonAsync(Rules, Rule("At the gate")))).GetProperty("id").GetString()!;
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        DateTimeOffset far = host.Time.GetUtcNow().AddDays(3);
        (await vic.PutAsJsonAsync($"api/v1/filters/{id}/subscription", new { channels = Push, level = "normal", pausedUntil = far })).EnsureSuccessStatusCode();

        // A pause set through the subscription outlasts the mute: it stays, and the mute's end does not clear it.
        (await vic.PutAsJsonAsync($"{Rules}/{id}/mute", new { minutes = 60 })).EnsureSuccessStatusCode();
        Assert.Equal(far.ToUnixTimeMilliseconds(), subscriptions.List(vicId, id).Single().PausedUntil!.Value.ToUnixTimeMilliseconds());
        (await vic.DeleteAsync($"{Rules}/{id}/mute")).EnsureSuccessStatusCode();
        Assert.Equal(far.ToUnixTimeMilliseconds(), subscriptions.List(vicId, id).Single().PausedUntil!.Value.ToUnixTimeMilliseconds());

        // With no pause of its own, the mute pauses, and its end clears what it made.
        (await vic.PutAsJsonAsync($"api/v1/filters/{id}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        (await vic.PutAsJsonAsync($"{Rules}/{id}/mute", new { minutes = 60 })).EnsureSuccessStatusCode();
        Assert.NotNull(subscriptions.List(vicId, id).Single().PausedUntil);
        (await vic.DeleteAsync($"{Rules}/{id}/mute")).EnsureSuccessStatusCode();
        Assert.Null(subscriptions.List(vicId, id).Single().PausedUntil);
    }
}
