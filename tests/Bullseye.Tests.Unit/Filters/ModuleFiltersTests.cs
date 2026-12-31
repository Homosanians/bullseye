using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Tier2;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// The filters a module makes for its lists are the module's own: they say so, sit in the group its manifest declares, share no names with
/// people's filters, and are renamed and deleted through their list alone.
/// </summary>
public sealed class ModuleFiltersTests
{
    private const string Filters = FiltersApiTests.Filters;
    private const string PlateLists = "api/v1/plates/lists";

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await FiltersApiTests.HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true, FaceRecognition = true });
        return host;
    }

    private static async Task<(string List, string Filter)> PlateListAsync(ControlHostFixture host, string name)
    {
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(PlateLists, new { name });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        JsonElement list = await FiltersApiTests.JsonOf(made);
        return (list.GetProperty("id").GetString()!, list.GetProperty("ruleId").GetString()!);
    }

    /// <summary>A face list as the faces module makes it, whether or not the module may be switched on here.</summary>
    private static string FaceList(ControlHostFixture host, string name) =>
        host.Services.GetRequiredService<ListStore>().Create("faces", name, born: (connection, transaction, list) => ListFilters.Make(connection, transaction, list, null, []))!.RuleId!;

    private static async Task<JsonElement> FilterAsync(ControlHostFixture host, string id) =>
        await FiltersApiTests.JsonOf(await host.Client.GetAsync($"{Filters}/{id}"));

    private static string? Text(JsonElement filter, string property) => filter.TryGetProperty(property, out JsonElement value) ? value.GetString() : null;

    private static void Run(ControlHostFixture host, string sql) => host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command.ExecuteNonQuery();
    });

    private static object OnList(string list) => new { version = 1, all = new object[] { new { kind = "list_match", lists = new[] { list } } } };

    [Fact]
    public async Task A_lists_filter_says_its_module_and_sits_in_the_modules_group()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string plates) = await PlateListAsync(host, "Banned");
        string faces = FaceList(host, "Family");
        string person = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");

        JsonElement[] filters = [.. (await FiltersApiTests.JsonOf(await host.Client.GetAsync(Filters))).GetProperty("filters").EnumerateArray()];
        (string?, string?) Of(string id) => filters.Where(filter => Text(filter, "id") == id).Select(filter => (Text(filter, "module"), Text(filter, "group"))).Single();

        Assert.Equal(("plates", "plates"), Of(plates));
        Assert.Equal(("faces", "faces"), Of(faces));
        Assert.Equal((null, "shared"), Of(person));
        Assert.Equal((null, "system"), Of(BuiltInFilters.AllEventsId));
    }

    [Fact]
    public async Task A_filter_of_a_module_this_build_does_not_have_is_listed_under_Shared()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string filter) = await PlateListAsync(host, "Banned");
        Run(host, $"UPDATE filters SET module = 'gone' WHERE id = '{filter}';");

        JsonElement read = await FilterAsync(host, filter);

        Assert.Equal(("gone", "shared"), (Text(read, "module"), Text(read, "group")));
    }

    [Fact]
    public async Task A_list_made_before_lists_had_filters_gets_one_that_says_its_module()
    {
        await using ControlHostFixture host = await HostAsync();
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        IdentityList old = lists.Create("faces", "Family")!;

        Assert.Equal(1, host.Services.GetRequiredService<ListFilterBackfill>().Run());

        Assert.Equal("faces", Text(await FilterAsync(host, lists.Get(old.Id)!.RuleId!), "module"));
    }

    [Fact]
    public async Task One_name_may_be_a_persons_filter_and_each_modules_filter_at_once()
    {
        await using ControlHostFixture host = await HostAsync();
        await FiltersApiTests.MakeAsync(host.Client, "Family", "public");

        (_, string plates) = await PlateListAsync(host, "Family");
        string faces = FaceList(host, "Family");
        // The other way round: a module's name does not stand in a person's way.
        await PlateListAsync(host, "Staff");
        await FiltersApiTests.MakeAsync(host.Client, "Staff", "public");
        // People's public filters still share one space.
        using HttpResponseMessage twice = await host.Client.PostAsJsonAsync(Filters, new { name = "family", visibility = "public", conditions = FiltersApiTests.Everything });

        Assert.Equal("Family", Text(await FilterAsync(host, plates), "name"));
        Assert.Equal("Family", Text(await FilterAsync(host, faces), "name"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, twice.StatusCode);
        Assert.Equal(["name"], FiltersApiTests.ErrorPaths(await FiltersApiTests.JsonOf(twice)));
    }

    [Fact]
    public async Task Two_lists_of_a_module_that_differ_in_case_alone_both_get_a_filter_and_the_second_takes_a_number()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string first) = await PlateListAsync(host, "Family");
        (string list, string second) = await PlateListAsync(host, "family");

        Assert.Equal(("Family", "family 2"), (Text(await FilterAsync(host, first), "name"), Text(await FilterAsync(host, second), "name")));

        // A rename of the list renames the filter, number and all.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{PlateLists}/{list}", new { name = "Visitors" })).StatusCode);
        Assert.Equal("Visitors", Text(await FilterAsync(host, second), "name"));
    }

    [Fact]
    public async Task A_name_that_gave_way_to_a_persons_filter_before_stays_until_the_list_is_saved()
    {
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Family");
        Run(host, $"UPDATE filters SET name = 'Family 2' WHERE id = '{filter}';");

        Assert.Equal("Family 2", Text(await FilterAsync(host, filter), "name"));

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{PlateLists}/{list}", new { name = "Family" })).StatusCode);
        Assert.Equal("Family", Text(await FilterAsync(host, filter), "name"));
    }

    [Fact]
    public async Task Renaming_a_modules_filter_is_refused_and_changing_its_conditions_is_not()
    {
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Banned");
        object narrowed = new { version = 1, all = new object[] { new { kind = "list_match", lists = new[] { list } }, new { kind = "camera", include = new[] { "gate" }, leaveOut = Array.Empty<string>() } } };

        using HttpResponseMessage renamed = await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Mine now", conditions = OnList(list) });
        using HttpResponseMessage changed = await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions = narrowed });

        Assert.Equal(HttpStatusCode.Conflict, renamed.StatusCode);
        JsonElement problem = await FiltersApiTests.JsonOf(renamed);
        Assert.Equal("urn:bullseye:problem:module-filter", Text(problem, "type"));
        Assert.Contains("list", Text(problem, "detail"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        JsonElement after = await FiltersApiTests.JsonOf(changed);
        Assert.Equal(("Banned", "plates", 2), (Text(after, "name"), Text(after, "module"), after.GetProperty("conditions").GetProperty("all").GetArrayLength()));
    }

    [Fact]
    public async Task A_lists_own_filter_never_lets_go_of_its_list()
    {
        // Without it the list would look followed and tell no one.
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Banned");
        (string other, _) = await PlateListAsync(host, "VIP");

        using HttpResponseMessage emptied = await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions = new { version = 1, all = Array.Empty<object>() } });
        using HttpResponseMessage swapped = await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions = OnList(other) });

        Assert.Equal((HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity), (emptied.StatusCode, swapped.StatusCode));
        Assert.Equal("conditions", (await FiltersApiTests.JsonOf(swapped)).GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Contains(list, (await FilterAsync(host, filter)).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lists_own_filter_takes_no_second_list_beside_its_own()
    {
        // Both would have to match, and a read is of one module: with a face list beside it, the plate list would tell no one.
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Banned");
        string faces = host.Services.GetRequiredService<ListStore>().Create("faces", "Staff")!.Id;
        object two = new { version = 1, all = new object[] { new { kind = "list_match", lists = new[] { list } }, new { kind = "list_match", lists = new[] { faces } } } };

        using HttpResponseMessage beside = await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions = two });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, beside.StatusCode);
        Assert.Equal("conditions", (await FiltersApiTests.JsonOf(beside)).GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.DoesNotContain(faces, (await FilterAsync(host, filter)).GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lists_own_filter_names_no_list_but_its_own_wherever_it_stands(bool inGroup)
    {
        // Its name is the list's: what it tells of must be that list.
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Banned");
        string other = host.Services.GetRequiredService<ListStore>().Create("plates", "VIP")!.Id;
        object own = new { kind = "list_match", lists = inGroup ? new[] { list } : [list, other] };
        object group = new { kind = "any_of", groups = new[] { new object[] { new { kind = "list_match", lists = new[] { other } } } } };
        object conditions = new { version = 1, all = inGroup ? new[] { own, group } : [own] };

        using HttpResponseMessage refused = await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.DoesNotContain(other, (await FilterAsync(host, filter)).GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lists_own_filter_that_holds_another_list_from_before_can_still_be_changed_and_let_go_of_it()
    {
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Banned");
        string other = host.Services.GetRequiredService<ListStore>().Create("plates", "VIP")!.Id;
        Run(host, $"UPDATE filters SET conditions = '{new FilterConditions([new ListMatchCondition([list, other])]).ToJson()}' WHERE id = '{filter}';");

        object narrowed = new { version = 1, all = new object[] { new { kind = "list_match", lists = new[] { list, other } }, new { kind = "mode", include = new[] { "away" } } } };
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions = narrowed })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Banned", conditions = OnList(list) })).StatusCode);
    }

    [Fact]
    public async Task A_modules_filter_still_takes_a_subscription_an_audience_and_a_rule()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string filter) = await PlateListAsync(host, "Banned");
        string[] push = ["push"];

        using HttpResponseMessage subscribed = await host.Client.PutAsJsonAsync($"{Filters}/{filter}/subscription", new { channels = push, level = "normal" });
        using HttpResponseMessage audience = await host.Client.PutAsJsonAsync($"{Filters}/{filter}/audience", new { audience = "everyone", channels = push, level = "normal" });
        using HttpResponseMessage rule = await host.Client.PostAsJsonAsync($"{Filters}/{filter}/rules", new { kind = "urgency", @params = new { level = "critical" } });

        Assert.True(subscribed.IsSuccessStatusCode);
        Assert.True(audience.IsSuccessStatusCode);
        Assert.True(rule.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Deleting_a_modules_filter_is_refused_and_deleting_its_list_takes_it_and_only_it()
    {
        await using ControlHostFixture host = await HostAsync();
        (string list, string filter) = await PlateListAsync(host, "Banned");
        (_, string other) = await PlateListAsync(host, "Staff");
        string person = await FiltersApiTests.MakeAsync(host.Client, "Banned", "public");
        string faces = FaceList(host, "Banned");

        using HttpResponseMessage refused = await host.Client.DeleteAsync($"{Filters}/{filter}");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:bullseye:problem:module-filter", Text(await FiltersApiTests.JsonOf(refused), "type"));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Filters}/{filter}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{PlateLists}/{list}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"{Filters}/{filter}")).StatusCode);
        foreach (string kept in new[] { other, person, faces })
        {
            Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"{Filters}/{kept}")).StatusCode);
        }
    }

    [Fact]
    public async Task Someone_who_may_not_write_a_public_filter_is_told_that_and_not_about_the_list()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string filter) = await PlateListAsync(host, "Banned");
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        Assert.Equal(HttpStatusCode.Forbidden, (await vic.PutAsJsonAsync($"{Filters}/{filter}", new { name = "Mine now" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await vic.DeleteAsync($"{Filters}/{filter}")).StatusCode);
    }

    [Fact]
    public async Task A_filter_a_person_makes_is_theirs_whatever_the_request_says()
    {
        await using ControlHostFixture host = await HostAsync();
        (string list, _) = await PlateListAsync(host, "Banned");

        // A copy of the list's filter, asking to be the module's.
        using HttpResponseMessage asked = await host.Client.PostAsJsonAsync(Filters, new { name = "Banned", visibility = "public", module = "plates", conditions = OnList(list) });
        string copy = asked.StatusCode == HttpStatusCode.Created
            ? Text(await FiltersApiTests.JsonOf(asked), "id")!
            : await FiltersApiTests.MakeAsync(host.Client, "Banned", "public", OnList(list));

        JsonElement read = await FilterAsync(host, copy);
        Assert.Equal((null, "shared"), (Text(read, "module"), Text(read, "group")));
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync($"{Filters}/{copy}", new { name = "Mine now" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"{Filters}/{copy}")).StatusCode);
    }

    private static void SwitchPlates(ControlHostFixture host, bool on) =>
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = on });

    private static async Task<JsonElement> ReadAsync(ControlHostFixture host, string address) =>
        await FiltersApiTests.JsonOf(await host.Client.GetAsync(address));

    private static string[] Ids(JsonElement rows, string property) => [.. rows.EnumerateArray().Select(row => Text(row, property)!)];

    [Fact]
    public async Task A_module_that_is_off_shows_none_of_its_filters_and_no_group_and_has_them_back_when_it_is_on()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string plates) = await PlateListAsync(host, "Banned");
        string person = await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        async Task<(bool Listed, bool Group, bool Counted, bool Mine)> ShownAsync()
        {
            JsonElement list = await ReadAsync(host, Filters);
            Assert.Contains(person, Ids(list.GetProperty("filters"), "id"));
            return (
                Ids(list.GetProperty("filters"), "id").Contains(plates),
                Ids(list.GetProperty("groups"), "id").Contains("plates"),
                (await host.Client.GetStringAsync($"{Filters}/summary")).Contains(plates, StringComparison.Ordinal),
                Ids(await ReadAsync(host, "api/v1/subscriptions/mine"), "filterId").Contains(plates));
        }

        Assert.Equal((true, true, true, true), await ShownAsync());

        SwitchPlates(host, false);
        Assert.Equal((false, false, false, false), await ShownAsync());

        SwitchPlates(host, true);
        Assert.Equal((true, true, true, true), await ShownAsync());
    }

    [Fact]
    public async Task A_module_that_is_off_is_not_said_to_notify_about_a_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        (_, string plates) = await PlateListAsync(host, "Banned");
        async Task<bool> NotifiesAsync() => (await host.Client.GetStringAsync($"{Filters}/notifying?camera=gate")).Contains(plates, StringComparison.Ordinal);
        Assert.True(await NotifiesAsync());

        SwitchPlates(host, false);

        Assert.False(await NotifiesAsync());
    }

    [Fact]
    public async Task A_group_leads_to_the_page_its_modules_lists_are_on()
    {
        await using ControlHostFixture host = await HostAsync();

        JsonElement[] groups = [.. (await ReadAsync(host, Filters)).GetProperty("groups").EnumerateArray()];

        Assert.Equal("/plates/lists", Text(groups.Single(group => Text(group, "id") == "plates"), "route"));
        Assert.Null(Text(groups.Single(group => Text(group, "id") == "shared"), "route"));
    }
}
