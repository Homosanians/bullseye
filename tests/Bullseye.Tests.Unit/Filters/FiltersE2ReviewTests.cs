using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.Filters.FiltersApiTests;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The E2 review's server points: a save without conditions keeps them, an admin's change keeps who set a subscription, and the list's reads.</summary>
public sealed class FiltersE2ReviewTests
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
        (await host.Client.PostAsJsonAsync($"{FiltersApiTests.Filters}/{door}/rules", new { kind = "urgency", @params = new { level = "critical" } })).EnsureSuccessStatusCode();
        (await host.Client.PutAsJsonAsync($"{FiltersApiTests.Filters}/{door}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();

        using HttpResponseMessage response = await host.Client.GetAsync($"{FiltersApiTests.Filters}/summary");
        JsonElement summary = await JsonOf(response);
        JsonElement row = summary.EnumerateArray().Single(one => one.GetProperty("filterId").GetString() == door);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(row.GetProperty("notifiesMe").GetBoolean());
        Assert.Equal(0, row.GetProperty("count").GetInt32());
        JsonElement priority = row.GetProperty("rules").EnumerateArray().Single();
        Assert.Equal(("urgency", true), (priority.GetProperty("kind").GetString(), priority.GetProperty("on").GetBoolean()));
        Assert.Equal("critical", priority.GetProperty("level").GetString());
        Assert.True(summary.GetArrayLength() <= FiltersApi.SummaryMaxFilters);
    }

    [Fact]
    public async Task A_readers_summary_carries_only_what_the_badges_need_never_a_rules_params_maker_or_times()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        (await host.Client.PostAsJsonAsync($"{FiltersApiTests.Filters}/{door}/rules", new { kind = "priority", @params = new { level = "urgent" } })).EnsureSuccessStatusCode();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement summary = await JsonOf(await vic.GetAsync($"{FiltersApiTests.Filters}/summary"));
        JsonElement rule = summary.EnumerateArray().Single(one => one.GetProperty("filterId").GetString() == door).GetProperty("rules").EnumerateArray().Single();

        Assert.Equal(["kind", "level", "offUntil", "on"], rule.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("urgency", "critical"), (rule.GetProperty("kind").GetString(), rule.GetProperty("level").GetString()));
    }

    [Fact]
    public async Task A_readers_summary_lists_their_own_and_public_filters_skips_the_hidden_and_counts_their_cameras_only()
    {
        await using ControlHostFixture host = await HostAsync();
        string everything = await MakeAsync(host.Client, "Everything", "public", FiltersApiTests.Everything);
        string hidden = await MakeAsync(host.Client, "Hidden", "public");
        string adminsOwn = await MakeAsync(host.Client, "Admin's own");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        string vicsOwn = await MakeAsync(vic, "Vic's own");
        (await vic.PutAsJsonAsync($"{FiltersApiTests.Filters}/places", new { places = new[] { new { filterId = hidden, pinned = false, hidden = true } } })).EnsureSuccessStatusCode();
        DateTimeOffset start = host.Time.GetUtcNow().AddHours(-1);
        host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
        {
            foreach ((string camera, int n) in new[] { ("gate", 1), ("yard", 2) })
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO events (id, source, kind, camera_id, severity, start_ms, end_ms, message, data, updated_ms)
                    VALUES ($id, 'onvif_profile_t', 'motion', $camera, 'info', $start, $start + 5000, 'fixture', json_object(), $start);
                    """;
                command.Parameters.AddWithValue("$id", EventIds.Prefix(start) + $"{n:x16}");
                command.Parameters.AddWithValue("$camera", camera);
                command.Parameters.AddWithValue("$start", start.ToUnixTimeMilliseconds());
                command.ExecuteNonQuery();
            }

            return 0;
        });

        JsonElement hers = await JsonOf(await vic.GetAsync($"{FiltersApiTests.Filters}/summary"));
        JsonElement admins = await JsonOf(await host.Client.GetAsync($"{FiltersApiTests.Filters}/summary"));
        string?[] listed = [.. hers.EnumerateArray().Select(one => one.GetProperty("filterId").GetString())];
        int CountOf(JsonElement summary) => summary.EnumerateArray().Single(one => one.GetProperty("filterId").GetString() == everything).GetProperty("count").GetInt32();

        Assert.Contains(vicsOwn, listed);
        Assert.DoesNotContain(adminsOwn, listed);
        Assert.DoesNotContain(hidden, listed);
        Assert.Equal((1, 2), (CountOf(hers), CountOf(admins)));
    }

    [Fact]
    public async Task A_non_admins_save_without_conditions_may_not_make_a_filter_public()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        string mine = await MakeAsync(vic, "Mine");

        using HttpResponseMessage refused = await vic.PutAsJsonAsync($"{FiltersApiTests.Filters}/{mine}", new { name = "Mine", visibility = "public" });

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("private", (await JsonOf(await vic.GetAsync($"{FiltersApiTests.Filters}/{mine}"))).GetProperty("visibility").GetString());
    }

    [Fact]
    public async Task An_admins_change_of_a_mandatory_subscription_keeps_it_mandatory()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        string adminId = (await JsonOf(await host.Client.GetAsync("api/v1/session"))).GetProperty("me").GetProperty("id").GetString()!;
        Assert.True(host.Services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            "sub-must", vicId, door, Push, NoticeLevel.Normal, null, null, SubscriptionSetBy.Admin, adminId, SubscriptionPolicy.Mandatory, null)));

        using HttpResponseMessage changed = await host.Client.PostAsJsonAsync("api/v1/subscriptions", new { userId = vicId, filterId = door, channels = Push, level = "critical" });
        JsonElement made = await JsonOf(changed);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal(("critical", "admin", "mandatory"), (made.GetProperty("level").GetString(), made.GetProperty("setBy").GetString(), made.GetProperty("policy").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.DeleteAsync($"{FiltersApiTests.Filters}/{door}/subscription")).StatusCode);
    }
}
