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
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1f Task 14: a read on a module's list is told through the filters with that list's <c>list_match</c>, each subscriber at the
/// filter's urgency, held by the list's own cooldown per list, vehicle and camera (D14) and never by the camera's break. The
/// plate events are as the plates module's ingest writes them. Plates are synthetic strings in a made-up format.
/// </summary>
public sealed class ListMatchNoticeTests
{
    private const string Plate = "QX7KZ93";
    private const string Person = "onvif_profile_m.person";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private sealed record Box(AlertWalk Walk, string Anna, string List, string Vehicle) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Walk.DisposeAsync();
    }

    /// <summary>
    /// Anna, who sees every camera, follows the filter of the list "Banned" (its one condition: <c>list_match</c> on it) and, on the camera
    /// "Drive" (no detector of ours), the camera's own person events. A grey van is on the list.
    /// </summary>
    private static async Task<Box> StartAsync()
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions);
        IServiceProvider services = walk.Host.Services;
        AlertWalk.AddCamera(walk.Host, "drive", "Drive");
        UserRecord anna = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("anna", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        NotificationStore notifications = services.GetRequiredService<NotificationStore>();
        notifications.Save(anna.Id, [.. notifications.Rules(anna.Id, isAdmin: false).Select(row => row.Trigger == Person ? row with { Push = true } : row)], CameraScope.All);
        CountedBox.Set(services, [new CountedEvent(EventSource.OnvifProfileM, CameraEventKinds.Person)]);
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

        ListStore lists = services.GetRequiredService<ListStore>();
        IdentityStore people = services.GetRequiredService<IdentityStore>();
        IdentityList list = lists.Create("plates", "Banned")!;
        Identity van = people.Create("plates", "plate", "Grey van", "admin");
        Assert.NotNull(people.AddMember("plates", van.Id, "plate_text", Plate, Bullseye.Control.Domain.Tier2.EnrichmentText.Fold(Plate)));
        Assert.True(lists.AddMember("plates", list.Id, van.Id, "admin"));
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(anna.Id, "Banned", new FilterConditions([new ListMatchCondition([list.Id])]));
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), anna.Id, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));
        return new Box(walk, anna.Id, list.Id, van.Id);
    }

    /// <summary>A plate event as the ingest writes it at a track's first read: on the list unless <paramref name="listed"/> is false.</summary>
    private static async Task<BoxEvent> ReadAsync(Box box, string camera = "drive", double confidence = 0.95, bool low = false, bool listed = true, bool quiet = false,
        bool uncalibrated = false)
    {
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        string readId = GlobalIds.New(now, Random);
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.TextData] = Plate,
            [EnrichmentIngest.ConfidenceData] = confidence.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
            [EnrichmentIngest.EnrichmentData] = readId,
            [EnrichmentIngest.ObjectData] = GlobalIds.New(now, Random),
            [ListMatchCondition.DataKey] = listed ? JsonSerializer.Serialize(new[] { box.List }) : "[]",
        };
        if (listed)
        {
            data[ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { [box.List] = box.Vehicle });
        }

        if (low)
        {
            data[EnrichmentIngest.LowData] = "true";
        }

        if (quiet)
        {
            data[ListMatchCondition.QuietKey] = "true";
        }

        if (uncalibrated)
        {
            data[FilterEvent.UncalibratedKey] = "true";
        }

        var e = new BoxEvent(EventIds.New(now, Random), AnalysisSources.ServerAnalytics, "plate", camera, EventSeverity.Info, now, null, "Licence plates: read", data);
        await box.Walk.HandleAsync(new EventChange(e, EventPhase.Started));
        return e;
    }

    private static List<Notice> Pushes(Box box) => [.. box.Walk.Push.Calls.Where(call => call.UserId == box.Anna).Select(call => call.Notice)];

    [Fact]
    public async Task A_read_of_a_listed_plate_fires_its_lists_filter()
    {
        await using Box box = await StartAsync();

        BoxEvent e = await ReadAsync(box);

        Notice push = Assert.Single(Pushes(box));
        Assert.Equal(NotificationTriggers.ForListMatch(box.List), push.Trigger);
        Assert.Equal($"{Plate} on Banned", push.Title);
        Assert.StartsWith("Drive, ", push.Body, StringComparison.Ordinal);
        Assert.EndsWith(", 95% sure.", push.Body, StringComparison.Ordinal);
        // The crop is an address the device fetches with the user's session, never the picture in the payload (1d Q17).
        Assert.Equal($"api/v1/plates/reads/{e.Data[EnrichmentIngest.EnrichmentData]}/crop", push.Image);
    }

    [Fact]
    public async Task A_read_on_no_list_tells_the_lists_filter_nothing()
    {
        await using Box box = await StartAsync();

        await ReadAsync(box, listed: false);

        Assert.Empty(Pushes(box));
    }

    [Fact]
    public async Task A_low_confidence_read_never_fires()
    {
        await using Box box = await StartAsync();

        await ReadAsync(box, confidence: 0.5, low: true);

        Assert.Empty(Pushes(box));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_or_filter_passed_by_its_other_branch_sends_no_list_notice_for_an_uncalibrated_read(bool uncalibrated)
    {
        // "on the camera Drive OR on the list": the read passes by its camera branch, so only the list notice itself can hold an uncalibrated read.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (Filter? either, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Anna, "Drive or Banned", new FilterConditions([new AnyOfCondition(
        [
            [new CameraCondition(Pick.Only("drive"))],
            [new ListMatchCondition([box.List])],
        ])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), box.Anna, either!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));

        await ReadAsync(box, uncalibrated: uncalibrated);

        int listNotices = Pushes(box).Count(push => push.Trigger == NotificationTriggers.ForListMatch(box.List));
        Assert.Equal(uncalibrated, listNotices == 0);
    }

    [Fact]
    public async Task A_re_index_read_of_old_footage_never_fires()
    {
        await using Box box = await StartAsync();

        await ReadAsync(box, quiet: true);

        Assert.Empty(Pushes(box));
    }

    [Fact]
    public async Task A_second_match_of_the_same_plate_on_the_same_camera_within_the_cooldown_is_held_and_counted()
    {
        await using Box box = await StartAsync();
        ListStore lists = box.Walk.Host.Services.GetRequiredService<ListStore>();
        Assert.True(lists.Update(box.List, "Banned", TimeSpan.FromMinutes(2), null));

        await ReadAsync(box);
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(30));
        await ReadAsync(box);
        // Another camera has a cooldown of its own.
        await ReadAsync(box, camera: "gate");
        Assert.Equal(2, Pushes(box).Count);

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await ReadAsync(box);

        List<Notice> pushes = Pushes(box);
        Assert.Equal(3, pushes.Count);
        Assert.Equal($"{Plate} on Banned (and 1 more on Drive)", pushes[^1].Title);
    }

    [Fact]
    public async Task Without_a_cooldown_of_its_own_a_list_follows_the_cameras_break_time()
    {
        await using Box box = await StartAsync();
        box.Walk.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("drive", new SettingsLayer { NotificationBreakTime = TimeSpan.FromMinutes(10) });

        await ReadAsync(box);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(5));
        await ReadAsync(box);
        Assert.Single(Pushes(box));

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        await ReadAsync(box);
        Assert.Equal(2, Pushes(box).Count);
    }

    [Fact]
    public async Task The_camera_break_time_never_holds_a_list_match()
    {
        await using Box box = await StartAsync();
        box.Walk.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("drive", new SettingsLayer { NotificationBreakTime = TimeSpan.FromMinutes(10) });
        Assert.True(box.Walk.Host.Services.GetRequiredService<ListStore>().Update(box.List, "Banned", TimeSpan.Zero, null));

        await ReadAsync(box);
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(5));
        await ReadAsync(box);

        Assert.Equal(2, Pushes(box).Count);
    }

    [Fact]
    public async Task A_person_alert_seconds_before_does_not_hide_a_list_match()
    {
        await using Box box = await StartAsync();

        await box.Walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "drive");
        Assert.Equal(Person, Assert.Single(Pushes(box)).Trigger);
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await ReadAsync(box);

        Assert.Equal([Person, NotificationTriggers.ForListMatch(box.List)], Pushes(box).Select(push => push.Trigger));
    }

    [Fact]
    public async Task A_better_read_of_the_same_track_tells_no_one_twice()
    {
        await using Box box = await StartAsync();
        BoxEvent first = await ReadAsync(box);

        var better = new Dictionary<string, string>(first.Data, StringComparer.Ordinal)
        {
            [EnrichmentIngest.ConfidenceData] = "0.990",
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random),
        };
        await box.Walk.HandleAsync(new EventChange(first with { Data = better }, EventPhase.Updated)
        {
            NewFacts = [EnrichmentIngest.ConfidenceData, EnrichmentIngest.EnrichmentData],
        });

        Assert.Single(Pushes(box));
    }

    [Fact]
    public async Task A_low_first_read_made_good_by_a_better_one_fires_then()
    {
        await using Box box = await StartAsync();
        BoxEvent first = await ReadAsync(box, confidence: 0.5, low: true);

        var better = new Dictionary<string, string>(first.Data, StringComparer.Ordinal)
        {
            [EnrichmentIngest.ConfidenceData] = "0.970",
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random),
        };
        better.Remove(EnrichmentIngest.LowData);
        await box.Walk.HandleAsync(new EventChange(first with { Data = better }, EventPhase.Updated)
        {
            NewFacts = [EnrichmentIngest.ConfidenceData, EnrichmentIngest.EnrichmentData],
        });

        Assert.Equal($"{Plate} on Banned", Assert.Single(Pushes(box)).Title);
    }

    [Fact]
    public async Task A_filter_of_a_list_or_a_person_still_tells_its_person_events()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord bob = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("bob", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        var either = new FilterConditions([new AnyOfCondition([[new ListMatchCondition([box.List])], [new KindCondition(Bullseye.Control.Domain.Alerts.Pick.Only(CameraEventKinds.Person))]])]);
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(bob.Id, "Banned or a person", either);
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random), bob.Id, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));

        await box.Walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "drive");
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await ReadAsync(box);

        Assert.Equal([Person, NotificationTriggers.ForListMatch(box.List)], box.Walk.Push.Calls.Where(call => call.UserId == bob.Id).Select(call => call.Notice.Trigger));
    }

    [Fact]
    public async Task A_list_made_in_the_app_pushes_its_creator_a_read_the_ingest_recorded()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        services.GetRequiredService<SettingsStore>().SaveCamera("drive", new SettingsLayer { Plates = true });
        await box.Walk.Host.SignInAsync();
        UserRecord admin = services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        using HttpResponseMessage made = await box.Walk.Host.Client.PostAsJsonAsync("api/v1/plates/lists", new { name = "VIP" });
        string list = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        using HttpResponseMessage added = await box.Walk.Host.Client.PostAsJsonAsync($"api/v1/plates/lists/{list}/members", new { text = "AB1234" });
        string vehicle = (await added.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("identityId").GetString()!;

        // The event as the ingest records it: through the open events, whose change on the bus is what the dispatcher gets.
        var changes = new List<EventChange>();
        using IDisposable listening = services.GetRequiredService<IEventBus>().Subscribe("list-test", (change, _) =>
        {
            lock (changes)
            {
                changes.Add(change);
            }

            return ValueTask.CompletedTask;
        });
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        services.GetRequiredService<OpenEvents>().Record(new BoxEvent(EventIds.New(now, Random), AnalysisSources.ServerAnalytics, "plate", "drive", EventSeverity.Info,
            now.AddSeconds(-5), now, "Licence plates: read", new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [EnrichmentIngest.TextData] = "AB1234",
                [EnrichmentIngest.ConfidenceData] = "0.930",
                [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
                [ListMatchCondition.DataKey] = JsonSerializer.Serialize(new[] { list }),
                [ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { [list] = vehicle }),
            }));
        EventChange recorded = await WaitForAsync(changes);
        await services.GetRequiredService<NotificationDispatcher>().HandleAsync(recorded, CancellationToken.None);

        Assert.Equal(EventPhase.Started, recorded.Phase);
        Assert.Equal("AB1234 on VIP", Assert.Single(box.Walk.Push.Calls, call => call.UserId == admin.Id).Notice.Title);
    }

    private static async Task<EventChange> WaitForAsync(List<EventChange> changes)
    {
        for (int i = 0; i < 200; i++)
        {
            lock (changes)
            {
                if (changes.Count > 0)
                {
                    return changes[0];
                }
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("No change reached the bus.");
    }

    [Fact]
    public async Task A_camera_scoped_user_on_the_lists_filter_is_told_only_of_their_own_cameras()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord carl = services.GetRequiredService<AccountStore>().CreateUser(new NewUser("carl", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.NoneExcept("drive"), CameraScope.None, "a-long-enough-password"));
        string filterId = services.GetRequiredService<SubscriptionStore>().All().Single(subscription => subscription.UserId == box.Anna
            && services.GetRequiredService<FilterStore>().Find(subscription.FilterId)!.Name == "Banned").FilterId;
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random), carl.Id, filterId, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));

        await ReadAsync(box, camera: "gate");
        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == carl.Id);

        await ReadAsync(box, camera: "drive");
        Assert.Equal("drive", Assert.Single(box.Walk.Push.Calls, call => call.UserId == carl.Id).Notice.CameraId);
        Assert.Equal(2, Pushes(box).Count);
    }

    [Fact]
    public async Task A_subscriber_without_plates_is_told_of_no_list_match_nor_a_plate_text_match()
    {
        // Review, 2026-11-11 (permissions layer 1): a notice of a plate goes only to a user who views plates at send time.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord nora = services.GetRequiredService<AccountStore>().CreateUser(new NewUser("nora", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password")
        {
            Features = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.None },
        });
        FilterStore filters = services.GetRequiredService<FilterStore>();
        string listFilter = services.GetRequiredService<SubscriptionStore>().All().Single(subscription => subscription.UserId == box.Anna
            && filters.Find(subscription.FilterId)!.Name == "Banned").FilterId;
        (Filter? text, _) = filters.AddPublic(box.Anna, "Grey van by its plate", new FilterConditions([new TextMatchCondition(Plate)]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        foreach ((string user, string filter) in new[] { (nora.Id, listFilter), (nora.Id, text!.Id), (box.Anna, text.Id) })
        {
            Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
                GlobalIds.New(now, Random), user, filter, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
            {
                FollowsLevel = true,
                Nudge = 0,
            }));
        }

        await ReadAsync(box);

        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == nora.Id);
        Assert.NotEmpty(Pushes(box));
    }

    [Fact]
    public void A_list_match_counts_towards_the_hourly_cap()
    {
        var coalescer = new NoticeCoalescer();
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(20000);
        string list = NotificationTriggers.ForListMatch("l-banned");
        for (int i = 0; i < NoticeCoalescer.MaxPerHour; i++)
        {
            Assert.True(coalescer.Offer("anna", list, "gate", now.AddSeconds(i)).Send);
        }

        CoalesceDecision over = coalescer.Offer("anna", list, "gate", now.AddMinutes(2));
        Assert.False(over.Send);
        Assert.True(over.Summarise);
        // It shares the camera events' bucket: a person alert is held by the same cap.
        Assert.False(coalescer.Offer("anna", "server_analytics.person", "drive", now.AddMinutes(3)).Send);
        Assert.True(coalescer.Offer("anna", list, "gate", now.AddHours(1).AddMinutes(1)).Send);
    }

    [Fact]
    public void A_lists_cooldown_survives_a_restart()
    {
        using var harness = new LogsHarness();
        string path = Path.Combine(harness.Directory.Path, ControlDatabase.FileName);
        DateTimeOffset now = harness.Time.GetUtcNow();
        string list, vehicle;
        using (ControlDatabase before = ControlDatabase.Open(path))
        {
            list = new ListStore(before, harness.Time).Create("plates", "Banned")!.Id;
            vehicle = new IdentityStore(before, harness.Time).Create("plates", "plate", null, "admin").Id;
            Assert.True(new ListCooldowns(before).Offer(list, vehicle, "drive", now, TimeSpan.FromMinutes(2)).Push);
        }

        using ControlDatabase after = ControlDatabase.Open(path);
        var cooldowns = new ListCooldowns(after);

        Assert.False(cooldowns.Offer(list, vehicle, "drive", now.AddSeconds(30), TimeSpan.FromMinutes(2)).Push);
        Assert.Equal(new ListCooldownDecision(true, 1), cooldowns.Offer(list, vehicle, "drive", now.AddMinutes(3), TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public void A_list_match_is_held_by_neither_the_cameras_break_nor_the_five_minute_window()
    {
        var coalescer = new NoticeCoalescer();
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(20000);
        TimeSpan breakTime = TimeSpan.FromMinutes(10);
        string list = NotificationTriggers.ForListMatch("l-banned");

        Assert.True(coalescer.Offer("anna", "server_analytics.person", "gate", now, breakTime).Send);
        Assert.True(coalescer.Offer("anna", list, "gate", now.AddSeconds(2), breakTime).Send);
        // A second car of the same list a minute later: the list's cooldown decides, not the window.
        Assert.True(coalescer.Offer("anna", list, "gate", now.AddSeconds(60), breakTime).Send);
        // And a list match starts no break of the camera's.
        var fresh = new NoticeCoalescer();
        Assert.True(fresh.Offer("anna", list, "gate", now, breakTime).Send);
        Assert.True(fresh.Offer("anna", "server_analytics.person", "gate", now.AddSeconds(1), breakTime).Send);
        Assert.True(NotificationTriggers.IsAboutACamera(list));
        Assert.False(NotificationTriggers.IsHeldByTheBreak(list));
    }
}
