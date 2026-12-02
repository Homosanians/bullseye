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
/// On the running box: a subscription on an attribute is told by its track's own event when it is enriched, once; a filter with
/// a smart search condition is refused while the module is off, and one whose sentence was never read is refused as a problem; a live filter
/// with a module's condition makes that module's work on the camera alert work.
/// </summary>
public sealed class SmartSearchConditionNoticeTests
{
    private const string Module = "smart_search";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>The walk's box with Usera subscribed to a public filter of these conditions; her id and the filter's.</summary>
    private static async Task<(AlertWalk Walk, string Usera, string Filter)> StartAsync(FilterConditions conditions, TimeSpan? pausedFor = null, bool alone = false)
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions);
        IServiceProvider services = walk.Host.Services;
        UserRecord usera = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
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
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(usera.Id, "Red tops", conditions);
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), usera.Id, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, pausedFor is { } pause ? now + pause : null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));
        if (alone)
        {
            // Without the subscriptions day one gave her to the zones' rules, so no zone's own alert tells her first.
            services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM subscriptions WHERE user_id = $user AND filter_id <> $filter;";
                command.Parameters.AddWithValue("$user", usera.Id);
                command.Parameters.AddWithValue("$filter", filter.Id);
                return command.ExecuteNonQuery();
            });
        }

        return (walk, usera.Id, filter.Id);
    }

    /// <summary>What the module's ingest does when a job lands: its part of the track's own event, published as the event's update.</summary>
    private static async Task DescribedAsync(AlertWalk walk, int track, string colour, double confidence, bool quiet = false)
    {
        walk.Host.Services.GetRequiredService<OpenEvents>().Enrich(walk.ObjectOf(track).EventId!, EnrichedEvents.Key, EnrichedEvents.PartOf(
            new Dictionary<string, string> { ["upper_color"] = colour }, new Dictionary<string, double> { ["upper_color"] = confidence }, quiet: quiet));
        await walk.WalkAsync();
    }

    /// <summary>A second subscription of the same user, to a filter of these conditions; the filter's id.</summary>
    private static string AlsoSubscribed(AlertWalk walk, string user, string name, FilterConditions conditions)
    {
        IServiceProvider services = walk.Host.Services;
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        Filter filter = services.GetRequiredService<FilterStore>().AddPublic(user, name, conditions).Filter!;
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), user, filter.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));
        return filter.Id;
    }

    private static readonly FilterConditions RedTop = new([new LabelCondition(Pick.Only("person"), null), new AttributeCondition("upper_color", ["red"])]);

    private static FilterConditions PersonOrRedTop =>
        new([new AnyOfCondition([[new LabelCondition(Pick.Only("person"), null)], [new AttributeCondition("upper_color", ["red"])]])]);

    [Fact]
    public async Task A_reindex_tells_no_one()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(RedTop);
        await using AlertWalk _ = walk;
        await walk.WalkAsync(walk.Track("confirmed", 1));

        await DescribedAsync(walk, 1, "red", 0.9, quiet: true);

        Assert.Equal(0, Told(walk, walk.EventOf(1).Id, usera, filter));
    }

    [Fact]
    public async Task A_result_long_after_its_track_ended_tells_no_one_and_one_just_after_does()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(RedTop);
        await using AlertWalk _ = walk;
        await walk.WalkAsync(walk.Track("confirmed", 1), walk.Track("confirmed", 2));
        await walk.WalkAsync(walk.Track("ended", 1, ended: true), walk.Track("ended", 2, ended: true));

        walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await DescribedAsync(walk, 2, "red", 0.9);
        walk.Host.Time.Advance(EventEnrichment.NoticeWindow);
        await DescribedAsync(walk, 1, "red", 0.9);

        Assert.Equal(1, Told(walk, walk.EventOf(2).Id, usera, filter));
        Assert.Equal(0, Told(walk, walk.EventOf(1).Id, usera, filter));
    }

    [Fact]
    public async Task A_second_subscription_the_detection_alone_matches_gets_no_second_push()
    {
        (AlertWalk walk, string usera, string person) = await StartAsync(new FilterConditions([new LabelCondition(Pick.Only("person"), null)]));
        await using AlertWalk _ = walk;
        string either = AlsoSubscribed(walk, usera, "Person or red", PersonOrRedTop);

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await DescribedAsync(walk, 1, "red", 0.9);

        BoxEvent detection = walk.EventOf(1);
        Assert.Equal(1, Told(walk, detection.Id, usera, person) + Told(walk, detection.Id, usera, either));
        Assert.DoesNotContain(walk.Host.Services.GetRequiredService<NoticeLogStore>().ForEvent(detection.Id, usera, 50), row => row.Phase == "enriched");
    }

    [Fact]
    public async Task A_user_already_told_of_the_track_on_the_channel_is_not_pushed_again_by_the_enrichment()
    {
        (AlertWalk walk, string usera, string person) = await StartAsync(new FilterConditions([new LabelCondition(Pick.Only("person"), null)]));
        await using AlertWalk _ = walk;
        string red = AlsoSubscribed(walk, usera, "Red only", new FilterConditions([new AttributeCondition("upper_color", ["red"])]));

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await DescribedAsync(walk, 1, "red", 0.9);

        BoxEvent detection = walk.EventOf(1);
        Assert.Equal((1, 0), (Told(walk, detection.Id, usera, person), Told(walk, detection.Id, usera, red)));
    }

    [Fact]
    public async Task An_unrelated_zone_after_a_suppressed_enrichment_makes_no_second_push()
    {
        (AlertWalk walk, string usera, string person) = await StartAsync(new FilterConditions([new LabelCondition(Pick.Only("person"), null)]), alone: true);
        await using AlertWalk _ = walk;
        string red = AlsoSubscribed(walk, usera, "Person in red", RedTop);

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await DescribedAsync(walk, 1, "red", 0.9);
        walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.PorchZone]));

        BoxEvent detection = walk.EventOf(1);
        Assert.Contains(detection.Data.Keys, key => key.StartsWith(EventFacts.ZonePrefix, StringComparison.Ordinal));
        Assert.Equal((1, 0), (Told(walk, detection.Id, usera, person), Told(walk, detection.Id, usera, red)));
        Assert.Single(walk.Host.Services.GetRequiredService<NoticeLogStore>().ForEvent(detection.Id, usera, 50));
    }

    [Fact]
    public async Task An_unrelated_zone_does_not_tell_a_filter_that_zone_did_not_make_match()
    {
        // Described while the event was not yet its match by anything but the Gate: the Porch changes nothing.
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions([
            new AttributeCondition("upper_color", ["red"]),
            new ZoneCondition(Pick.Only(ZonePick.ById(AlertWalk.GateZone))),
        ]), alone: true);
        await using AlertWalk _ = walk;
        await walk.WalkAsync(walk.Track("confirmed", 1));
        await DescribedAsync(walk, 1, "red", 0.9);

        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.PorchZone]));
        Assert.Equal(0, Told(walk, walk.EventOf(1).Id, usera, filter));

        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.GateZone]));
        Assert.Equal(1, Told(walk, walk.EventOf(1).Id, usera, filter));
    }

    [Fact]
    public async Task A_subscription_paused_at_the_start_that_needs_no_enrichment_is_not_told_by_one()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(PersonOrRedTop, pausedFor: TimeSpan.FromSeconds(30));
        await using AlertWalk _ = walk;
        await walk.WalkAsync(walk.Track("confirmed", 1));
        walk.Host.Time.Advance(TimeSpan.FromMinutes(1));

        await DescribedAsync(walk, 1, "red", 0.9);

        Assert.Equal(0, Told(walk, walk.EventOf(1).Id, usera, filter));
    }

    private static int Told(AlertWalk walk, string eventId, string usera, string filter) =>
        walk.Host.Services.GetRequiredService<NoticeLogStore>().ForEvent(eventId, usera, 50).Count(row => row.FilterId == filter);

    [Fact]
    public async Task A_subscription_on_red_top_is_told_once_when_the_enrichment_makes_the_detection_match()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions(
            [new LabelCondition(Pick.Only("person"), null), new AttributeCondition("upper_color", ["red"])]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        BoxEvent detection = walk.EventOf(1);
        Assert.Equal(0, Told(walk, detection.Id, usera, filter));

        // The first description says blue: nothing. A surer one says red: told once, then never again for this track.
        await DescribedAsync(walk, 1, "blue", 0.6);
        Assert.Equal(0, Told(walk, detection.Id, usera, filter));
        await DescribedAsync(walk, 1, "red", 0.7);
        Assert.Equal(1, Told(walk, detection.Id, usera, filter));
        await DescribedAsync(walk, 1, "red", 0.9);
        await walk.WalkAsync(walk.Track("updated", 1));

        Assert.Equal(1, Told(walk, detection.Id, usera, filter));
    }

    [Fact]
    public async Task A_filter_that_needs_no_enrichment_is_told_at_the_start_and_not_again_by_one()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions([new LabelCondition(Pick.Only("person"), null)]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        BoxEvent detection = walk.EventOf(1);
        Assert.Equal(1, Told(walk, detection.Id, usera, filter));

        await DescribedAsync(walk, 1, "red", 0.8);

        Assert.Equal(1, Told(walk, detection.Id, usera, filter));
    }

    [Theory]
    [InlineData("person", "started")]
    [InlineData("vehicle", "enriched")]
    public async Task An_or_filter_tells_one_track_once_at_the_start_or_else_when_described(string label, string phase)
    {
        // "<label> OR red top": a person in red passes at its start when the label is a person's, else only once it is described.
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions(
            [new AnyOfCondition([[new LabelCondition(Pick.Only(label), null)], [new AttributeCondition("upper_color", ["red"])]])]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await DescribedAsync(walk, 1, "red", 0.8);
        await DescribedAsync(walk, 1, "red", 0.9);

        NoticeLogRow told = Assert.Single(walk.Host.Services.GetRequiredService<NoticeLogStore>().ForEvent(walk.EventOf(1).Id, usera, 50), row => row.FilterId == filter);
        Assert.Equal(phase, told.Phase);
    }

    [Fact]
    public async Task A_zone_entered_after_the_description_tells_the_subscription_then()
    {
        // "person, red top, in the Gate": described outside the Gate it does not pass; entering the Gate later makes the one event pass.
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions([
            new LabelCondition(Pick.Only("person"), null),
            new AttributeCondition("upper_color", ["red"]),
            new ZoneCondition(Pick.Only(ZonePick.ById(AlertWalk.GateZone))),
        ]), alone: true);
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await DescribedAsync(walk, 1, "red", 0.8);
        BoxEvent detection = walk.EventOf(1);
        Assert.Equal(0, Told(walk, detection.Id, usera, filter));

        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.GateZone]));
        Assert.Equal(1, Told(walk, detection.Id, usera, filter));
        Assert.Contains(EnrichedEvents.Key, walk.EventOf(1).Data.Keys);

        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.GateZone]));
        Assert.Equal(1, Told(walk, detection.Id, usera, filter));
    }

    [Fact]
    public async Task A_person_who_entered_the_zone_before_the_description_is_told_once_on_the_channel()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions([new AnyOfCondition(
        [
            [new LabelCondition(Pick.Only("person"), null), new ZoneCondition(Pick.Only(ZonePick.ById(AlertWalk.GateZone)))],
            [new AttributeCondition("upper_color", ["red"])],
        ])]));
        await using AlertWalk _ = walk;

        await walk.WalkAsync(walk.Track("confirmed", 1));
        await walk.WalkAsync(walk.Track("updated", 1, entered: [AlertWalk.GateZone]));
        await DescribedAsync(walk, 1, "red", 0.8);

        // The Gate's own alert told her of this track on her channel when it entered: the description adds no second push.
        NoticeLogRow[] rows = [.. walk.Host.Services.GetRequiredService<NoticeLogStore>().ForEvent(walk.EventOf(1).Id, usera, 50)];
        Assert.Single(rows);
        Assert.Equal(0, Told(walk, walk.EventOf(1).Id, usera, filter));
    }

    [Fact]
    public async Task A_retired_appearance_event_tells_no_one()
    {
        (AlertWalk walk, string usera, string filter) = await StartAsync(new FilterConditions([new CameraCondition(Pick.Only("gate"))]));
        await using AlertWalk _ = walk;
        var old = new BoxEvent("000000000001aaaa", AnalysisSources.ServerAnalytics, "appearance", "gate", EventSeverity.Info, walk.Host.Time.GetUtcNow(), null, "Smart search: seen", new Dictionary<string, string>());

        await walk.HandleAsync(new EventChange(old, EventPhase.Started));

        Assert.Equal(0, Told(walk, old.Id, usera, filter));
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
