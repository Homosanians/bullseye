using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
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
    public async Task A_view_user_makes_changes_and_deletes_their_own_case_and_cannot_reach_anothers()
    {
        // A case is an owned document; cases at view is the user's own cases.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        string admins = await CasesApiTests.MakeCaseAsync(host.Client, "Admin's case");
        (HttpClient vic, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);

        string mine = await CasesApiTests.MakeCaseAsync(vic, "Vic's case");
        (HttpStatusCode changed, JsonElement view) = await SendAsync(vic, HttpMethod.Patch, $"cases/{mine}", new { summary = "Seen at night." });
        (HttpStatusCode clipped, _) = await SendAsync(vic, HttpMethod.Post, $"cases/{mine}/clips", CasesApiTests.Clip("gate", 0, 5, "A note."));
        (HttpStatusCode shared, _) = await SendAsync(vic, HttpMethod.Post, $"cases/{mine}/shares", new { expiresIn = "1d", maxViewers = 1 });
        (_, JsonElement list) = await SendAsync(vic, HttpMethod.Get, "cases");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.Created), (changed, clipped, shared));
        Assert.Equal((true, true), (view.GetProperty("canEdit").GetBoolean(), view.GetProperty("canDelete").GetBoolean()));
        Assert.Equal([mine], list.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()));
        Assert.True(list.GetProperty("items")[0].GetProperty("canDelete").GetBoolean());

        // Another user's case does not exist for them.
        (HttpStatusCode opened, _) = await SendAsync(vic, HttpMethod.Get, $"cases/{admins}");
        (HttpStatusCode edited, _) = await SendAsync(vic, HttpMethod.Patch, $"cases/{admins}", new { title = "x" });
        (HttpStatusCode removed, _) = await SendAsync(vic, HttpMethod.Delete, $"cases/{admins}");
        Assert.All([opened, edited, removed], status => Assert.Equal(HttpStatusCode.NotFound, status));

        (HttpStatusCode deleted, _) = await SendAsync(vic, HttpMethod.Delete, $"cases/{mine}");
        Assert.Equal(HttpStatusCode.NoContent, deleted);
        Assert.Null(host.Services.GetRequiredService<CaseStore>().Find(mine));
        Assert.NotNull(host.Services.GetRequiredService<CaseStore>().Find(admins));
    }

    [Fact]
    public async Task A_cases_manager_sees_changes_and_deletes_every_case_and_the_admin_sees_all()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        (HttpClient vic, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);
        (HttpClient max, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("max", "gate").ManagingCases(), 42);
        string vics = await CasesApiTests.MakeCaseAsync(vic, "Vic's case");
        string other = await CasesApiTests.MakeCaseAsync(vic, "Vic's other case");
        string admins = await CasesApiTests.MakeCaseAsync(host.Client, "Admin's case");

        (_, JsonElement maxList) = await SendAsync(max, HttpMethod.Get, "cases");
        (_, JsonElement adminList) = await SendAsync(host.Client, HttpMethod.Get, "cases");
        (HttpStatusCode changed, _) = await SendAsync(max, HttpMethod.Patch, $"cases/{vics}", new { summary = "Seen by Max." });
        (HttpStatusCode deleted, _) = await SendAsync(max, HttpMethod.Delete, $"cases/{vics}");
        (HttpStatusCode adminDeletes, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{other}");

        string?[] all = [.. new[] { vics, other, admins }.Order()];
        Assert.Equal(all, maxList.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Order());
        Assert.Equal(all, adminList.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Order());
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.NoContent), (changed, deleted, adminDeletes));
    }

    [Fact]
    public async Task A_user_without_cases_reaches_none_and_a_case_whose_creator_was_deleted_is_a_managers()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate"), 41);
        (HttpClient nora, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("nora", "gate") with { Features = new Dictionary<string, FeatureLevel> { ["cases"] = FeatureLevel.None } }, 42);
        string vics = await CasesApiTests.MakeCaseAsync(vic, "Vic's case");
        Assert.True(host.Services.GetRequiredService<AccountStore>().DeleteUser(vicId));

        (HttpStatusCode noneLists, _) = await SendAsync(nora, HttpMethod.Get, "cases");
        (HttpStatusCode noneMakes, _) = await SendAsync(nora, HttpMethod.Post, "cases", new { title = "Mine" });
        (HttpStatusCode adminDeletes, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{vics}");

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (noneLists, noneMakes));
        Assert.Equal(HttpStatusCode.NoContent, adminDeletes);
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
    public async Task Searching_or_saving_a_filter_by_plate_text_or_list_needs_plates_at_view()
    {
        // Review, 2026-11-11: a user without plates must not read plates through Search or a filter either.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        (HttpClient none, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("nora", "gate", "yard") with { Features = NoPlates }, 41);
        (HttpClient viewer, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 42);
        JsonElement text = JsonDocument.Parse(new FilterConditions([new TextMatchCondition("QX7KZ93")]).ToJson()).RootElement;

        (HttpStatusCode noneText, _) = await SendAsync(none, HttpMethod.Get, "search/events?text=QX7KZ93");
        (HttpStatusCode noneList, _) = await SendAsync(none, HttpMethod.Get, "search/events?list=l-banned");
        (HttpStatusCode noneSaves, _) = await SendAsync(none, HttpMethod.Post, "filters", new { name = "Plates", visibility = "private", conditions = text });
        (HttpStatusCode noneSearches, _) = await SendAsync(none, HttpMethod.Get, "search/events");
        (HttpStatusCode viewerText, _) = await SendAsync(viewer, HttpMethod.Get, "search/events?text=QX7KZ93");
        (HttpStatusCode viewerSaves, _) = await SendAsync(viewer, HttpMethod.Post, "filters", new { name = "Plates", visibility = "private", conditions = text });

        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (noneText, noneList, noneSaves));
        Assert.Equal(HttpStatusCode.OK, noneSearches);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Created), (viewerText, viewerSaves));
    }

    [Fact]
    public async Task A_plate_filter_is_neither_previewed_nor_used_by_a_user_without_plates_saved_before_or_shared()
    {
        // Re-review, 2026-11-11: the draft preview, and a stored filter used by the feed, Search or its own preview, check the level now.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 41);
        (HttpClient nora, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("nora", "gate", "yard") with { Features = NoPlates }, 42);
        JsonElement text = JsonDocument.Parse(new FilterConditions([new TextMatchCondition("QX7KZ93")]).ToJson()).RootElement;

        (HttpStatusCode noraPreviews, _) = await SendAsync(nora, HttpMethod.Post, "filters/preview", new { conditions = text });
        (HttpStatusCode vicPreviews, _) = await SendAsync(vic, HttpMethod.Post, "filters/preview", new { conditions = text });
        (_, JsonElement vics) = await SendAsync(vic, HttpMethod.Post, "filters", new { name = "Plates", visibility = "private", conditions = text });
        (_, JsonElement shared) = await SendAsync(host.Client, HttpMethod.Post, "filters", new { name = "Shared plates", visibility = "public", conditions = text });
        string mine = vics.GetProperty("id").GetString()!;
        string everyones = shared.GetProperty("id").GetString()!;
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.OK), (noraPreviews, vicPreviews));
        (HttpStatusCode before, _) = await SendAsync(vic, HttpMethod.Get, $"search/events?filter={mine}");
        Assert.Equal(HttpStatusCode.OK, before);

        // Vic loses plates: the filter he saved before reads nothing for him now.
        host.Services.GetRequiredService<AccountStore>().UpdateUser(vicId, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["plates"] = FeatureLevel.None }));
        (await vic.PostAsJsonAsync("api/v1/session", new { username = "vic", password = "another-long-enough-password" })).EnsureSuccessStatusCode();
        (HttpStatusCode search, _) = await SendAsync(vic, HttpMethod.Get, $"search/events?filter={mine}");
        (HttpStatusCode feed, _) = await SendAsync(vic, HttpMethod.Get, $"feed?filter={mine}");
        (HttpStatusCode preview, _) = await SendAsync(vic, HttpMethod.Get, $"filters/{mine}/preview");
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (search, feed, preview));

        // A shared filter of the admin's is no way round it.
        (HttpStatusCode sharedSearch, _) = await SendAsync(nora, HttpMethod.Get, $"search/events?filter={everyones}");
        (HttpStatusCode sharedFeed, _) = await SendAsync(nora, HttpMethod.Get, $"feed?filter={everyones}");
        (HttpStatusCode sharedPreview, _) = await SendAsync(nora, HttpMethod.Get, $"filters/{everyones}/preview");
        Assert.Equal((HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden), (sharedSearch, sharedFeed, sharedPreview));
    }

    /// <summary>
    /// A shared filter of the face list "Staff" and the plate list "Banned", one match of each on the gate five minutes ago, both kept as critical by
    /// the filter's urgency, and what each page that reads a saved filter shows a person of them.
    /// </summary>
    private sealed record SharedLists(ControlHostFixture Host, string Filter, string Faces, string Plate, string Face) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public static async Task<SharedLists> StartAsync()
        {
            ControlHostFixture host = await CasesApiTests.HostAsync();
            host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
            ListStore lists = host.Services.GetRequiredService<ListStore>();
            string plates = lists.Create("plates", "Banned")!.Id;
            string faces = lists.Create("faces", "Staff")!.Id;
            (Filter? shared, _) = host.Services.GetRequiredService<FilterStore>().AddPublic("admin", "Family or cars", new FilterConditions([new ListMatchCondition([faces, plates])]));
            EventStore events = host.Services.GetRequiredService<EventStore>();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string Match(string kind, string list)
            {
                string id = EventIds.New(now.AddMinutes(-5), System.Security.Cryptography.RandomNumberGenerator.Create());
                events.Insert(new BoxEvent(id, AnalysisSources.ServerAnalytics, kind, "gate", EventSeverity.Info, now.AddMinutes(-5), now.AddMinutes(-4), kind,
                    new Dictionary<string, string>(StringComparer.Ordinal) { [ListMatchCondition.DataKey] = JsonSerializer.Serialize(new[] { list }) }));
                return id;
            }

            var made = new SharedLists(host, shared!.Id, faces, Match("plate", plates), Match("face", faces));
            foreach (string id in new[] { made.Plate, made.Face })
            {
                host.Services.GetRequiredService<VerdictStore>().Note(id, new StoredVerdict(new RuleVerdict(NoticeLevel.Critical, true), [shared.Id], [shared.Id]));
            }

            return made;
        }

        /// <summary>Asserts that every page shows the person the plate's match, the face's, both or neither, and explains each as it shows it.</summary>
        public async Task ShowsAsync(HttpClient client, bool plate, bool face)
        {
            string[] shown = [.. new[] { (Plate, plate), (Face, face) }.Where(one => one.Item2).Select(one => one.Item1)];
            foreach (string page in new[] { $"filters/{Filter}/preview", $"feed?show=all&filter={Filter}", $"search/events?filter={Filter}" })
            {
                (HttpStatusCode status, JsonElement answer) = await SendAsync(client, HttpMethod.Get, page);
                Assert.Equal((page, HttpStatusCode.OK), (page, status));
                Assert.Equal((page, string.Join(' ', shown)), (page, string.Join(' ', new[] { Plate, Face }.Where(id => answer.GetRawText().Contains(id, StringComparison.Ordinal)))));
            }

            (_, JsonElement summary) = await SendAsync(client, HttpMethod.Get, "filters/summary");
            Assert.Equal(shown.Length, summary.EnumerateArray().Single(row => row.GetProperty("filterId").GetString() == Filter).GetProperty("count").GetInt32());
            foreach ((string id, bool matched) in new[] { (Plate, plate), (Face, face) })
            {
                (_, JsonElement explained) = await SendAsync(client, HttpMethod.Get, $"events/{id}/explain?filter={Filter}");
                Assert.Equal((id, matched ? "matched" : "not_matched"), (id, explained.GetProperty("conditions")[0].GetProperty("state").GetString()));
                // The urgency is of the match: said with it, or it would say what the condition does not.
                Assert.Equal((id, matched ? "critical" : "normal"), (id, explained.GetProperty("urgency").GetString()));
            }
        }
    }

    [Fact]
    public async Task A_shared_filter_of_a_face_list_and_a_plate_list_is_read_by_each_person_through_the_lists_they_may_view()
    {
        await using SharedLists shared = await SharedLists.StartAsync();
        (HttpClient cars, _) = await CasesApiTests.UserAsync(shared.Host, ScopedUser.ViewOnly("cars", "gate", "yard"), 41);
        (HttpClient people, _) = await CasesApiTests.UserAsync(shared.Host, ScopedUser.ViewOnly("people", "gate", "yard") with
        {
            Features = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.None, ["faces"] = FeatureLevel.View },
        }, 42);
        (HttpClient neither, _) = await CasesApiTests.UserAsync(shared.Host, ScopedUser.ViewOnly("neither", "gate", "yard") with { Features = NoPlates }, 43);

        await shared.ShowsAsync(cars, plate: true, face: false);
        await shared.ShowsAsync(people, plate: false, face: true);
        await shared.ShowsAsync(shared.Host.Client, plate: true, face: true);
        (HttpStatusCode refused, _) = await SendAsync(neither, HttpMethod.Get, $"filters/{shared.Filter}/preview");
        Assert.Equal(HttpStatusCode.Forbidden, refused);
    }

    [Fact]
    public async Task A_face_lists_match_is_shown_only_to_who_may_watch_the_cameras_recordings_as_its_notice_is()
    {
        // Live alone shows the camera's events; that someone on a face list was there takes its recordings, wherever it would be read.
        await using SharedLists shared = await SharedLists.StartAsync();
        (HttpClient live, _) = await CasesApiTests.UserAsync(shared.Host, ScopedUser.LiveOnly("live", "gate", "yard") with
        {
            Features = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.View, ["faces"] = FeatureLevel.View },
        }, 41);

        await shared.ShowsAsync(live, plate: true, face: false);
    }

    [Fact]
    public async Task Deleting_a_list_shows_its_old_matches_to_no_one_who_was_not_shown_them_before()
    {
        // The events and the filter keep the list's id. Whose it was is not known any more, so every module with lists has to allow it.
        await using SharedLists shared = await SharedLists.StartAsync();
        IReadOnlyDictionary<string, FeatureLevel> both = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.View, ["faces"] = FeatureLevel.View };
        (HttpClient live, _) = await CasesApiTests.UserAsync(shared.Host, ScopedUser.LiveOnly("live", "gate", "yard") with { Features = both }, 41);
        (HttpClient watches, _) = await CasesApiTests.UserAsync(shared.Host, ScopedUser.ViewOnly("watches", "gate", "yard") with { Features = both }, 42);

        Assert.True(shared.Host.Services.GetRequiredService<ListStore>().Delete(shared.Faces));

        await shared.ShowsAsync(live, plate: true, face: false);
        await shared.ShowsAsync(watches, plate: true, face: true);
        await shared.ShowsAsync(shared.Host.Client, plate: true, face: true);
    }

    [Fact]
    public async Task The_list_of_filters_counts_nothing_beside_a_filter_its_reader_may_not_read()
    {
        // The feed, the preview and Search refuse it; a number beside its name would still say that the plate was seen.
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        FilterStore filters = host.Services.GetRequiredService<FilterStore>();
        // Either branch passes events: the plate's text is not his to ask, so neither is the count.
        (Filter? plates, _) = filters.AddPublic("admin", "Plates", new FilterConditions([new AnyOfCondition(
            [[new TextMatchCondition("QX7KZ93")], [new CameraCondition(Bullseye.Control.Domain.Alerts.Pick.Only("gate"))]])]));
        (Filter? gate, _) = filters.AddPublic("admin", "At the gate", new FilterConditions([new CameraCondition(Bullseye.Control.Domain.Alerts.Pick.Only("gate"))]));
        DateTimeOffset at = DateTimeOffset.UtcNow.AddMinutes(-5);
        host.Services.GetRequiredService<EventStore>().Insert(new BoxEvent(EventIds.New(at, System.Security.Cryptography.RandomNumberGenerator.Create()),
            AnalysisSources.ServerAnalytics, "person", "gate", EventSeverity.Info, at, at.AddMinutes(1), "person", new Dictionary<string, string>(StringComparer.Ordinal)));
        (HttpClient nora, _) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("nora", "gate", "yard") with { Features = NoPlates }, 41);

        async Task<JsonElement> CountAsync(HttpClient client, string id) => (await SendAsync(client, HttpMethod.Get, "filters/summary")).Body.EnumerateArray()
            .Single(row => row.GetProperty("filterId").GetString() == id).GetProperty("count");

        Assert.Equal(1, (await CountAsync(host.Client, plates!.Id)).GetInt32());
        Assert.Equal(1, (await CountAsync(nora, gate!.Id)).GetInt32());
        Assert.Equal(JsonValueKind.Null, (await CountAsync(nora, plates.Id)).ValueKind);
    }

    [Fact]
    public async Task Someone_who_lost_a_list_still_changes_the_rest_of_their_filter_and_the_list_stays_in_it()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        ListStore lists = host.Services.GetRequiredService<ListStore>();
        string plates = lists.Create("plates", "Banned")!.Id;
        string other = lists.Create("plates", "VIP")!.Id;
        string faces = lists.Create("faces", "Staff")!.Id;
        string hidden = lists.Create("faces", "Family")!.Id;
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 41);
        (Filter? mine, _, _) = host.Services.GetRequiredService<FilterStore>().AddPrivate(vicId, "Mine", new FilterConditions([new ListMatchCondition([faces, "l-gone", plates])]));
        Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(params string[] named) => SendAsync(vic, HttpMethod.Put, $"filters/{mine!.Id}",
            new { name = "Mine", conditions = JsonDocument.Parse(new FilterConditions([new ListMatchCondition(named)]).ToJson()).RootElement });

        // Faces are off and not his to view, and one list is deleted: what the filter holds already is kept, never asked again.
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(faces, "l-gone", other)).Status);
        Assert.Equal([faces, "l-gone", other], Assert.IsType<ListMatchCondition>(Assert.Single(host.Services.GetRequiredService<FilterStore>().Find(mine!.Id)!.Conditions!.All)).Lists);
        // The editor's preview of what he is changing reads the lists he may view, as the saved filter does, and refuses one with none of them.
        Task<(HttpStatusCode Status, JsonElement Body)> PreviewAsync(params string[] named) => SendAsync(vic, HttpMethod.Post, "filters/preview",
            new { conditions = JsonDocument.Parse(new FilterConditions([new ListMatchCondition(named)]).ToJson()).RootElement });
        Assert.Equal(HttpStatusCode.OK, (await PreviewAsync(faces, "l-gone", other)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PreviewAsync(faces)).Status);
        // A list of the same module that the filter never held is refused as ever.
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(faces, hidden, other)).Status);

        // Every module with lists is off: the condition stands under "Kept as it is", and the rest of the filter still saves.
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = false });
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(faces, "l-gone", other)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SaveAsync(faces, "l-gone", other, plates)).Status);
    }

    [Fact]
    public async Task A_case_holding_clips_of_a_camera_the_user_cannot_see_is_deleted_by_an_admin_only()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();
        (HttpClient vic, string vicId) = await CasesApiTests.UserAsync(host, ScopedUser.ViewOnly("vic", "gate", "yard"), 41);
        string vics = await CasesApiTests.MakeCaseAsync(vic, "Vic's case");
        await SendAsync(vic, HttpMethod.Post, $"cases/{vics}/clips", CasesApiTests.Clip("yard", 0, 5));
        host.Services.GetRequiredService<AccountStore>().UpdateUser(vicId, new UserChange(ViewScope: CameraScope.NoneExcept("gate")));
        (await vic.PostAsJsonAsync("api/v1/session", new { username = "vic", password = "another-long-enough-password" })).EnsureSuccessStatusCode();

        (_, JsonElement view) = await SendAsync(vic, HttpMethod.Get, $"cases/{vics}");
        (HttpStatusCode refused, JsonElement problem) = await SendAsync(vic, HttpMethod.Delete, $"cases/{vics}");
        (HttpStatusCode admin, _) = await SendAsync(host.Client, HttpMethod.Delete, $"cases/{vics}");

        Assert.False(view.GetProperty("canDelete").GetBoolean());
        Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (refused, problem.GetProperty("type").GetString()));
        Assert.Contains("cameras you may not see", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NoContent, admin);
    }

    [Fact]
    public async Task The_users_api_lists_the_features_and_reads_and_writes_each_users_levels()
    {
        await using ControlHostFixture host = await CasesApiTests.HostAsync();

        (HttpStatusCode listed, JsonElement features) = await SendAsync(host.Client, HttpMethod.Get, "users/features");
        Assert.Equal(HttpStatusCode.OK, listed);
        JsonElement[] items = [.. features.GetProperty("items").EnumerateArray()];
        Assert.Equal(["cases", "faces", "plates", "smart_search"], items.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal(JsonValueKind.Null, items[0].GetProperty("module").ValueKind);
        Assert.Equal("plates", items[2].GetProperty("module").GetString());
        Assert.Equal(("view", "none"), (items[2].GetProperty("defaults").GetProperty("viewOnly").GetString(), items[2].GetProperty("defaults").GetProperty("liveOnly").GetString()));
        // Faces: nobody but an admin has them until given.
        Assert.Equal("faces", items[1].GetProperty("module").GetString());
        Assert.Equal(("none", "none"), (items[1].GetProperty("defaults").GetProperty("viewOnly").GetString(), items[1].GetProperty("defaults").GetProperty("liveOnly").GetString()));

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
        Assert.Equal("none", user.GetProperty("features").GetProperty("faces").GetString());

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
