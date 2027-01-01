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
using Bullseye.Control.Domain.Tier2;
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
/// A read on a module's list is told through the filters with that list's <c>list_match</c>, each subscriber at the
/// filter's urgency, held by the list's own cooldown per list, vehicle and camera and never by the camera's break. The
/// plate events are as the plates module's ingest writes them. Plates are synthetic strings in a made-up format.
/// </summary>
public sealed class ListMatchNoticeTests
{
    private const string Plate = "QX7KZ93";
    private const string Person = "onvif_profile_m.person";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private sealed record Box(AlertWalk Walk, string Usera, string List, string Vehicle) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Walk.DisposeAsync();
    }

    /// <summary>
    /// Usera, who sees every camera, follows the filter of the list "Banned" (its one condition: <c>list_match</c> on it) and, on the camera
    /// "Drive" (no detector of ours), the camera's own person events. A grey van is on the list.
    /// </summary>
    private static async Task<Box> StartAsync()
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions);
        IServiceProvider services = walk.Host.Services;
        AlertWalk.AddCamera(walk.Host, "drive", "Drive");
        UserRecord usera = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));
        NotificationStore notifications = services.GetRequiredService<NotificationStore>();
        notifications.Save(usera.Id, [.. notifications.Rules(usera.Id, isAdmin: false).Select(row => row.Trigger == Person ? row with { Push = true } : row)], CameraScope.All);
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
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(usera.Id, "Banned", new FilterConditions([new ListMatchCondition([list.Id])]));
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), usera.Id, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));
        return new Box(walk, usera.Id, list.Id, van.Id);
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

    private static List<Notice> Pushes(Box box) => [.. box.Walk.Push.Calls.Where(call => call.UserId == box.Usera).Select(call => call.Notice)];

    [Fact]
    public async Task A_read_of_a_listed_plate_fires_its_lists_filter()
    {
        await using Box box = await StartAsync();

        BoxEvent e = await ReadAsync(box);

        Notice push = Assert.Single(Pushes(box));
        Assert.Equal(NotificationTriggers.ForListMatch(box.List), push.Trigger);
        // The vehicle has a name: it stands where a person's would, and the plate says how it was known.
        Assert.Equal("Grey van on Banned", push.Title);
        Assert.StartsWith("Drive, ", push.Body, StringComparison.Ordinal);
        Assert.EndsWith($", {Plate}, 95% sure.", push.Body, StringComparison.Ordinal);
        // The crop is an address the device fetches with the user's session, never the picture in the payload.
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
        (Filter? either, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Drive or Banned", new FilterConditions([new AnyOfCondition(
        [
            [new CameraCondition(Pick.Only("drive"))],
            [new ListMatchCondition([box.List])],
        ])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), box.Usera, either!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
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

    /// <summary>
    /// The rule is the list's, whichever module the read is of: a read held quiet tells no one while old footage is read again over it, and once
    /// when a live look holds it without the mark, its plate and its crop as they were.
    /// </summary>
    [Fact]
    public async Task A_read_that_is_no_longer_quiet_rings_once_by_its_list()
    {
        await using Box box = await StartAsync();
        OpenEvents log = box.Walk.Host.Services.GetRequiredService<OpenEvents>();
        BoxEvent held = await ReadAsync(box, quiet: true);
        async Task<BoxEvent> ReadAgainAsync(bool quiet, string? crop = null)
        {
            var data = held.Data.Where(fact => fact.Key != ListMatchCondition.QuietKey).ToDictionary(StringComparer.Ordinal);
            data[EnrichmentIngest.EnrichmentData] = crop ?? data[EnrichmentIngest.EnrichmentData];
            if (quiet)
            {
                data[ListMatchCondition.QuietKey] = "true";
            }

            box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(4));
            BoxEvent revised = log.Revise(held, held with { Data = data }, past: quiet);
            await box.Walk.WalkAsync();
            return revised;
        }

        held = await ReadAgainAsync(quiet: true, "another-crop");
        Assert.Empty(Pushes(box));

        held = await ReadAgainAsync(quiet: false);
        Assert.Equal(NotificationTriggers.ForListMatch(box.List), Assert.Single(Pushes(box)).Trigger);

        held = await ReadAgainAsync(quiet: false, "a-better-crop");
        Assert.Single(Pushes(box));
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
        Assert.Equal("Grey van on Banned (and 1 more on Drive)", pushes[^1].Title);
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

        Assert.Equal("Grey van on Banned", Assert.Single(Pushes(box)).Title);
    }

    [Fact]
    public async Task A_listed_vehicle_without_a_name_is_told_by_its_plate_alone()
    {
        await using Box box = await StartAsync();
        Assert.True(box.Walk.Host.Services.GetRequiredService<IdentityStore>().Rename(box.Vehicle, null));

        await ReadAsync(box);

        Notice push = Assert.Single(Pushes(box));
        Assert.Equal($"{Plate} on Banned", push.Title);
        Assert.DoesNotContain(Plate, push.Body, StringComparison.Ordinal);
    }

    /// <summary>A filter that names the grey van, or has it in an "or" with the camera "Drive", followed by <paramref name="user"/>.</summary>
    private static void FollowsTheVan(Box box, string user, bool orTheCamera = false, string? and = null)
    {
        FilterCondition van = new IdentityMatchCondition(and is null ? [box.Vehicle] : [box.Vehicle, and]);
        Follow(box, user, orTheCamera ? "Drive or our cars" : "Our cars", orTheCamera ? new AnyOfCondition([[new CameraCondition(Pick.Only("drive"))], [van]]) : van);
    }

    private static void Follow(Box box, string user, string name, FilterCondition condition, TimeSpan? atMostOnceEvery = null)
    {
        IServiceProvider services = box.Walk.Host.Services;
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, name, new FilterConditions([condition]));
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random), user, filter!.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
            Break = atMostOnceEvery,
        }));
    }

    /// <summary>A plate event on no list that names the grey van, of a car's track the log holds.</summary>
    private static Task<BoxEvent> NamedReadAsync(Box box, params string[] flags) => ReadOfAsync(box, listed: false, flags);

    /// <summary>The same, as the ingest writes it for a vehicle that is on the list and has a name.</summary>
    private static Task<BoxEvent> ListedAndNamedReadAsync(Box box, params string[] flags) => ReadOfAsync(box, listed: true, flags);

    private static async Task<BoxEvent> ReadOfAsync(Box box, bool listed, string[] flags, Dictionary<string, string>? more = null)
    {
        IServiceProvider services = box.Walk.Host.Services;
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        string objectId = GlobalIds.New(now, Random);
        LogsHarness.PutObject(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, "drive", AnalysisSources.ServerAnalytics, DetectorLabels.Vehicle, null, now, null, null, 0.9, "t", null, null, now));
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.TextData] = Plate,
            [EnrichmentIngest.ConfidenceData] = "0.950",
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
            [EnrichmentIngest.ObjectData] = objectId,
            [ListMatchCondition.DataKey] = "[]",
            [IdentityMatchCondition.DataKey] = box.Vehicle,
        };
        if (listed)
        {
            data[ListMatchCondition.DataKey] = JsonSerializer.Serialize(new[] { box.List });
            data[ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { [box.List] = box.Vehicle });
        }

        foreach (string flag in flags)
        {
            data[flag] = "true";
        }

        foreach ((string key, string value) in more ?? [])
        {
            data[key] = value;
        }

        var e = new BoxEvent(EnrichmentIngest.EventIdOf("plates", objectId), AnalysisSources.ServerAnalytics, "plate", "drive", EventSeverity.Info, now, null, "Licence plates: read", data);
        await box.Walk.HandleAsync(new EventChange(e, EventPhase.Started));
        return e;
    }

    /// <summary>A surer read of the same pass, a few seconds on, with what <paramref name="change"/> makes of it.</summary>
    private static async Task<BoxEvent> SurerReadAsync(Box box, BoxEvent first, Action<Dictionary<string, string>>? change = null)
    {
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(4));
        var better = new Dictionary<string, string>(first.Data, StringComparer.Ordinal)
        {
            [EnrichmentIngest.ConfidenceData] = "0.990",
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random),
        };
        change?.Invoke(better);
        BoxEvent revised = first with { Data = better };
        await box.Walk.HandleAsync(new EventChange(revised, EventPhase.Updated)
        {
            NewFacts = [.. better.Where(fact => !first.Data.TryGetValue(fact.Key, out string? held) || held != fact.Value).Select(fact => fact.Key)],
        });
        return revised;
    }

    [Fact]
    public async Task A_filter_of_a_vehicle_a_list_alone_names_says_nothing_of_a_read_that_is_another_vehicles()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        IdentityStore vehicles = services.GetRequiredService<IdentityStore>();
        Identity contractor = vehicles.Create("plates", "plate", "Contractor", "admin");
        Assert.NotNull(vehicles.AddMember("plates", contractor.Id, "plate_text", "QX7KZ9?", Bullseye.Control.Domain.Tier2.EnrichmentText.Fold("QX7KZ9?")));
        Follow(box, box.Usera, "Contractor", new IdentityMatchCondition([contractor.Id]));

        // The read is the van's, and names the contractor beside a list, as one stored before the lists followed whose it is.
        await ReadOfAsync(box, listed: false, [], new() { [ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { ["gone"] = contractor.Id }) });
        Assert.Empty(Pushes(box));

        // The same filter tells of a read of the contractor's own.
        await ReadOfAsync(box, listed: false, [], new() { [IdentityMatchCondition.DataKey] = contractor.Id });
        Assert.StartsWith("Contractor", Assert.Single(Pushes(box)).Title, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_filter_of_a_plate_by_its_text_tells_of_a_fresh_read_and_not_of_one_of_old_footage(bool orTheCamera)
    {
        await using Box box = await StartAsync();
        FilterCondition text = new TextMatchCondition(Plate);
        Follow(box, box.Usera, "By its plate", orTheCamera ? new AnyOfCondition([[new CameraCondition(Pick.Only("drive"))], [text]]) : text);

        await ReadOfAsync(box, listed: false, [ListMatchCondition.QuietKey]);
        Assert.Empty(Pushes(box));

        await ReadOfAsync(box, listed: false, []);
        Assert.Single(Pushes(box));
    }

    /// <summary>
    /// A re-index up to now reaches a car that is still in view, whose live look waits to be tried again: the pass tells once, by its own read.
    /// </summary>
    [Fact]
    public async Task A_re_index_over_a_car_in_view_keeps_its_pass_from_telling_no_one()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        box.Walk.Save(box.Walk.Layer with { Plates = true });
        Follow(box, box.Usera, "By its plate", new TextMatchCondition(Plate));
        Tier2JobStore jobs = services.GetRequiredService<Tier2JobStore>();
        ITier2Results plates = services.GetRequiredService<IReadOnlyList<ITier2Results>>().Single(results => results.ModuleId == "plates");
        async Task ReadAllAsync()
        {
            while (jobs.Ready() is [{ } next, ..])
            {
                Tier2QueuedJob job = jobs.Claim(next.Id)!;
                var reply = new Bullseye.Contracts.Ai.Tier2Reply { JobId = job.Id, State = "done", WallSeconds = 1 };
                reply.Enrichments.Add(new Bullseye.Contracts.Ai.Enrichment
                {
                    Kind = "plate",
                    Model = "ocr",
                    ModelVersion = "v1",
                    ValueJson = JsonSerializer.Serialize(new { text = Plate }),
                    Confidence = 0.95,
                    AtUnixMs = job.From.ToUnixTimeMilliseconds(),
                });
                plates.Accept(job, reply);
                jobs.Complete(job.Id);
                await box.Walk.WalkAsync();
            }
        }

        await box.Walk.WalkAsync(box.Walk.Track("confirmed", 1, "vehicle"));
        ObjectRow car = box.Walk.ObjectOf(1);
        ReindexRun run = services.GetRequiredService<ReindexJobs>().Start("gate", "plates", car.Start.AddMinutes(-1), car.Start.AddMinutes(1), new GrantRequester(box.Usera, "Usera", "192.0.2.5"));
        await ReadAllAsync();
        int before = Pushes(box).Count(TellsThePlate);
        await box.Walk.WalkAsync(box.Walk.Track("ended", 1, "vehicle", ended: true));
        jobs.Enqueue(car.Id, "gate", "plates", Tier2Classes.Detection, car.Start, car.Start.AddSeconds(5));
        await ReadAllAsync();

        Assert.Equal((0, 0, 1), (run.Total, before, Pushes(box).Count(TellsThePlate)));

        static bool TellsThePlate(Notice push) => push.Body.Contains(Plate, StringComparison.Ordinal);
    }

    /// <summary>Who tells of one car that passes at 0 s, 30 s, 2 min and 6 min, by the filters its owner follows.</summary>
    [Theory]
    [InlineData("the list", "list, -, list, list")]
    [InlineData("the name", "name, -, -, name")]
    [InlineData("the list and the name", "name, -, list, name")]
    [InlineData("the list and the name once an hour", "name, -, list, list")]
    [InlineData("two of the name", "name, -, -, name")]
    [InlineData("two of the name, one once an hour", "name, -, -, name")]
    public async Task Each_pass_of_a_car_rings_once_and_a_filter_that_is_held_never_keeps_another_from_telling(string followed, string expected)
    {
        await using Box box = await StartAsync();
        FilterCondition van = new IdentityMatchCondition([box.Vehicle]);
        if (followed != "the list")
        {
            Follow(box, box.Usera, "Our cars", van, followed.EndsWith("once an hour", StringComparison.Ordinal) ? TimeSpan.FromHours(1) : null);
        }

        if (followed.StartsWith("two", StringComparison.Ordinal))
        {
            Follow(box, box.Usera, "The van again", van);
        }

        string TellsOf(Notice? push) => push is null ? "-" : NotificationTriggers.ListOf(push.Trigger) is null ? "name" : "list";
        var told = new List<string>();
        TimeSpan at = TimeSpan.Zero;
        foreach (int seconds in new[] { 0, 30, 120, 360 })
        {
            box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(seconds) - at);
            at = TimeSpan.FromSeconds(seconds);
            int before = Pushes(box).Count;
            await ReadOfAsync(box, listed: followed.StartsWith("the list", StringComparison.Ordinal), []);
            Assert.InRange(Pushes(box).Count - before, 0, 1);
            told.Add(TellsOf(Pushes(box).Skip(before).FirstOrDefault()));
        }

        Assert.Equal(expected, string.Join(", ", told));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_better_read_of_the_same_pass_rings_no_second_time_by_another_filter(bool byTheList)
    {
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);
        if (!byTheList)
        {
            Follow(box, box.Usera, "By its plate", new TextMatchCondition(Plate));
        }

        BoxEvent first = await ReadOfAsync(box, listed: byTheList, []);
        Assert.Single(Pushes(box));
        await SurerReadAsync(box, first);

        Assert.Equal("Grey van, Drive", Assert.Single(Pushes(box)).Title);
    }

    [Fact]
    public async Task A_better_read_that_names_another_vehicle_is_told_by_the_filter_that_names_it()
    {
        await using Box box = await StartAsync();
        Identity truck = box.Walk.Host.Services.GetRequiredService<IdentityStore>().Create("plates", "plate", "Red truck", "admin");
        FollowsTheVan(box, box.Usera);
        Follow(box, box.Usera, "The truck", new IdentityMatchCondition([truck.Id]));

        BoxEvent first = await NamedReadAsync(box);
        await SurerReadAsync(box, first, data => data[IdentityMatchCondition.DataKey] = truck.Id);

        Assert.Equal(["Grey van, Drive", "Red truck, Drive"], Pushes(box).Select(push => push.Title));
    }

    [Fact]
    public async Task A_held_notice_never_keeps_another_filter_from_telling_of_a_better_read()
    {
        // The filter of the plate first passes at the second read, and the camera's break holds it; the third read names the van.
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);
        Follow(box, box.Usera, "By its plate", new TextMatchCondition(Plate));
        await box.Walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "drive");
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(3));

        BoxEvent first = await NamedReadAsync(box with { Vehicle = "no-one-we-know" }, FilterEvent.UncalibratedKey);
        BoxEvent second = await SurerReadAsync(box, first, data => data.Remove(FilterEvent.UncalibratedKey));
        Assert.Equal("Drive: person", Assert.Single(Pushes(box)).Title);
        await SurerReadAsync(box, second, data => data[IdentityMatchCondition.DataKey] = box.Vehicle);

        Assert.Equal(["Drive: person", "Grey van, Drive"], Pushes(box).Select(push => push.Title));
    }

    [Fact]
    public async Task A_send_a_restart_cut_off_is_never_taken_over_by_another_filter()
    {
        // It may have reached the phone: only what a break or the person's own settings held back is free again.
        await using Box box = await StartAsync();
        NotificationStore store = box.Walk.Host.Services.GetRequiredService<NotificationStore>();
        BoxEvent first = await NamedReadAsync(box);
        Assert.True(store.TryBeginDelivery(first.Id, "updated", box.Usera, "push", box.Walk.Host.Time.GetUtcNow()));
        Assert.Equal(1, store.SettleAtStart(box.Walk.Host.Time.GetUtcNow()));

        FollowsTheVan(box, box.Usera);
        await SurerReadAsync(box, first);

        Assert.Empty(Pushes(box));
    }

    [Fact]
    public async Task A_pass_another_filter_told_of_is_not_counted_as_one_kept_back()
    {
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);
        foreach (int seconds in new[] { 0, 120, 240 })
        {
            box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(seconds));
            await ListedAndNamedReadAsync(box);
        }

        Assert.Equal(["Grey van, Drive", "Grey van on Banned", "Grey van, Drive"], Pushes(box).Select(push => push.Title));
    }

    [Fact]
    public async Task Two_filters_that_hold_the_same_pass_count_it_once()
    {
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);
        Follow(box, box.Usera, "The van again", new IdentityMatchCondition([box.Vehicle]));
        foreach (int seconds in new[] { 0, 120, 240 })
        {
            box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(seconds));
            await NamedReadAsync(box);
        }

        Assert.Equal(["Grey van, Drive", "Grey van, Drive (and 1 more)"], Pushes(box).Select(push => push.Title));
    }

    [Fact]
    public async Task A_filter_that_names_a_vehicle_tells_it_by_its_name_with_the_plate_in_the_body()
    {
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);

        BoxEvent e = await NamedReadAsync(box);

        Notice push = Assert.Single(Pushes(box));
        Assert.Equal("Grey van, Drive", push.Title);
        Assert.StartsWith("At ", push.Body, StringComparison.Ordinal);
        Assert.EndsWith($", {Plate}, 95% sure.", push.Body, StringComparison.Ordinal);
        Assert.Equal($"api/v1/plates/reads/{e.Data[EnrichmentIngest.EnrichmentData]}/crop", push.Image);

        // Without a name the plate stands in its place.
        Assert.True(box.Walk.Host.Services.GetRequiredService<IdentityStore>().Rename(box.Vehicle, null));
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await NamedReadAsync(box);
        Assert.Equal($"{Plate}, Drive", Pushes(box)[^1].Title);
        Assert.EndsWith(", 95% sure.", Pushes(box)[^1].Body, StringComparison.Ordinal);
        Assert.DoesNotContain(Plate, Pushes(box)[^1].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_named_vehicles_on_one_list_are_each_told_by_their_own_name_and_a_filter_of_one_tells_only_of_it()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        Identity truck = services.GetRequiredService<IdentityStore>().Create("plates", "plate", "Red truck", "admin");
        Assert.True(services.GetRequiredService<ListStore>().AddMember("plates", box.List, truck.Id, "admin"));
        Box other = box with { Vehicle = truck.Id };

        await ListedAndNamedReadAsync(box);
        await ListedAndNamedReadAsync(other);
        Assert.Equal(["Grey van on Banned", "Red truck on Banned"], Pushes(box).Select(push => push.Title));

        // Two minutes on, a filter that names the van alone: the van is told by it, the truck by the list still.
        FollowsTheVan(box, box.Usera);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await ListedAndNamedReadAsync(other);
        await ListedAndNamedReadAsync(box);
        Assert.Equal(["Red truck on Banned", "Grey van, Drive"], Pushes(box).Skip(2).Select(push => push.Title));
    }

    [Fact]
    public async Task A_person_alert_seconds_before_does_not_hide_a_named_vehicle()
    {
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);

        await box.Walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "drive");
        Assert.Equal(Person, Assert.Single(Pushes(box)).Trigger);
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await NamedReadAsync(box);
        Assert.Equal("Grey van, Drive", Pushes(box)[^1].Title);

        // The same vehicle again within the camera's break is held, and the camera's other events are not held by it.
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await NamedReadAsync(box);
        Assert.Equal(2, Pushes(box).Count);
    }

    [Fact]
    public async Task Two_vehicles_one_filter_names_are_each_told_though_they_come_a_minute_apart()
    {
        await using Box box = await StartAsync();
        Identity truck = box.Walk.Host.Services.GetRequiredService<IdentityStore>().Create("plates", "plate", "Red truck", "admin");
        FollowsTheVan(box, box.Usera, and: truck.Id);

        await NamedReadAsync(box);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await NamedReadAsync(box with { Vehicle = truck.Id });

        Assert.Equal(["Grey van, Drive", "Red truck, Drive"], Pushes(box).Select(push => push.Title));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_filter_the_cameras_break_holds_never_hides_a_named_vehicle(bool vanFirst)
    {
        await using Box box = await StartAsync();
        // It passes the read by its camera, and names no one the read is of.
        var other = new AnyOfCondition([[new CameraCondition(Pick.Only("drive"))], [new IdentityMatchCondition(["someone-else"])]]);
        Action[] follow = [() => Follow(box, box.Usera, "Drive or someone else", other), () => FollowsTheVan(box, box.Usera)];
        foreach (Action one in vanFirst ? follow.Reverse() : follow)
        {
            box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(1));
            one();
        }

        await box.Walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "drive");
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await NamedReadAsync(box);

        Assert.Equal((2, "Grey van, Drive"), (Pushes(box).Count, Pushes(box)[^1].Title));
    }

    [Fact]
    public async Task To_who_may_not_view_plates_a_named_vehicle_is_held_by_the_cameras_break_as_any_read_is()
    {
        // Were it sent sooner, its time alone would say that someone known was seen.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        services.GetRequiredService<AccountStore>().UpdateUser(box.Usera, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["plates"] = FeatureLevel.None }));
        FollowsTheVan(box, box.Usera, orTheCamera: true);

        await box.Walk.RaiseAsync(CameraEventSources.ProfileM, CameraEventKinds.Person, "drive");
        Assert.Single(Pushes(box));
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await NamedReadAsync(box);

        Assert.Single(Pushes(box));
    }

    [Theory]
    [InlineData(FilterEvent.LowKey, false)]
    [InlineData(FilterEvent.LowKey, true)]
    [InlineData(FilterEvent.UncalibratedKey, false)]
    [InlineData(FilterEvent.UncalibratedKey, true)]
    [InlineData(ListMatchCondition.QuietKey, false)]
    [InlineData(ListMatchCondition.QuietKey, true)]
    public async Task An_unsure_read_or_one_of_old_footage_tells_no_one_that_a_named_vehicle_was_seen(string flag, bool orTheCamera)
    {
        // As a list's: not even through the filter's other branch, whose notice would carry the name.
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera, orTheCamera);

        await NamedReadAsync(box, flag);

        Assert.Empty(Pushes(box));
    }

    [Theory]
    [InlineData(FilterEvent.LowKey)]
    [InlineData(ListMatchCondition.QuietKey)]
    public async Task An_unsure_read_never_puts_a_vehicles_name_in_the_notice_of_a_filter_that_names_another(string flag)
    {
        await using Box box = await StartAsync();
        Follow(box, box.Usera, "Drive or the truck", new AnyOfCondition([[new CameraCondition(Pick.Only("drive"))], [new IdentityMatchCondition(["the-truck"])]]));

        await NamedReadAsync(box, flag);

        Assert.Empty(Pushes(box));
    }

    [Fact]
    public async Task A_deleted_vehicles_plate_is_told_only_to_who_views_every_module_that_names_things()
    {
        // Usera views plates and not faces: of a thing that is gone no one can say any more whose it was.
        await using Box box = await StartAsync();
        box.Walk.Host.Services.GetRequiredService<AccountStore>().UpdateUser(box.Usera, new UserChange(Features: new Dictionary<string, FeatureLevel?>
        {
            ["plates"] = FeatureLevel.View,
            ["faces"] = FeatureLevel.None,
        }));
        FollowsTheVan(box, box.Usera, orTheCamera: true);
        Assert.True(box.Walk.Host.Services.GetRequiredService<IdentityStore>().Delete(box.Vehicle));

        await NamedReadAsync(box);

        Notice push = Assert.Single(Pushes(box));
        Assert.Equal("Drive or our cars", push.Title);
        Assert.DoesNotContain(Plate, push.Body, StringComparison.Ordinal);
        Assert.Null(push.Image);
    }

    [Fact]
    public async Task A_named_vehicle_whose_first_read_was_unsure_is_told_once_by_a_surer_one()
    {
        await using Box box = await StartAsync();
        FollowsTheVan(box, box.Usera);
        BoxEvent first = await NamedReadAsync(box, FilterEvent.LowKey);
        Assert.Empty(Pushes(box));

        var better = new Dictionary<string, string>(first.Data, StringComparer.Ordinal) { [EnrichmentIngest.EnrichmentData] = GlobalIds.New(box.Walk.Host.Time.GetUtcNow(), Random) };
        better.Remove(FilterEvent.LowKey);
        foreach (string confidence in new[] { "0.970", "0.990" })
        {
            better[EnrichmentIngest.ConfidenceData] = confidence;
            await box.Walk.HandleAsync(new EventChange(first with { Data = new Dictionary<string, string>(better, StringComparer.Ordinal) }, EventPhase.Updated)
            {
                NewFacts = [EnrichmentIngest.ConfidenceData, EnrichmentIngest.EnrichmentData],
            });
        }

        Assert.Equal("Grey van, Drive", Assert.Single(Pushes(box)).Title);
    }

    [Fact]
    public async Task A_vehicles_name_and_plate_are_told_only_to_who_may_view_plates_on_a_retry_too()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord nora = services.GetRequiredService<AccountStore>().CreateUser(new NewUser("nora", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password")
        { Features = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.None } });
        FollowsTheVan(box, nora.Id);
        FollowsTheVan(box, box.Usera, orTheCamera: true);
        box.Walk.Push.Outcome = _ => DeliveryOutcome.Retry;

        await NamedReadAsync(box);
        Assert.Equal("Grey van, Drive", Assert.Single(Pushes(box)).Title);

        // Usera loses plates before the retry: her filter still passes by its camera, and says no more than that.
        services.GetRequiredService<AccountStore>().UpdateUser(box.Usera, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["plates"] = FeatureLevel.None }));
        box.Walk.Push.Outcome = _ => DeliveryOutcome.Sent;
        box.Walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);

        Notice again = Pushes(box)[^1];
        Assert.Equal((2, "Drive or our cars"), (Pushes(box).Count, again.Title));
        Assert.DoesNotContain(Plate, again.Title + again.Body, StringComparison.Ordinal);
        Assert.Null(again.Image);
        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == nora.Id);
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
        string filterId = services.GetRequiredService<SubscriptionStore>().All().Single(subscription => subscription.UserId == box.Usera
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
        string listFilter = services.GetRequiredService<SubscriptionStore>().All().Single(subscription => subscription.UserId == box.Usera
            && filters.Find(subscription.FilterId)!.Name == "Banned").FilterId;
        (Filter? text, _) = filters.AddPublic(box.Usera, "Grey van by its plate", new FilterConditions([new TextMatchCondition(Plate)]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        foreach ((string user, string filter) in new[] { (nora.Id, listFilter), (nora.Id, text!.Id), (box.Usera, text.Id) })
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
            Assert.True(coalescer.Offer("usera", list, "gate", now.AddSeconds(i)).Send);
        }

        CoalesceDecision over = coalescer.Offer("usera", list, "gate", now.AddMinutes(2));
        Assert.False(over.Send);
        Assert.True(over.Summarise);
        // It shares the camera events' bucket: a person alert is held by the same cap.
        Assert.False(coalescer.Offer("usera", "server_analytics.person", "drive", now.AddMinutes(3)).Send);
        Assert.True(coalescer.Offer("usera", list, "gate", now.AddHours(1).AddMinutes(1)).Send);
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

        Assert.True(coalescer.Offer("usera", "server_analytics.person", "gate", now, breakTime).Send);
        Assert.True(coalescer.Offer("usera", list, "gate", now.AddSeconds(2), breakTime).Send);
        // A second car of the same list a minute later: the list's cooldown decides, not the window.
        Assert.True(coalescer.Offer("usera", list, "gate", now.AddSeconds(60), breakTime).Send);
        // And a list match starts no break of the camera's.
        var fresh = new NoticeCoalescer();
        Assert.True(fresh.Offer("usera", list, "gate", now, breakTime).Send);
        Assert.True(fresh.Offer("usera", "server_analytics.person", "gate", now.AddSeconds(1), breakTime).Send);
        Assert.True(NotificationTriggers.IsAboutACamera(list));
        Assert.False(NotificationTriggers.IsHeldByTheBreak(list));
    }
}
