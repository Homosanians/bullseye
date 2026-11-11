using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Permissions layer 1 on the box: the cases feature and a module's (plates, through its manifest's userAccess) decide
/// who may look and who may change, the users API reads and writes the levels, and the session tells the app.
/// </summary>
public sealed class FeatureAccessApiTests
{
    private static readonly IReadOnlyDictionary<string, FeatureLevel> NoPlates = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.None };

    private static readonly IReadOnlyDictionary<string, FeatureLevel> ManagesPlates = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.Manage };

    private static Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null) =>
        CasesApiTests.SendAsync(client, method, path, body);

    [Fact]
    public async Task A_view_only_user_opens_every_case_but_cannot_make_change_or_delete_one()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        string admins = await CasesApiTests.MakeCaseAsync(host.Client, "Admin's case");
        (HttpClient vic, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);

        (HttpStatusCode listed, JsonElement list) = await SendAsync(vic, HttpMethod.Get, "cases");
        (HttpStatusCode opened, JsonElement view) = await SendAsync(vic, HttpMethod.Get, $"cases/{admins}");
        (HttpStatusCode made, _) = await SendAsync(vic, HttpMethod.Post, "cases", new { title = "Mine" });
        (HttpStatusCode changed, _) = await SendAsync(vic, HttpMethod.Patch, $"cases/{admins}", new { title = "x" });
        (HttpStatusCode clipped, _) = await SendAsync(vic, HttpMethod.Post, $"cases/{admins}/clips", CasesApiTests.Clip("gate", 0, 5));
        (HttpStatusCode shared, _) = await SendAsync(vic, HttpMethod.Post, $"cases/{admins}/shares", new { expiresIn = "1d", maxViewers = 1 });
        (HttpStatusCode deleted, _) = await SendAsync(vic, HttpMethod.Delete, $"cases/{admins}");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (listed, opened));
        Assert.Equal([admins], list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        Assert.False(list.GetProperty("items")[0].GetProperty("canDelete").GetBoolean());
        Assert.Equal((false, false), (view.GetProperty("canEdit").GetBoolean(), view.GetProperty("canDelete").GetBoolean()));
        Assert.All([made, changed, clipped, shared, deleted], status => Assert.Equal(HttpStatusCode.Forbidden, status));
        Assert.NotNull(host.Services.GetRequiredService<CaseStore>().Find(admins));
    }

    [Fact]
    public async Task The_creator_deletes_their_own_case_and_another_manager_changes_it_but_cannot_delete_it()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        (HttpClient vic, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate").ManagingCases(), 41);
        (HttpClient eve, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("eve", "gate").ManagingCases(), 42);
        string vics = await CasesApiTests.MakeCaseAsync(vic, "Vic's case");
        string other = await CasesApiTests.MakeCaseAsync(vic, "Vic's other case");

        (HttpStatusCode eveChanges, JsonElement eveView) = await SendAsync(eve, HttpMethod.Patch, $"cases/{vics}", new { summary = "Seen by Eve." });
        (HttpStatusCode eveDeletes, JsonElement problem) = await SendAsync(eve, HttpMethod.Delete, $"cases/{vics}");
        (_, JsonElement vicView) = await SendAsync(vic, HttpMethod.Get, $"cases/{vics}");
        (HttpStatusCode vicDeletes, _) = await SendAsync(vic, HttpMethod.Delete, $"cases/{vics}");
        (HttpStatusCode adminDeletes, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{other}");

        Assert.Equal(HttpStatusCode.OK, eveChanges);
        Assert.Equal((true, false), (eveView.GetProperty("canEdit").GetBoolean(), eveView.GetProperty("canDelete").GetBoolean()));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (eveDeletes, problem.GetProperty("type").GetString()));
        Assert.True(vicView.GetProperty("canDelete").GetBoolean());
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NoContent), (vicDeletes, adminDeletes));
        Assert.Null(host.Services.GetRequiredService<CaseStore>().Find(vics));
    }

    [Fact]
    public async Task A_case_whose_creator_was_deleted_is_deleted_by_an_admin_only()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate").ManagingCases(), 41);
        (HttpClient eve, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("eve", "gate").ManagingCases(), 42);
        string vics = await CasesApiTests.MakeCaseAsync(vic, "Vic's case");
        Assert.True(host.Services.GetRequiredService<AccountStore>().DeleteUser(vicId));

        (HttpStatusCode eveDeletes, _) = await SendAsync(eve, HttpMethod.Delete, $"cases/{vics}");
        (HttpStatusCode adminDeletes, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{vics}");

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.NoContent), (eveDeletes, adminDeletes));
    }

    [Fact]
    public async Task Plates_lists_are_read_from_view_and_written_from_manage()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        (HttpClient none, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("nora", "gate", "yard") with { Features = NoPlates }, 41);
        (HttpClient viewer, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 42);
        (HttpClient manager, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("max", "gate") with { Features = ManagesPlates }, 43);

        (HttpStatusCode noneLists, _) = await SendAsync(none, HttpMethod.Get, "plates/lists");
        (HttpStatusCode noneVehicles, _) = await SendAsync(none, HttpMethod.Get, "plates/vehicles");
        (HttpStatusCode noneReads, _) = await SendAsync(none, HttpMethod.Get, "plates/reads");
        (HttpStatusCode viewerWrites, _) = await SendAsync(viewer, HttpMethod.Post, "plates/lists", new { name = "Blacklist" });
        (HttpStatusCode managerWrites, JsonElement made) = await SendAsync(manager, HttpMethod.Post, "plates/lists", new { name = "Blacklist" });
        (HttpStatusCode viewerLists, JsonElement seen) = await SendAsync(viewer, HttpMethod.Get, "plates/lists");
        (HttpStatusCode managerLists, JsonElement managed) = await SendAsync(manager, HttpMethod.Get, "plates/lists");

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (noneLists, noneVehicles, noneReads));
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Created), (viewerWrites, managerWrites));
        Assert.Equal("Blacklist", made.GetProperty("name").GetString());

        // A viewer who sees every camera reads the lists; a manager reads what they change, whatever their cameras.
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (viewerLists, managerLists));
        Assert.Single(seen.GetProperty("items").EnumerateArray());
        Assert.Single(managed.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task The_users_api_lists_the_features_and_reads_and_writes_each_users_levels()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();

        (HttpStatusCode listed, JsonElement features) = await SendAsync(host.Client, HttpMethod.Get, "users/features");
        Assert.Equal(HttpStatusCode.OK, listed);
        JsonElement[] items = [.. features.GetProperty("items").EnumerateArray()];
        Assert.Equal(["cases", "plates"], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("module").ValueKind);
        Assert.Equal("plates", items[1].GetProperty("module").GetString());
        Assert.Equal(("view", "none"), (items[1].GetProperty("defaults").GetProperty("viewOnly").GetString(), items[1].GetProperty("defaults").GetProperty("liveOnly").GetString()));

        (HttpStatusCode created, JsonElement made) = await SendAsync(host.Client, HttpMethod.Post, "users", new
        {
            name = "vic",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
            features = new Dictionary<string, string> { ["cases"] = "manage" },
        });
        Assert.Equal(HttpStatusCode.Created, created);
        JsonElement user = made.GetProperty("user");
        string id = user.GetProperty("id").GetString()!;
        Assert.Equal(("manage", "view"), (user.GetProperty("features").GetProperty("cases").GetString(), user.GetProperty("features").GetProperty("plates").GetString()));

        // Null clears a level back to the preset's default; a level given sets it.
        (HttpStatusCode changed, JsonElement after) = await SendAsync(host.Client, HttpMethod.Patch, $"users/{id}", new { features = new Dictionary<string, string?> { ["cases"] = null, ["plates"] = "none" } });
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal(("view", "none"), (after.GetProperty("features").GetProperty("cases").GetString(), after.GetProperty("features").GetProperty("plates").GetString()));
        Assert.Equal(new FeatureLevelDictionary(new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.None }), host.Services.GetRequiredService<AccountStore>().FindUser(id)!.Features);

        // A feature the box does not have, and a level that is none of the three, are refused.
        (HttpStatusCode unknown, JsonElement unknownProblem) = await SendAsync(host.Client, HttpMethod.Patch, $"users/{id}", new { features = new Dictionary<string, string> { ["nothing"] = "view" } });
        (HttpStatusCode wrong, JsonElement wrongProblem) = await SendAsync(host.Client, HttpMethod.Patch, $"users/{id}", new { features = new Dictionary<string, string> { ["cases"] = "owner" } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown);
        Assert.Equal("features", unknownProblem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong);
        Assert.Equal("features.cases", wrongProblem.GetProperty("errors")[0].GetProperty("path").GetString());

        // The admin's own session says they manage every feature.
        (_, JsonElement session) = await SendAsync(host.Client, HttpMethod.Get, "session");
        Assert.Equal(("manage", "manage"), (session.GetProperty("me").GetProperty("features").GetProperty("cases").GetString(), session.GetProperty("me").GetProperty("features").GetProperty("plates").GetString()));
    }

    [Fact]
    public async Task A_live_only_user_has_no_cases_and_no_plates_by_default()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        (HttpClient ben, _) = await CasesApiTests.UserAsync(host, ScopedUser.LiveOnly("ben", "gate"), 41);

        (_, JsonElement session) = await SendAsync(ben, HttpMethod.Get, "session");
        (HttpStatusCode lists, _) = await SendAsync(ben, HttpMethod.Get, "plates/lists");

        Assert.Equal(("none", "none"), (session.GetProperty("me").GetProperty("features").GetProperty("cases").GetString(), session.GetProperty("me").GetProperty("features").GetProperty("plates").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, lists);
    }
}
