using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.SmartSearch;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 9 on the running box: a subscription on an attribute is told by its track's appearance event, once (Review Focus 1); a filter with
/// a smart search condition is refused while the module is off, and one whose sentence was never read is refused as a problem; a live filter
/// with a module's condition makes that module's work on the camera alert work.
/// </summary>
public sealed class SmartSearchConditionNoticeTests
{
    private const string Module = "smart_search";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The walk's box with Anna subscribed to a public filter of these conditions; her id and the filter's.</summary>
    private static async Task<(AlertWalk Walk, string Anna, string Filter)> StartAsync(FilterConditions conditions)
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions);
        IServiceProvider services = walk.Host.Services;
        UserRecord anna = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("anna", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            FilterMigration.Copy(connection, transaction, now, new Dictionary<string, string>());
            FilterFactsBackfill.Fill(connection, transaction, now);
            using SqliteCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"DELETE FROM subscriptions; DELETE FROM meta WHERE key IN ('{SubscriptionMigration.DoneKey}', '{SubscriptionMigration.ArmedOnlyKey}');";
            return command.ExecuteNonQuery();
        });
        Assert.NotNull(services.GetRequiredService<SubscriptionMigration>().Run());
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(anna.Id, "Red tops", conditions);
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), anna.Id, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));
        return (walk, anna.Id, filter.Id);
    }

    /// <summary>The track's appearance event as the module's ingest writes it: the best value of each attribute at the bar, with its probability.</summary>
    private static BoxEvent Appearance(AlertWalk walk, string id, string objectId, string colour, double confidence) =>
        new(id, AnalysisSources.ServerAnalytics, "appearance", "gate", EventSeverity.Info, walk.Host.Time.GetUtcNow(), null, "Smart search: described",
            new Dictionary<string, string>
            {
                [FilterEvent.ObjectKey] = objectId,
                ["label"] = "person",
                [AttributeCondition.DataKey] = JsonSerializer.Serialize(new Dictionary<string, string> { ["upper_color"] = colour }),
                [AttributeCondition.ConfidencesKey] = JsonSerializer.Serialize(new Dictionary<string, double> { ["upper_color"] = confidence }),
                [AttributeCondition.RowsKey] = "[]",
            });

    private static int Told(AlertWalk walk, string eventId, string anna, string filter) =>
        walk.Host.Services.GetRequiredService<NoticeLogStore>().ForEvent(eventId, anna, 50).Count(row => row.FilterId == filter);

    [Fact]
    public async Task A_subscription_on_red_top_fires_when_the_appearance_event_lands_and_not_before()
    {
        (AlertWalk walk, string anna, string filter) = await StartAsync(new FilterConditions(
            [new LabelCondition(Pick.Only("person"), null), new AttributeCondition("upper_color", ["red"])]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        BoxEvent detection = walk.EventOf(1);
        string person = walk.ObjectOf(1).Id;
        Assert.Equal(0, Told(walk, detection.Id, anna, filter));

        // The first description says blue: nothing. A surer one says red: told once, then never again for this track.
        string id = "appearance-1";
        await walk.HandleAsync(new EventChange(Appearance(walk, id, person, "blue", 0.6), EventPhase.Started));
        Assert.Equal(0, Told(walk, id, anna, filter));
        await walk.HandleAsync(new EventChange(Appearance(walk, id, person, "red", 0.7), EventPhase.Updated));
        Assert.Equal(1, Told(walk, id, anna, filter));
        await walk.HandleAsync(new EventChange(Appearance(walk, id, person, "red", 0.9), EventPhase.Updated));
        await walk.WalkAsync(walk.Track("updated", 1));

        Assert.Equal(1, Told(walk, id, anna, filter));
        Assert.Equal(0, Told(walk, detection.Id, anna, filter));
    }

    [Theory]
    [InlineData("person", 1, 0)]
    [InlineData("vehicle", 0, 1)]
    public async Task An_or_filter_tells_one_track_once_by_its_detection_or_else_by_its_read(string label, int byDetection, int byRead)
    {
        // "<label> OR red top": a person in red passes by its detection when the label is a person's, else only by its read.
        (AlertWalk walk, string anna, string filter) = await StartAsync(new FilterConditions(
            [new AnyOfCondition([[new LabelCondition(Pick.Only(label), null)], [new AttributeCondition("upper_color", ["red"])]])]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        BoxEvent detection = walk.EventOf(1);
        await walk.HandleAsync(new EventChange(Appearance(walk, "appearance-1", walk.ObjectOf(1).Id, "red", 0.8), EventPhase.Started));
        await walk.HandleAsync(new EventChange(Appearance(walk, "appearance-1", walk.ObjectOf(1).Id, "red", 0.9), EventPhase.Updated));

        Assert.Equal((byDetection, byRead), (Told(walk, detection.Id, anna, filter), Told(walk, "appearance-1", anna, filter)));
    }

    [Fact]
    public async Task A_person_who_enters_the_zone_after_the_track_started_is_told_by_the_read()
    {
        // "(person in the Gate) OR red top": the detection started outside the Gate, so it was never told; entering later tells nothing
        // (a detection is told at its start). Its read passes by the red top, and is the track's one notice.
        (AlertWalk walk, string anna, string filter) = await StartAsync(new FilterConditions([new AnyOfCondition(
        [
            [new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ById(AlertWalk.GateZone)))],
            [new AttributeCondition("upper_color", ["red"])],
        ])]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.GateZone]));
        BoxEvent detection = walk.EventOf(1);
        await walk.HandleAsync(new EventChange(Appearance(walk, "appearance-1", walk.ObjectOf(1).Id, "red", 0.8), EventPhase.Started));

        Assert.Equal((0, 1), (Told(walk, detection.Id, anna, filter), Told(walk, "appearance-1", anna, filter)));
    }

    [Fact]
    public async Task A_filter_changed_after_the_detection_is_told_by_the_read()
    {
        (AlertWalk walk, string anna, string filter) = await StartAsync(new FilterConditions(
            [new AnyOfCondition([[new LabelCondition(Pick.Only("vehicle"), null)], [new AttributeCondition("upper_color", ["blue"])]])]));
        await using AlertWalk _ = walk;
        await walk.WalkAsync(walk.Track("confirmed", 1));
        BoxEvent detection = walk.EventOf(1);

        // Now "person OR red top": the detection would pass it, but it was never told of it.
        Assert.NotNull(walk.Host.Services.GetRequiredService<FilterStore>().Change(filter, "Red tops", new FilterConditions(
            [new AnyOfCondition([[new LabelCondition(Pick.Only("person"), null)], [new AttributeCondition("upper_color", ["red"])]])]), FilterVisibility.Public).Filter);
        await walk.HandleAsync(new EventChange(Appearance(walk, "appearance-1", walk.ObjectOf(1).Id, "red", 0.8), EventPhase.Started));

        Assert.Equal((0, 1), (Told(walk, detection.Id, anna, filter), Told(walk, "appearance-1", anna, filter)));
    }

    [Fact]
    public async Task A_filter_with_attribute_is_refused_while_smart_search_is_off()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        JsonElement conditions = JsonDocument.Parse(new FilterConditions([new AttributeCondition("upper_color", ["red"])]).ToJson()).RootElement;

        using HttpResponseMessage off = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Red tops", visibility = "public", conditions });
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { SmartSearch = true });
        using HttpResponseMessage on = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Red tops", visibility = "public", conditions });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, off.StatusCode);
        JsonElement problem = await off.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("conditions", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Contains("Smart search", problem.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, on.StatusCode);
    }

    [Fact]
    public async Task A_filter_whose_sentence_was_never_read_is_refused_and_one_read_is_kept()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { SmartSearch = true });
        await host.SignInAsync();
        JsonElement conditions = JsonDocument.Parse(new FilterConditions([new DescribesCondition("a person in a red jacket", "good")]).ToJson()).RootElement;

        using HttpResponseMessage unread = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Red jackets", visibility = "private", conditions });
        host.Services.GetRequiredService<TextVectorCache>().Put("a person in a red jacket", "siglip2-b16-224", "1", [1f, 0f, 0f]);
        using HttpResponseMessage read = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Red jackets", visibility = "private", conditions });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, unread.StatusCode);
        JsonElement problem = await unread.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("conditions.all[0].text", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.Created, read.StatusCode);
    }

    [Fact]
    public void A_live_filter_with_a_modules_condition_on_the_camera_makes_its_work_alert_work()
    {
        ModuleRegistry registry = ModuleRegistry.Builtin();
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddYears(56);
        Filter Make(string id, params FilterCondition[] all) => new(id, id, null, FilterVisibility.Public, null, new FilterConditions(all), 1, null, now, now);
        Filter red = Make("red", new CameraCondition(Pick.Only("gate")), new AttributeCondition("upper_color", ["red"]));
        Filter people = Make("people", new LabelCondition(Pick.Only("person"), null));
        Subscription Of(string filter, DateTimeOffset? paused = null) =>
            new(filter + "-s", "u", filter, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, paused);
        FilterSnapshot Snapshot(params Subscription[] subscriptions) =>
            new(1, new Dictionary<string, Filter> { [red.Id] = red, [people.Id] = people }, subscriptions, []);

        Assert.True(ControlApp.RulesOnFor(registry, Snapshot(Of("red")), "gate", Module, now));
        // Another camera, a paused subscription, a filter without the module's kinds, or another module: detection work.
        Assert.False(ControlApp.RulesOnFor(registry, Snapshot(Of("red")), "yard", Module, now));
        Assert.False(ControlApp.RulesOnFor(registry, Snapshot(Of("red", now.AddHours(1))), "gate", Module, now));
        Assert.False(ControlApp.RulesOnFor(registry, Snapshot(Of("people")), "gate", Module, now));
        Assert.False(ControlApp.RulesOnFor(registry, Snapshot(Of("red")), "gate", "plates", now));
    }
}
