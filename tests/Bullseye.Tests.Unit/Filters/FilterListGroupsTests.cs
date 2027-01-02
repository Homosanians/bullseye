using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.ControlHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>
/// One grouping for every filter list: the list route gives each filter its group and the ordered groups; the core's
/// four; a group registered beside them (as a module's is, from its manifest) takes its place by order, then id.
/// </summary>
public sealed class FilterListGroupsTests
{
    private static readonly string[] CoreIds = ["system", "mine", "shared", "other"];

    private static Dictionary<string, string> GroupsByName(JsonElement list, string property) =>
        list.GetProperty(property).EnumerateArray()
            .ToDictionary(filter => filter.GetProperty("name").GetString()!, filter => filter.GetProperty("group").GetString()!, StringComparer.Ordinal);

    /// <summary>A module's group is there while the module is on.</summary>
    private static void SwitchTheListModulesOn(ControlHostFixture host) =>
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true, FaceRecognition = true });

    private static string[] GroupIds(JsonElement list) =>
        [.. list.GetProperty("groups").EnumerateArray().Select(group => group.GetProperty("id").GetString()!)];

    [Fact]
    public async Task Each_filter_says_its_group_for_an_admin_and_for_a_viewer()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);
        await FiltersApiTests.MakeAsync(vic, "My cars");
        await FiltersApiTests.MakeAsync(host.Client, "Door", "public");
        await FiltersApiTests.MakeAsync(host.Client, "Admin's own");

        JsonElement admin = await FiltersApiTests.JsonOf(await host.Client.GetAsync(FiltersApiTests.Filters));
        Dictionary<string, string> adminGroups = GroupsByName(admin, "filters");
        Assert.Equal("system", adminGroups["All events"]);
        Assert.Equal("system", adminGroups["Detections"]);
        Assert.Equal("shared", adminGroups["Camera alarms"]);
        Assert.Equal("shared", adminGroups["Bullseye detections, footage kept"]);
        Assert.Equal("shared", adminGroups["Door"]);
        Assert.Equal("mine", adminGroups["Admin's own"]);
        Assert.Equal("other", GroupsByName(admin, "others")["My cars"]);
        // The box's own built-ins (camera offline and the rest) are System too.
        Assert.All(
            admin.GetProperty("filters").EnumerateArray().Where(filter => filter.GetProperty("builtIn").GetString()?.StartsWith("system:", StringComparison.Ordinal) == true),
            filter => Assert.Equal("system", filter.GetProperty("group").GetString()));

        JsonElement viewer = await FiltersApiTests.JsonOf(await vic.GetAsync(FiltersApiTests.Filters));
        Dictionary<string, string> vicGroups = GroupsByName(viewer, "filters");
        Assert.Equal("mine", vicGroups["My cars"]);
        Assert.Equal("shared", vicGroups["Door"]);
        Assert.Equal("system", vicGroups["All events"]);
        Assert.DoesNotContain("Admin's own", vicGroups.Keys);
    }

    [Fact]
    public async Task The_list_gives_the_groups_in_their_order_with_their_labels()
    {
        await using ControlHostFixture host = await FiltersApiTests.HostAsync();
        SwitchTheListModulesOn(host);

        JsonElement list = await FiltersApiTests.JsonOf(await host.Client.GetAsync(FiltersApiTests.Filters));

        // The modules' groups come from their manifests, between Shared and Other people's.
        Assert.Equal(["system", "mine", "shared", "faces", "plates", "other"], GroupIds(list));
        Assert.Equal(
            ["System", "Mine", "Shared", "Face lists", "Plate lists", "Other people's"],
            list.GetProperty("groups").EnumerateArray().Select(group => group.GetProperty("label").GetString()!));
        int[] orders = [.. list.GetProperty("groups").EnumerateArray().Select(group => group.GetProperty("order").GetInt32())];
        Assert.Equal(orders.Order(), orders);
    }

    [Fact]
    public async Task A_group_registered_beside_the_cores_takes_its_place_by_order_then_id()
    {
        // Test-only registrations beside the modules' own: two at the same order, between Mine and Shared.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services =>
        {
            services.AddSingleton(new FilterListGroup("assigned", "Assigned to me", 150));
            services.AddSingleton(new FilterListGroup("archive", "Archive", 150));
        });
        MediaLinkTests.AddCamera(host, "gate");
        SwitchTheListModulesOn(host);
        await host.SignInAsync();

        JsonElement list = await FiltersApiTests.JsonOf(await host.Client.GetAsync(FiltersApiTests.Filters));

        Assert.Equal(["system", "mine", "archive", "assigned", "shared", "faces", "plates", "other"], GroupIds(list));
    }

    [Fact]
    public void The_registry_orders_by_order_then_id_whatever_order_they_come_in()
    {
        var groups = new FilterListGroups([new FilterListGroup("zeta", "Zeta", 400), new FilterListGroup("assigned", "Assigned to me", 150), new FilterListGroup("archive", "Archive", 150)]);

        Assert.Equal(["system", "mine", "archive", "assigned", "shared", "other", "zeta"], groups.Ordered.Select(group => group.Id));
    }

    [Fact]
    public void A_group_id_taken_twice_refuses_the_start()
    {
        Assert.Throws<InvalidOperationException>(() => new FilterListGroups([new FilterListGroup("mine", "Also mine", 500)]));
        Assert.Throws<InvalidOperationException>(() => new FilterListGroups([new FilterListGroup("x", "X", 1), new FilterListGroup("x", "Y", 2)]));
        Assert.Throws<InvalidOperationException>(() => new FilterListGroups([new FilterListGroup("blank", " ", 1)]));
    }

    [Theory]
    [InlineData("module:7")]
    [InlineData("module:07")]
    public void The_filter_of_an_added_module_that_is_not_known_is_never_Shared(string owner)
    {
        var filter = new Filter("f", "Door opened", null, FilterVisibility.Public, null, null, 1, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch) { Module = owner };

        Assert.Equal(owner, new FilterListGroups([]).GroupOf(filter, "ann"));
    }

    [Fact]
    public void The_core_names_no_module()
    {
        Assert.Equal(CoreIds, new FilterListGroups([]).Ordered.Select(group => group.Id));
    }
}
