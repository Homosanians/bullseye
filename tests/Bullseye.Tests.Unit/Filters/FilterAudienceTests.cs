using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;
using static Bullseye.Tests.Unit.Filters.FiltersApiTests;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A public filter's audience: "everyone" includes the users
/// made later, each given the admin's subscription (may leave) once the box has switched; chosen users are only those ticked; a user who left
/// stays out, through other users' arrivals and the audience set again.
/// </summary>
public sealed class FilterAudienceTests
{
    private static readonly string[] Push = ["push"];

    private static string Audience(string filterId) => $"{FiltersApiTests.Filters}/{filterId}/audience";

    private static string NewUser(ControlHostFixture host, string name) =>
        host.Services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password")).Id;

    [Fact]
    public async Task A_user_made_after_notify_everyone_gets_the_admins_subscription_to_it()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        string door = await MakeAsync(host.Client, "Door", "public");

        using HttpResponseMessage set = await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "important" });
        JsonElement audience = await JsonOf(await host.Client.GetAsync(Audience(door)));
        string nia = NewUser(host, "nia");

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal("everyone", audience.GetProperty("audience").GetString());
        Subscription given = host.Services.GetRequiredService<SubscriptionStore>().Of(nia, door)!;
        Assert.Equal((SubscriptionSetBy.Admin, SubscriptionPolicy.MayLeave, NoticeLevel.Important), (given.SetBy, given.Policy, given.Level));
        // A subscription's channels are deprecated: stored as every channel, the user's level decides.
        Assert.Equal(["push", "email"], given.Channels);
        JsonElement listed = (await JsonOf(await host.Client.GetAsync($"{FiltersApiTests.Filters}/summary"))).EnumerateArray().Single(one => one.GetProperty("filterId").GetString() == door);
        Assert.True(listed.GetProperty("notifiesEveryone").GetBoolean());
        IReadOnlyList<StoredAudit> rows = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(rows, row => row.Action == AuditActions.SubscriptionChanged && row.Description == "admin set the filter Door to notify everyone, including people added later." && row.Target == door);
    }

    [Fact]
    public async Task A_user_made_after_a_chosen_audience_gets_nothing()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();

        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "chosen" })).EnsureSuccessStatusCode();
        string nia = NewUser(host, "nia");

        Assert.Equal("chosen", (await JsonOf(await host.Client.GetAsync(Audience(door)))).GetProperty("audience").GetString());
        Assert.Null(host.Services.GetRequiredService<SubscriptionStore>().Of(nia, door));
    }

    [Fact]
    public async Task A_user_who_left_stays_out_through_another_users_arrival_and_the_audience_set_again()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        Assert.NotNull(subscriptions.Of(vicId, door));

        Assert.Equal(HttpStatusCode.NoContent, (await vic.DeleteAsync($"{FiltersApiTests.Filters}/{door}/subscription")).StatusCode);
        NewUser(host, "nia");
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();

        Assert.Null(subscriptions.Of(vicId, door));
    }

    [Fact]
    public async Task Only_an_admin_sets_an_audience_and_only_on_a_public_filter()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        string mine = await MakeAsync(host.Client, "Mine");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PutAsJsonAsync(Audience(mine), new { audience = "everyone", channels = Push })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "all" })).StatusCode);
    }

    [Fact]
    public async Task A_filter_that_leaves_public_loses_its_audience_and_back_public_joins_no_one_by_itself()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        void Visibility(string to) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = to == "private"
                ? $"UPDATE filters SET visibility = 'private', owner_user_id = (SELECT id FROM users LIMIT 1) WHERE id = '{door}';"
                : $"UPDATE filters SET visibility = 'public', owner_user_id = NULL WHERE id = '{door}';";
            return command.ExecuteNonQuery();
        });

        // The routes keep a public filter public; whatever path makes it private takes its audience away.
        Visibility("private");
        Assert.DoesNotContain(door, subscriptions.EveryoneFilterIds());
        Assert.Null(subscriptions.AudienceOf(door));
        Visibility("public");
        string nia = NewUser(host, "nia");

        Assert.Null(subscriptions.Of(nia, door));
        Assert.DoesNotContain(door, subscriptions.EveryoneFilterIds());
    }

    [Fact]
    public async Task A_role_change_never_gives_back_a_subscription_an_admin_took_away()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        string nia = NewUser(host, "nia");
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        string given = subscriptions.Of(nia, door)!.Id;
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/subscriptions/{given}")).StatusCode);

        host.Services.GetRequiredService<AccountStore>().UpdateUser(nia, new UserChange(Role: Role.Editor));

        Assert.Null(subscriptions.Of(nia, door));
    }

    [Fact]
    public async Task Only_leaving_an_everyone_subscription_is_remembered_never_leaving_ones_own()
    {
        await using ControlHostFixture host = await HostAsync();
        string door = await MakeAsync(host.Client, "Door", "public");
        string yard = await MakeAsync(host.Client, "Yard", "public");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        string vicId = await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        // Her own subscription to Yard, left; then Yard notifies everyone: she is given it.
        (await vic.PutAsJsonAsync($"{FiltersApiTests.Filters}/{yard}/subscription", new { channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await vic.DeleteAsync($"{FiltersApiTests.Filters}/{yard}/subscription")).StatusCode);
        (await host.Client.PutAsJsonAsync(Audience(yard), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        SubscriptionStore subscriptions = host.Services.GetRequiredService<SubscriptionStore>();
        Assert.NotNull(subscriptions.Of(vicId, yard));

        // Door's everyone subscription, left: remembered, never given again.
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await vic.DeleteAsync($"{FiltersApiTests.Filters}/{door}/subscription")).StatusCode);
        (await host.Client.PutAsJsonAsync(Audience(door), new { audience = "everyone", channels = Push, level = "normal" })).EnsureSuccessStatusCode();
        Assert.Null(subscriptions.Of(vicId, door));
    }
}
