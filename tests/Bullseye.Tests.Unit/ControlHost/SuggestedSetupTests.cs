using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>POST /api/v1/modes/suggested</c> (modes plan, Task 5; owner's O3): Set up as suggested makes two ordinary public filters, "Perimeter at
/// night" (Home, 22:00 to 07:00, the places the admin picks) and "Any person" (Away, a person, a <c>keep_footage</c> rule), subscribes only the
/// admin who ran it, and sets automatic autotrack per mode only where no value is set. It runs only when asked, and a second run makes nothing.
/// </summary>
public sealed class SuggestedSetupTests
{
    private const string Suggested = "api/v1/modes/suggested";
    private const string Night = "111111100000000000000011";
    private static readonly string[] GateAndYard = ["gate", "yard"];
    private static readonly string[] GateOnly = ["gate"];
    private static readonly string[] Porch = ["porch"];

    private static void AddCameras(ControlHostFixture host)
    {
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        foreach ((string id, string name, string address) in new[] { ("gate", "Gate", "192.0.2.10"), ("yard", "Yard", "192.0.2.11") })
        {
            cameras.Add(
                new CameraRecord(id, name, "CameraSim", "H264 Dual", address, null, null, null, host.Time.GetUtcNow()),
                new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://{address}/main"), new Uri($"rtsp://{address}/sub")));
        }

        ZonePoint[] square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate",
            [new Zone("zone-fence", "Fence", ZoneKind.Zone, square, ["person"], null, null, "zone-1")]));
    }

    /// <summary>The Yard on its whole picture, and the Gate in its Fence zone.</summary>
    private static readonly object Pick = new { whole = new[] { "yard" }, zoned = new Dictionary<string, string[]> { ["gate"] = ["zone-fence"] } };

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        AddCameras(host);
        return host;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> RunAsync(HttpClient client, object? pick = null) =>
        await UsersApiTests.ReadAsync(await client.PostAsJsonAsync(Suggested, pick ?? Pick));

    private static string[] Ids(JsonElement body) => [.. body.GetProperty("filterIds").EnumerateArray().Select(id => id.GetString()!)];

    private static Filter Named(ControlHostFixture host, string name) =>
        host.Services.GetRequiredService<FilterStore>().All().Single(filter => filter.Name == name);

    private static async Task<HttpClient> ViewerAsync(ControlHostFixture host)
    {
        await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "Vera",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient client = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(client, "Vera");
        return client;
    }

    [Fact]
    public async Task MakesTwoEditableFilters()
    {
        await using ControlHostFixture host = await StartAsync();

        (HttpStatusCode status, JsonElement body) = await RunAsync(host.Client);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("already").GetBoolean());
        Filter perimeter = Named(host, "Perimeter at night");
        Filter person = Named(host, "Any person");
        Assert.Equal([perimeter.Id, person.Id], Ids(body));
        foreach (Filter made in new[] { perimeter, person })
        {
            Assert.Equal(FilterVisibility.Public, made.Visibility);
            Assert.Null(made.BuiltIn);
            Assert.Null(made.OwnerUserId);
        }

        // Home, every night from 22:00 to 07:00, and the places as the filter editor writes them: the Yard's whole picture OR the Gate in its Fence.
        IReadOnlyList<FilterCondition> night = perimeter.Conditions!.All;
        Assert.Equal(["home"], Assert.Single(night.OfType<ModeCondition>()).Modes.Include);
        Assert.All(Assert.Single(night.OfType<TimeCondition>()).Hours.Days, day => Assert.Equal(Night, day));
        AnyOfCondition places = Assert.Single(night.OfType<AnyOfCondition>());
        Assert.Equal(2, places.Groups.Count);
        Assert.Equal(["yard"], Assert.IsType<CameraCondition>(Assert.Single(places.Groups[0])).Cameras.Include);
        Assert.Equal(["gate"], places.Groups[1].OfType<CameraCondition>().Single().Cameras.Include);
        Assert.Equal("zone-fence", places.Groups[1].OfType<ZoneCondition>().Single().Zones.Include.Single().Id);
        Assert.DoesNotContain(night, condition => condition is ZoneCondition or LabelCondition);

        IReadOnlyList<FilterCondition> away = person.Conditions!.All;
        Assert.Equal(["away"], Assert.Single(away.OfType<ModeCondition>()).Modes.Include);
        Assert.Equal(["person"], Assert.Single(away.OfType<LabelCondition>()).Labels.Include);
        Assert.Equal(2, away.Count);

        // Ordinary filters: the admin renames one and deletes the other.
        using HttpResponseMessage renamed = await host.Client.PutAsJsonAsync($"api/v1/filters/{perimeter.Id}", new
        {
            name = "Fence at night",
            visibility = "public",
            conditions = JsonDocument.Parse(perimeter.Conditions.ToJson()).RootElement,
        });
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"api/v1/filters/{person.Id}");
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.True(deleted.IsSuccessStatusCode, deleted.StatusCode.ToString());
        Assert.Null(host.Services.GetRequiredService<FilterStore>().Find(person.Id));
    }

    [Fact]
    public async Task A_pick_of_whole_pictures_only_is_one_camera_condition()
    {
        await using ControlHostFixture host = await StartAsync();

        (HttpStatusCode status, _) = await RunAsync(host.Client, new { whole = GateAndYard, zoned = new Dictionary<string, string[]>() });

        Assert.Equal(HttpStatusCode.OK, status);
        IReadOnlyList<FilterCondition> night = Named(host, "Perimeter at night").Conditions!.All;
        Assert.Equal(["gate", "yard"], Assert.Single(night.OfType<CameraCondition>()).Cameras.Include);
        Assert.DoesNotContain(night, condition => condition is AnyOfCondition);
    }

    [Fact]
    public async Task SubscribesOnlyTheCaller()
    {
        await using ControlHostFixture host = await StartAsync();
        await ViewerAsync(host);
        IReadOnlyList<Subscription> before = host.Services.GetRequiredService<SubscriptionStore>().All();

        (_, JsonElement body) = await RunAsync(host.Client);

        Subscription[] made = [.. host.Services.GetRequiredService<SubscriptionStore>().All().Where(subscription => !before.Any(old => old.Id == subscription.Id))];
        Assert.Equal(2, made.Length);
        Assert.Equal(Ids(body).Order(StringComparer.Ordinal), made.Select(subscription => subscription.FilterId).Order(StringComparer.Ordinal));
        string admin = Assert.Single(made.Select(subscription => subscription.UserId).Distinct());
        Assert.Equal(admin, Named(host, "Any person").CreatedBy);
        Assert.All(made, subscription =>
        {
            // Following its level's channels in the admin's own Settings, at the filter's urgency, theirs to leave.
            Assert.True(subscription.FollowsLevel);
            Assert.Equal(0, subscription.Nudge);
            Assert.False(subscription.NudgeKept);
            Assert.Equal(SubscriptionSetBy.Self, subscription.SetBy);
            Assert.Equal(SubscriptionPolicy.MayLeave, subscription.Policy);
        });
    }

    [Fact]
    public async Task AnyPersonKeepsFootage()
    {
        await using ControlHostFixture host = await StartAsync();

        await RunAsync(host.Client);

        IReadOnlyList<FilterRule> rules = host.Services.GetRequiredService<FilterRuleStore>().All();
        FilterRule keep = Assert.Single(rules, rule => rule.FilterId == Named(host, "Any person").Id);
        Assert.Equal(FilterRuleKinds.KeepFootage, keep.Kind);
        Assert.True(keep.On);
        Assert.DoesNotContain(rules, rule => rule.FilterId == Named(host, "Perimeter at night").Id);
    }

    [Fact]
    public async Task SecondRunMakesNothing()
    {
        await using ControlHostFixture host = await StartAsync();
        (_, JsonElement first) = await RunAsync(host.Client);
        int filters = host.Services.GetRequiredService<FilterStore>().All().Count;
        int subscriptions = host.Services.GetRequiredService<SubscriptionStore>().All().Count;

        // A second press with another pick: the filters there are found, and the pick is not used.
        (HttpStatusCode status, JsonElement second) = await RunAsync(host.Client, new { whole = GateOnly, zoned = new Dictionary<string, string[]>() });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(second.GetProperty("already").GetBoolean());
        Assert.Equal(Ids(first), Ids(second));
        Assert.Equal(filters, host.Services.GetRequiredService<FilterStore>().All().Count);
        Assert.Equal(subscriptions, host.Services.GetRequiredService<SubscriptionStore>().All().Count);
    }

    /// <summary>Writes a filter through the filters route, as the editor saves it: a name and conditions.</summary>
    private static async Task PutAsync(ControlHostFixture host, string id, string name, FilterConditions conditions)
    {
        using HttpResponseMessage saved = await host.Client.PutAsJsonAsync($"api/v1/filters/{id}", new
        {
            name,
            visibility = "public",
            conditions = JsonDocument.Parse(conditions.ToJson()).RootElement,
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    [Fact]
    public async Task Edited_places_and_hours_are_found_again()
    {
        await using ControlHostFixture host = await StartAsync();
        (_, JsonElement first) = await RunAsync(host.Client);
        string[] ids = Ids(first);
        int filters = host.Services.GetRequiredService<FilterStore>().All().Count;

        // The perimeter moved to the Gate's whole picture, and the night now starts at 23:00.
        Assert.True(WeekSchedule.TryParse([.. Enumerable.Repeat("111111100000000000000001", 7)], out WeekSchedule? later));
        await PutAsync(host, ids[0], "Perimeter at night", new FilterConditions(
            [new ModeCondition(Bullseye.Control.Domain.Alerts.Pick.Only("home")), new TimeCondition(later), new CameraCondition(Bullseye.Control.Domain.Alerts.Pick.Only("gate"))]));

        (_, JsonElement second) = await RunAsync(host.Client);

        Assert.True(second.GetProperty("already").GetBoolean());
        Assert.Equal(ids, Ids(second));
        Assert.Equal(filters, host.Services.GetRequiredService<FilterStore>().All().Count);
    }

    [Fact]
    public async Task Renamed_filters_are_found_again()
    {
        await using ControlHostFixture host = await StartAsync();
        (_, JsonElement first) = await RunAsync(host.Client);
        string[] ids = Ids(first);
        int filters = host.Services.GetRequiredService<FilterStore>().All().Count;
        await PutAsync(host, ids[0], "Fence at night", Named(host, "Perimeter at night").Conditions!);
        await PutAsync(host, ids[1], "Someone while we are out", Named(host, "Any person").Conditions!);

        (_, JsonElement second) = await RunAsync(host.Client);

        Assert.True(second.GetProperty("already").GetBoolean());
        Assert.Equal(ids, Ids(second));
        Assert.Equal(filters, host.Services.GetRequiredService<FilterStore>().All().Count);
    }

    [Fact]
    public async Task A_filter_that_notifies_no_one_is_not_taken_for_the_suggested_one()
    {
        await using ControlHostFixture host = await StartAsync();
        // Home and a time, as a feed filter of the admin's own, with no one notified.
        using HttpResponseMessage feed = await host.Client.PostAsJsonAsync("api/v1/filters", new
        {
            name = "Night feed",
            visibility = "public",
            conditions = JsonDocument.Parse(new FilterConditions([new ModeCondition(Bullseye.Control.Domain.Alerts.Pick.Only("home")), new TimeCondition(SuggestedSetup.NightHours)]).ToJson()).RootElement,
        });
        Assert.Equal(HttpStatusCode.Created, feed.StatusCode);

        (_, JsonElement made) = await RunAsync(host.Client);

        Assert.False(made.GetProperty("already").GetBoolean());
        Assert.Equal(Named(host, "Perimeter at night").Id, Ids(made)[0]);
    }

    [Fact]
    public void The_night_passes_at_three_and_not_at_noon_on_the_servers_clock()
    {
        // The server's zone, not UTC: Berlin is an hour or two ahead of UTC.
        TimeZoneInfo berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var context = new FilterContext([], berlin);
        TimeCondition night = SuggestedSetup.Perimeter(new SuggestedPlaces(["yard"], new Dictionary<string, IReadOnlyList<string>>()))
            .All.OfType<TimeCondition>().Single();
        FilterEvent At(int hour) => new("e", "yard", "server_analytics", "person",
            new DateTimeOffset(2026, 11, 25, hour, 0, 0, berlin.GetUtcOffset(new DateTime(2026, 11, 25))), []);

        Assert.True(night.Passes(At(3), context));
        Assert.True(night.Passes(At(22), context));
        Assert.False(night.Passes(At(12), context));
        Assert.False(night.Passes(At(7), context));
    }

    [Fact]
    public async Task A_deleted_filter_is_made_again_and_the_other_kept()
    {
        await using ControlHostFixture host = await StartAsync();
        (_, JsonElement first) = await RunAsync(host.Client);
        string[] ids = Ids(first);
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"api/v1/filters/{ids[1]}");
        Assert.True(deleted.IsSuccessStatusCode);

        // Only Any person is missing: no perimeter is asked for.
        (HttpStatusCode status, JsonElement second) = await RunAsync(host.Client, new { whole = Array.Empty<string>(), zoned = new Dictionary<string, string[]>() });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(second.GetProperty("already").GetBoolean());
        Assert.Equal(ids[0], Ids(second)[0]);
        Assert.NotEqual(ids[1], Ids(second)[1]);
        Assert.Single(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Name == "Perimeter at night");
    }

    [Fact]
    public async Task A_name_taken_by_another_filter_gets_a_number_and_is_found_again()
    {
        await using ControlHostFixture host = await StartAsync();
        using HttpResponseMessage mine = await host.Client.PostAsJsonAsync("api/v1/filters", new
        {
            name = "Any person",
            visibility = "public",
            conditions = JsonDocument.Parse("""{"version":1,"all":[{"kind":"label","include":["person"],"leaveOut":[]}]}""").RootElement,
        });
        Assert.Equal(HttpStatusCode.Created, mine.StatusCode);

        (_, JsonElement first) = await RunAsync(host.Client);
        (_, JsonElement second) = await RunAsync(host.Client);

        Assert.Equal("Any person (2)", host.Services.GetRequiredService<FilterStore>().Find(Ids(first)[1])!.Name);
        Assert.True(second.GetProperty("already").GetBoolean());
        Assert.Equal(Ids(first), Ids(second));
    }

    [Fact]
    public async Task KeepsExistingModeValues()
    {
        await using ControlHostFixture host = await StartAsync();
        ModeStore modes = host.Services.GetRequiredService<ModeStore>();
        modes.SaveLayer(BuiltInModes.Away, new SettingsLayer { AutotrackEnabled = false });

        await RunAsync(host.Client);

        // Home had no value and is set off; Away's own value stays.
        Assert.False(modes.Layer(BuiltInModes.Home)!.AutotrackEnabled);
        Assert.False(modes.Layer(BuiltInModes.Away)!.AutotrackEnabled);
    }

    [Fact]
    public async Task Sets_automatic_autotrack_per_mode_where_no_value_is_set()
    {
        await using ControlHostFixture host = await StartAsync();

        await RunAsync(host.Client);

        ModeStore modes = host.Services.GetRequiredService<ModeStore>();
        Assert.False(modes.Layer(BuiltInModes.Home)!.AutotrackEnabled);
        Assert.True(modes.Layer(BuiltInModes.Away)!.AutotrackEnabled);
    }

    [Fact]
    public async Task NeedsZones()
    {
        await using ControlHostFixture host = await StartAsync();

        (HttpStatusCode empty, JsonElement problem) = await RunAsync(host.Client, new { whole = Array.Empty<string>(), zoned = new Dictionary<string, string[]>() });
        (HttpStatusCode unknownCamera, _) = await RunAsync(host.Client, new { whole = Porch, zoned = new Dictionary<string, string[]>() });
        (HttpStatusCode otherZone, _) = await RunAsync(host.Client, new { whole = Array.Empty<string>(), zoned = new Dictionary<string, string[]> { ["yard"] = ["zone-fence"] } });
        (HttpStatusCode noZone, _) = await RunAsync(host.Client, new { whole = Array.Empty<string>(), zoned = new Dictionary<string, string[]> { ["gate"] = Array.Empty<string>() } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, empty);
        Assert.Equal("whole", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknownCamera);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, otherZone);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noZone);
        Assert.DoesNotContain(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Name is "Perimeter at night" or "Any person");
        Assert.Null(host.Services.GetRequiredService<ModeStore>().Layer(BuiltInModes.Home));
    }

    [Fact]
    public async Task NotByItself()
    {
        await using ControlHostFixture host = await StartAsync();

        // The first start and its migrations have run: nothing suggested is there until an admin asks.
        Assert.DoesNotContain(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Name is "Perimeter at night" or "Any person");
        Assert.Null(host.Services.GetRequiredService<ModeStore>().Layer(BuiltInModes.Home));
        Assert.Null(host.Services.GetRequiredService<ModeStore>().Layer(BuiltInModes.Away));
    }

    [Fact]
    public async Task Only_an_admin_may_run_it()
    {
        await using ControlHostFixture host = await StartAsync();
        HttpClient vera = await ViewerAsync(host);

        (HttpStatusCode status, _) = await RunAsync(vera);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.DoesNotContain(host.Services.GetRequiredService<FilterStore>().All(), filter => filter.Name is "Perimeter at night" or "Any person");
    }
}
