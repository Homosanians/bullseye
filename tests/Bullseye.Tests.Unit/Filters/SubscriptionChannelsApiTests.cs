using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// A subscription's channels: left out, it follows its level's channels in Settings; a list is a visible override that keeps
/// at least one channel. A save keeps the stored quiet hours, so a quiet hours move that failed can still run.
/// </summary>
public sealed class SubscriptionChannelsApiTests
{
    private static readonly string[] EmailOnly = ["email"];
    private static readonly string[] None = [];

    [Fact]
    public async Task A_subscription_with_no_channels_follows_its_level_and_a_list_is_an_override()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        string sub = $"{FiltersApiTests.Filters}/{door}/subscription";

        JsonElement follows = await FiltersApiTests.JsonOf(await host.Client.PutAsJsonAsync(sub, new { level = "important" }));
        Assert.True(follows.GetProperty("followsLevel").GetBoolean());

        // A following subscription's stored channels are not data: none are written (its level's are read when needed).
        Assert.Empty(follows.GetProperty("channels").EnumerateArray());

        JsonElement custom = await FiltersApiTests.JsonOf(await host.Client.PutAsJsonAsync(sub, new { level = "critical", channels = EmailOnly }));
        Assert.False(custom.GetProperty("followsLevel").GetBoolean());
        Assert.Equal(["email"], custom.GetProperty("channels").EnumerateArray().Select(channel => channel.GetString()));

        using HttpResponseMessage empty = await host.Client.PutAsJsonAsync(sub, new { level = "critical", channels = None });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty.StatusCode);
    }

    [Fact]
    public async Task A_save_keeps_the_stored_quiet_hours()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        string door = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        string sub = $"{FiltersApiTests.Filters}/{door}/subscription";
        JsonElement made = await FiltersApiTests.JsonOf(await host.Client.PutAsJsonAsync(sub, new { level = "normal" }));
        SubscriptionStore store = host.Services.GetRequiredService<SubscriptionStore>();
        Subscription stored = store.Find(made.GetProperty("id").GetString()!)!;
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat(new string('1', 24), 7)], out WeekSchedule? quiet));
        Assert.NotNull(store.Put(stored with { QuietHours = quiet }).Subscription);

        using HttpResponseMessage saved = await host.Client.PutAsJsonAsync(sub, new { level = "important" });

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(quiet.Days, store.Find(stored.Id)!.QuietHours!.Days);
    }
}
