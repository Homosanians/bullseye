using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Api;
using Bullseye.Tests.Unit.ControlHost;
using static Bullseye.Tests.Unit.Filters.FiltersApiTests;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The E2 review's server points: a save without conditions keeps them, an admin's change keeps who set a subscription, and the list's reads.</summary>
public sealed class FiltersReviewTests
{
    private static readonly string[] Push = ["push"];

    [Fact]
    public async Task A_save_that_leaves_the_conditions_out_keeps_the_stored_ones_and_their_revision()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public", Cameras("gate"));
        JsonElement before = await JsonOf(await host.Client.GetAsync($"{FiltersApiTests.Filters}/{door}"));

        using HttpResponseMessage renamed = await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}", new { name = "Front door" });
        JsonElement after = await JsonOf(renamed);

        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Front door", after.GetProperty("name").GetString());
        Assert.Equal(before.GetProperty("conditions").GetRawText(), after.GetProperty("conditions").GetRawText());
        Assert.Equal(before.GetProperty("revision").GetInt32(), after.GetProperty("revision").GetInt32());
    }

    [Fact]
    public async Task An_admins_change_of_a_users_own_subscription_keeps_it_theirs()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        (await vic.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();

        using HttpResponseMessage changed = await host.Client.PostAsJsonAsync("api/v1/subscriptions", new { userId = vicId, filterId = door, channels = Push, level = "critical" });
        JsonElement made = await JsonOf(changed);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("critical", made.GetProperty("level").GetString());
        Assert.Equal(("self", "may_leave"), (made.GetProperty("setBy").GetString(), made.GetProperty("policy").GetString()));
        Assert.Equal(JsonValueKind.Null, made.GetProperty("setByUserId").ValueKind);
    }

    [Fact]
    public async Task My_subscriptions_are_one_read_mine_only()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        string yard = await MakeAsync(host.Client, "Yard", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        (await vic.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{yard}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();

        JsonElement mine = await JsonOf(await vic.GetAsync("api/v1/subscriptions/mine"));

        // Hers, and her system notices (migrated for every user); never the admin's.
        string?[] filters = [.. mine.EnumerateArray().Select(one => one.GetProperty("filterId").GetString())];
        Assert.Contains(door, filters);
        Assert.DoesNotContain(yard, filters);
        Assert.All(mine.EnumerateArray(), one => Assert.Equal(mine[0].GetProperty("userId").GetString(), one.GetProperty("userId").GetString()));
    }

    [Fact]
    public async Task The_lists_summary_says_each_filters_rules_notify_and_count_in_one_read()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        (await host.Client.PostAsJsonAsync($"{FiltersApiTests.Filters}/{door}/rules", new { kind = "priority", @params = new { level = "urgent" } })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();

        using HttpResponseMessage response = await host.Client.GetAsync($"{FiltersApiTests.Filters}/summary");
        JsonElement summary = await JsonOf(response);
        JsonElement row = summary.EnumerateArray().Single(one => one.GetProperty("filterId").GetString() == door);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(row.GetProperty("notifiesMe").GetBoolean());
        Assert.Equal(0, row.GetProperty("count").GetInt32());
        JsonElement priority = row.GetProperty("rules").EnumerateArray().Single();
        Assert.Equal(("priority", true), (priority.GetProperty("kind").GetString(), priority.GetProperty("on").GetBoolean()));
        Assert.Equal("urgent", priority.GetProperty("params").GetProperty("level").GetString());
        Assert.True(summary.GetArrayLength() <= FiltersApi.SummaryMaxFilters);
    }
}
