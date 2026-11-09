using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The users' own views of the Alerts feed (1d Task 15d): saved filters, without admin rights.</summary>
public sealed class FeedViewStoreTests
{
    private const string Views = "api/v1/feed-views";

    private static UserRecord AddUser(ControlHostFixture host, string name) => host.Services.GetRequiredService<AccountStore>().CreateUser(
        new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

    private static FeedFilter Street => new(RuleConditions.Any with { Zones = new Pick<ZonePick>([ZonePick.ByName("Street")], []) }, Pick.Any<string>(), null);

    [Fact]
    public async Task A_view_is_the_user_s_own_and_goes_with_the_user()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        FeedViewStore views = host.Services.GetRequiredService<FeedViewStore>();
        UserRecord vic = AddUser(host, "vic");
        (FeedView? made, FeedViewRefusal refusal) = views.Add(vic.Id, "Street", Street);
        Assert.Equal(FeedViewRefusal.None, refusal);

        // The admin's own list holds nothing of Vic's, and the admin cannot change or delete it.
        Assert.Empty(JsonDocument.Parse(await host.Client.GetStringAsync(Views)).RootElement.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync($"{Views}/{made!.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PutAsJsonAsync($"{Views}/{made.Id}", new { name = "Mine" })).StatusCode);
        Assert.Equal([ZonePick.ByName("Street")], views.Find(vic.Id, made.Id)!.Filter.Conditions.Zones.Include);

        host.Services.GetRequiredService<AccountStore>().DeleteUser(vic.Id);

        Assert.Empty(views.List(vic.Id));
    }

    [Fact]
    public async Task A_21st_view_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        for (int n = 0; n < FeedViewStore.MaxViews; n++)
        {
            Assert.Equal(HttpStatusCode.Created, (await host.Client.PostAsJsonAsync(Views, new { name = $"View {n}" })).StatusCode);
        }

        using HttpResponseMessage refused = await host.Client.PostAsJsonAsync(Views, new { name = "One more" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("name", JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_name_is_unique_among_the_user_s_views_whatever_the_case_and_the_order_is_theirs()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        using HttpResponseMessage first = await host.Client.PostAsJsonAsync(Views, new { name = "Street", filter = new { zones = new { leaveOut = new[] { new { name = "Street" } } }, urgency = "critical" } });
        using HttpResponseMessage second = await host.Client.PostAsJsonAsync(Views, new { name = "Gate" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Views, new { name = "STREET" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Views, new { name = "Bad", filter = new { urgency = "loud" } })).StatusCode);
        // A cached app of before a project decision still sends priority for one release; the answer says urgency only.
        JsonElement old = JsonDocument.Parse(await (await host.Client.PostAsJsonAsync(Views, new { name = "Old", filter = new { priority = "urgent" } })).Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("critical", old.GetProperty("filter").GetProperty("urgency").GetString());
        Assert.False(old.GetProperty("filter").TryGetProperty("priority", out _));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync(Views, new { name = "Old bad", filter = new { priority = "loud" } })).StatusCode);
        (await host.Client.DeleteAsync($"{Views}/{old.GetProperty("id").GetString()}")).EnsureSuccessStatusCode();
        string a = JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
        string b = JsonDocument.Parse(await second.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;

        using HttpResponseMessage ordered = await host.Client.PutAsJsonAsync($"{Views}/order", new { ids = new[] { b, a } });

        JsonElement list = JsonDocument.Parse(await ordered.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(["Gate", "Street"], list.EnumerateArray().Select(view => view.GetProperty("name").GetString()));
        JsonElement street = list[1].GetProperty("filter");
        Assert.Equal(("Street", "critical"), (street.GetProperty("zones").GetProperty("leaveOut")[0].GetProperty("name").GetString(), street.GetProperty("urgency").GetString()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PutAsJsonAsync($"{Views}/order", new { ids = new[] { a } })).StatusCode);
    }
}
