using System.Globalization;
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
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A named face match of a person on a face list is told through the filter born with the list, held by the
/// list's own break per list, person and camera, never by the camera's break; its push names the person, the list, the
/// camera, the method with its word and number, and carries the best crop's address. A suggestion, a re-index and an unknown face never
/// push. The face events are as <see cref="FaceIngest"/> writes them. People are synthetic names; no real face.
/// </summary>
public sealed class FaceListNoticeTests
{
    private const string Person = "onvif_profile_m.person";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    private sealed record Box(AlertWalk Walk, string Usera, string List, string Filter, string Identity) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Walk.DisposeAsync();
    }

    /// <summary>
    /// Usera, who sees every camera and views faces, follows the filter of the face list "Staff" (its one condition: <c>list_match</c> on it) and the camera's
    /// own person events on "Door". "Person A" is on the list.
    /// </summary>
    private static async Task<Box> StartAsync(bool email = false)
    {
        AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions, email: email,
            services: collection => collection.AddSingleton(FacesApiTests.FacesAvailable()));
        IServiceProvider services = walk.Host.Services;
        AlertWalk.AddCamera(walk.Host, "door", "Door");
        UserRecord usera = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password") { Features = FaceAccessTests.Views });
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
        IdentityList list = lists.Create("faces", "Staff")!;
        Identity person = services.GetRequiredService<IdentityStore>().Create("faces", "person", "Person A", "admin");
        Assert.True(lists.AddMember("faces", list.Id, person.Id, "admin"));
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(usera.Id, "Staff", new FilterConditions([new ListMatchCondition([list.Id])]));
        Subscribe(services, usera.Id, filter!.Id, now);
        return new Box(walk, usera.Id, list.Id, filter.Id, person.Id);
    }

    private static void Subscribe(IServiceProvider services, string user, string filter, DateTimeOffset now) =>
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(
            GlobalIds.New(now, Random), user, filter, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        {
            FollowsLevel = true,
            Nudge = 0,
        }));

    /// <summary>What the ingest decided of a track's faces.</summary>
    public enum Decision
    {
        Named,
        Suggested,
        Unknown,
    }

    /// <summary>
    /// A face event as <see cref="FaceIngest"/> writes it: named (on the list), suggested (never on a list) or unknown. Stored first when
    /// <paramref name="mode"/> is given, so the filters read the mode it started in.
    /// </summary>
    private static async Task<BoxEvent> FaceAsync(Box box, Decision decision = Decision.Named, string camera = "door", double confidence = 0.82,
        bool quiet = false, string? mode = null)
    {
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = GlobalIds.New(now, Random),
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
            [EnrichmentIngest.ModelData] = "arcface",
            [EnrichmentIngest.ModelVersionData] = "1",
            [EnrichmentIngest.ListsData] = "[]",
        };
        string sure = confidence.ToString("0.000", CultureInfo.InvariantCulture);
        if (decision == Decision.Named)
        {
            data[FaceIngest.IdentityData] = box.Identity;
            data[FaceIngest.NameData] = "Person A";
            data[FaceIngest.MethodData] = "face";
            data[EnrichmentIngest.ConfidenceData] = sure;
            data[FaceIngest.WordData] = "likely";
            data[EnrichmentIngest.ListsData] = JsonSerializer.Serialize(new[] { box.List });
            data[EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(new Dictionary<string, string> { [box.List] = box.Identity });
            if (quiet)
            {
                data[EnrichmentIngest.ListsQuietData] = "true";
            }
        }
        else if (decision == Decision.Suggested)
        {
            data[FaceIngest.SuggestionData] = $$"""{"identityId":"{{box.Identity}}","name":"Person A","confidence":{{sure}},"method":"face crops + body"}""";
        }

        var e = new BoxEvent(EventIds.New(now, Random), AnalysisSources.ServerAnalytics, "face", camera, EventSeverity.Info, now, null, "Face recognition: face", data);
        if (mode is not null)
        {
            box.Walk.Host.Services.GetRequiredService<EventStore>().Insert(e);
            box.Walk.Host.Services.GetRequiredService<LogDatabase>().Write((connection, transaction) =>
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "UPDATE events SET mode = $mode WHERE id = $id;";
                command.Parameters.AddWithValue("$mode", mode);
                command.Parameters.AddWithValue("$id", e.Id);
                return command.ExecuteNonQuery();
            });
        }

        await box.Walk.HandleAsync(new EventChange(e, EventPhase.Started));
        return e;
    }

    /// <summary>
    /// A person track on <paramref name="camera"/> and its face event naming Person A (no list), or, not <paramref name="named"/>, naming no one,
    /// told to the dispatcher at its start.
    /// </summary>
    private static async Task<BoxEvent> NamedTrackAsync(Box box, string camera, bool named = true, bool old = false)
    {
        IServiceProvider services = box.Walk.Host.Services;
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        string objectId = GlobalIds.New(now, Random);
        LogsHarness.PutObject(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, camera, AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, now, null, null, 0.9, "t", null, null, now));
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = objectId,
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
            [EnrichmentIngest.ModelData] = "arcface",
            [EnrichmentIngest.ModelVersionData] = "1",
            [EnrichmentIngest.ListsData] = "[]",
            [FaceIngest.IdentityData] = box.Identity,
            [FaceIngest.NameData] = "Person A",
            [FaceIngest.MethodData] = "face",
            [EnrichmentIngest.ConfidenceData] = "0.820",
            [FaceIngest.WordData] = "likely",
        };
        if (!named)
        {
            foreach (string key in new[] { FaceIngest.IdentityData, FaceIngest.NameData, FaceIngest.MethodData, EnrichmentIngest.ConfidenceData, FaceIngest.WordData })
            {
                data.Remove(key);
            }

            data[UnknownFaceCondition.DataKey] = "true";
        }

        if (old)
        {
            data[EnrichmentIngest.ListsQuietData] = "true";
        }

        var e = new BoxEvent(EnrichmentIngest.EventIdOf("faces", objectId), AnalysisSources.ServerAnalytics, "face", camera, EventSeverity.Info, now, null,
            "Face recognition: face", data);
        await box.Walk.HandleAsync(new EventChange(e, EventPhase.Started));
        return e;
    }

    private static string CropOf(BoxEvent face) => $"api/v1/faces/reads/{face.Data[EnrichmentIngest.EnrichmentData]}/crop";

    /// <summary>A viewer of the door with the faces feature at view.</summary>
    private static UserRecord DoorReader(IServiceProvider services, string name) =>
        services.GetRequiredService<AccountStore>().CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.NoneExcept("door"), CameraScope.None, "a-long-enough-password")
        { Features = FaceAccessTests.Views });

    [Fact]
    public async Task An_unknown_face_is_told_as_one_to_a_reader_with_its_picture()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord vic = DoorReader(services, "vic");
        UserRecord admin = services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(admin.Id, "Strangers", new FilterConditions([new UnknownFaceCondition()]));
        Subscribe(services, vic.Id, filter!.Id, box.Walk.Host.Time.GetUtcNow());

        BoxEvent face = await NamedTrackAsync(box, "door", named: false);

        Notice told = Assert.Single(box.Walk.Push.Calls, call => call.UserId == vic.Id).Notice;
        Assert.Equal("Unknown face, Door", told.Title);
        Assert.Equal(CropOf(face), told.Image);
    }

    [Fact]
    public async Task An_unknown_face_of_old_footage_is_told_to_no_one_and_a_fresh_one_beside_it_is()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord vic = DoorReader(services, "vic");
        UserRecord admin = services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(admin.Id, "Strangers", new FilterConditions([new UnknownFaceCondition()]));
        Subscribe(services, vic.Id, filter!.Id, box.Walk.Host.Time.GetUtcNow());

        await NamedTrackAsync(box, "door", named: false, old: true);
        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == vic.Id);

        await NamedTrackAsync(box, "door", named: false);
        Assert.Single(box.Walk.Push.Calls, call => call.UserId == vic.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_name_a_later_look_changes_or_withdraws_is_pushed_once_in_all(bool withdrawn)
    {
        // Person A on Staff is pushed. The track's second look then outvotes A: for Person B on Guests, or for no one (an unknown face,
        // which a Strangers filter follows). The ingest writes that revision as a correction, quiet with its lists quiet: no second push.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        ListStore lists = services.GetRequiredService<ListStore>();
        IdentityList guests = lists.Create("faces", "Guests")!;
        Identity b = services.GetRequiredService<IdentityStore>().Create("faces", "person", "Person B", "admin");
        Assert.True(lists.AddMember("faces", guests.Id, b.Id, "admin"));
        FilterStore filters = services.GetRequiredService<FilterStore>();
        (Filter? onGuests, _) = filters.AddPublic(box.Usera, "Guests", new FilterConditions([new ListMatchCondition([guests.Id])]));
        (Filter? strangers, _) = filters.AddPublic(box.Usera, "Strangers", new FilterConditions([new UnknownFaceCondition()]));
        Subscribe(services, box.Usera, onGuests!.Id, now);
        Subscribe(services, box.Usera, strangers!.Id, now);

        BoxEvent named = await FaceAsync(box);
        Assert.Single(box.Walk.Push.Calls, call => call.UserId == box.Usera);

        var data = new Dictionary<string, string>(named.Data, StringComparer.Ordinal)
        {
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
        };
        if (withdrawn)
        {
            foreach (string key in new[] { FaceIngest.IdentityData, FaceIngest.NameData, FaceIngest.MethodData, EnrichmentIngest.ConfidenceData,
                FaceIngest.WordData, EnrichmentIngest.ListIdentitiesData })
            {
                data.Remove(key);
            }

            data[EnrichmentIngest.ListsData] = "[]";
            data[UnknownFaceCondition.DataKey] = "true";
        }
        else
        {
            data[FaceIngest.IdentityData] = b.Id;
            data[FaceIngest.NameData] = "Person B";
            data[EnrichmentIngest.ListsData] = JsonSerializer.Serialize(new[] { guests.Id });
            data[EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(new Dictionary<string, string> { [guests.Id] = b.Id });
            data[EnrichmentIngest.ListsQuietData] = "true";
        }

        BoxEvent revised = named with { Data = data };
        await box.Walk.HandleAsync(new EventChange(revised, EventPhase.Updated)
        {
            NewFacts = [.. data.Keys.Where(key => !named.Data.TryGetValue(key, out string? held) || held != data[key])],
            Quiet = true,
        });

        Assert.Single(box.Walk.Push.Calls, call => call.UserId == box.Usera);
    }

    [Fact]
    public async Task A_retry_is_worded_for_its_recipient_as_they_are_now()
    {
        // Both pushes fail at first. Before the retry Userc loses the faces feature: her retry carries the filter's name and no picture, while
        // Vic's still names the person with the face's crop.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord vic = DoorReader(services, "vic");
        UserRecord userc = DoorReader(services, "userc");
        UserRecord admin = services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin);
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(admin.Id, "Front door watch",
            new FilterConditions([new AnyOfCondition([[new IdentityMatchCondition([box.Identity])], [new CameraCondition(Pick.Only("door"))]])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        Subscribe(services, vic.Id, filter!.Id, now);
        Subscribe(services, userc.Id, filter.Id, now);
        box.Walk.Push.Outcome = _ => DeliveryOutcome.Retry;

        BoxEvent face = await NamedTrackAsync(box, "door");
        Assert.Equal("Person A, Door", box.Walk.Push.Calls.Last(call => call.UserId == userc.Id).Notice.Title);

        services.GetRequiredService<AccountStore>().UpdateUser(userc.Id, new UserChange(Features: new Dictionary<string, FeatureLevel?> { ["faces"] = FeatureLevel.None }));
        box.Walk.Push.Outcome = _ => DeliveryOutcome.Sent;
        box.Walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);

        Notice vics = box.Walk.Push.Calls.Last(call => call.UserId == vic.Id).Notice;
        Assert.Equal("Person A, Door", vics.Title);
        Assert.Equal(CropOf(face), vics.Image);
        Notice lenas = box.Walk.Push.Calls.Last(call => call.UserId == userc.Id).Notice;
        Assert.Equal("Front door watch", lenas.Title);
        Assert.Null(lenas.Image);
        Assert.DoesNotContain("Person A", lenas.Title + lenas.Body, StringComparison.Ordinal);
        Assert.Equal(2, box.Walk.Push.Calls.Count(call => call.UserId == userc.Id));
    }

    [Fact]
    public async Task A_person_filter_names_the_person_to_a_recipient_who_may_see_them_and_tells_anyone_else_the_filter_s_name_only()
    {
        // An identity_match condition in a saved filter notifies; each recipient is checked against the faces feature and the face's
        // camera. One who may see the face is told who it named, "Person A, Door"; anyone else, told by the filter's other
        // branch, is told its name only, never the person's.
        await using Box box = await StartAsync(email: true);
        IServiceProvider services = box.Walk.Host.Services;
        AlertWalk.AddCamera(box.Walk.Host, "yard", "Yard");
        AccountStore accounts = services.GetRequiredService<AccountStore>();
        UserRecord vic = accounts.CreateUser(new NewUser("vic", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.NoneExcept("door", "yard"), CameraScope.None, "a-long-enough-password")
        { Features = FaceAccessTests.Views });
        UserRecord carl = accounts.CreateUser(new NewUser("carl", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password"));
        UserRecord admin = accounts.ListUsers().Single(user => user.Role == Role.Admin);
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(admin.Id, "Front door watch",
            new FilterConditions([new AnyOfCondition([[new IdentityMatchCondition([box.Identity])], [new CameraCondition(Pick.Only("door"))]])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        foreach (UserRecord user in new[] { vic, carl, admin })
        {
            Subscribe(services, user.Id, filter!.Id, now);
        }

        Notice[] To(string user) => [.. box.Walk.Push.Calls.Where(call => call.UserId == user).Select(call => call.Notice)];
        Notice[] Mailed(string user) => [.. box.Walk.Email!.Calls.Where(call => call.UserId == user).Select(call => call.Notice)];

        BoxEvent first = await NamedTrackAsync(box, "door");
        Assert.Equal("Person A, Door", Assert.Single(To(vic.Id)).Title);
        Assert.Equal(CropOf(first), Assert.Single(To(vic.Id)).Image);
        Assert.Equal("Person A, Door", Assert.Single(To(admin.Id)).Title);
        Assert.EndsWith(", face 82%, likely.", Assert.Single(To(vic.Id)).Body, StringComparison.Ordinal);
        // Carl sees the door's recordings but has no faces access: told by the camera branch, by the filter's name.
        Notice carls = Assert.Single(To(carl.Id));
        Assert.Equal("Front door watch", carls.Title);
        Assert.Null(carls.Image);

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await NamedTrackAsync(box, "yard");
        Assert.Equal("Person A, Yard", To(vic.Id)[^1].Title);
        Assert.Single(To(carl.Id));

        Assert.All(To(carl.Id).Concat(Mailed(carl.Id)), notice => Assert.DoesNotContain("Person A", notice.Title + notice.Body, StringComparison.Ordinal));
        Assert.All(Mailed(vic.Id), notice => Assert.StartsWith("Person A, ", notice.Title, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_face_named_on_a_later_revision_tells_a_person_filter_once_by_name_to_a_reader()
    {
        // A track's face often starts unknown and is named by a later, non-quiet revision of its event (FaceIngest.Event).
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        AccountStore accounts = services.GetRequiredService<AccountStore>();
        UserRecord vic = accounts.CreateUser(new NewUser("vic", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.NoneExcept("door"), CameraScope.None, "a-long-enough-password")
        { Features = FaceAccessTests.Views });
        UserRecord carl = accounts.CreateUser(new NewUser("carl", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password"));
        UserRecord admin = accounts.ListUsers().Single(user => user.Role == Role.Admin);
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(admin.Id, "Front door watch",
            new FilterConditions([new IdentityMatchCondition([box.Identity])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        Subscribe(services, vic.Id, filter!.Id, now);
        Subscribe(services, carl.Id, filter.Id, now);

        BoxEvent named = await NamedTrackAsync(box, "door");
        int before = box.Walk.Push.Calls.Count(call => call.UserId == vic.Id);
        var unknownData = new Dictionary<string, string>(named.Data, StringComparer.Ordinal) { [UnknownFaceCondition.DataKey] = "true" };
        foreach (string key in new[] { FaceIngest.IdentityData, FaceIngest.NameData, FaceIngest.MethodData, EnrichmentIngest.ConfidenceData, FaceIngest.WordData })
        {
            unknownData.Remove(key);
        }

        // A second track, past the camera's break: unknown at its start, named by its revision.
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        now = box.Walk.Host.Time.GetUtcNow();
        string objectId = GlobalIds.New(now, Random);
        LogsHarness.PutObject(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, "door", AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, now, null, null, 0.9, "t", null, null, now));
        unknownData[EnrichmentIngest.ObjectData] = objectId;
        var unknown = new BoxEvent(EnrichmentIngest.EventIdOf("faces", objectId), AnalysisSources.ServerAnalytics, "face", "door", EventSeverity.Info, now, null,
            "Face recognition: face", unknownData);
        await box.Walk.HandleAsync(new EventChange(unknown, EventPhase.Started));
        Assert.Equal(before, box.Walk.Push.Calls.Count(call => call.UserId == vic.Id));

        var namedData = new Dictionary<string, string>(named.Data, StringComparer.Ordinal) { [EnrichmentIngest.ObjectData] = objectId };
        BoxEvent revised = unknown with { Data = namedData };
        await box.Walk.HandleAsync(new EventChange(revised, EventPhase.Updated) { NewFacts = [.. namedData.Keys] });

        Assert.Equal(before + 1, box.Walk.Push.Calls.Count(call => call.UserId == vic.Id));
        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == carl.Id);
        Assert.Equal("Person A, Door", box.Walk.Push.Calls.Last(call => call.UserId == vic.Id).Notice.Title);
    }

    private static List<Notice> Pushes(Box box) => [.. box.Walk.Push.Calls.Where(call => call.UserId == box.Usera).Select(call => call.Notice)];

    [Fact]
    public async Task A_named_match_of_a_listed_identity_fires_its_lists_rule()
    {
        await using Box box = await StartAsync();

        BoxEvent e = await FaceAsync(box);

        Notice push = Assert.Single(Pushes(box));
        Assert.Equal(NotificationTriggers.ForListMatch(box.List), push.Trigger);
        Assert.Equal("Person A on Staff", push.Title);
        Assert.StartsWith("Door, ", push.Body, StringComparison.Ordinal);
        // The best crop is an address the device fetches with the user's session, never the picture in the payload.
        Assert.Equal($"api/v1/faces/reads/{e.Data[EnrichmentIngest.EnrichmentData]}/crop", push.Image);
    }

    [Fact]
    public async Task A_modules_own_filter_tells_no_one_while_the_module_is_off()
    {
        // The filter as the module makes it with a list, since opened up to every face: with the module off it is in no list, so
        // a notice of it could not be traced or stopped.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        IdentityList list = services.GetRequiredService<ListStore>().Create("faces", "Guests",
            born: (connection, transaction, made) => ListFilters.Make(connection, transaction, made, null, []))!;
        FilterConditions opened = new([new AnyOfCondition([[new ListMatchCondition([list.Id])], [new UnknownFaceCondition()]])]);
        Assert.Equal(FilterRefusal.None, services.GetRequiredService<FilterStore>().Change(list.RuleId!, "Guests", opened, FilterVisibility.Public).Refusal);
        Subscribe(services, box.Usera, list.RuleId!, box.Walk.Host.Time.GetUtcNow());

        await NamedTrackAsync(box, "door", named: false);
        Assert.Empty(Pushes(box));

        services.GetRequiredService<SettingsStore>().SaveCamera("door", new SettingsLayer { FaceRecognition = true });
        box.Walk.Host.Time.Advance(TimeSpan.FromHours(1));
        await NamedTrackAsync(box, "door", named: false);
        Assert.Single(Pushes(box));
    }

    [Fact]
    public async Task The_push_carries_method_and_word()
    {
        await using Box box = await StartAsync();

        await FaceAsync(box, confidence: 0.8213);

        // The method with its word and its number as a whole percent, rounded down (owner: scores are shown as whole percents); never a
        // number alone, never the plates' "sure".
        Notice push = Assert.Single(Pushes(box));
        Assert.EndsWith(", face 82%, likely.", push.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("0.82", push.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("% sure", push.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("·", push.Title + push.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Decision.Suggested)]
    [InlineData(Decision.Unknown)]
    public async Task A_suggestion_never_fires(Decision decision)
    {
        await using Box box = await StartAsync();

        await FaceAsync(box, decision);

        Assert.Empty(Pushes(box));
    }

    [Fact]
    public async Task A_re_index_match_of_old_footage_never_fires()
    {
        await using Box box = await StartAsync();

        await FaceAsync(box, quiet: true);

        Assert.Empty(Pushes(box));
    }

    [Fact]
    public async Task A_quiet_correction_of_a_past_face_tells_no_one_by_any_filter_kind()
    {
        // PR 469 review: a group of unknown faces named later rewrites its old face events. Such a revision is quiet: no push and no e-mail
        // by a list's filter, a filter that reads a module's read, or any other, whatever facts it brings.
        await using Box box = await StartAsync(email: true);
        BoxEvent unknown = await FaceAsync(box, Decision.Unknown);
        var data = new Dictionary<string, string>(unknown.Data, StringComparer.Ordinal)
        {
            [FaceIngest.IdentityData] = box.Identity,
            [FaceIngest.NameData] = "Person A",
            [FaceIngest.MethodData] = "face",
            [EnrichmentIngest.ConfidenceData] = "0.820",
            [FaceIngest.WordData] = "likely",
            [EnrichmentIngest.ListsData] = JsonSerializer.Serialize(new[] { box.List }),
            [EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(new Dictionary<string, string> { [box.List] = box.Identity }),
        };
        BoxEvent named = unknown with { Data = data };

        await box.Walk.HandleAsync(new EventChange(named, EventPhase.Updated) { NewFacts = [.. data.Keys], Quiet = true });

        Assert.Empty(box.Walk.Push.Calls);
        Assert.Empty(box.Walk.Email!.Calls);
        Assert.False(EventRules.Reads(new EventChange(named, EventPhase.Updated) { NewFacts = [.. data.Keys], Quiet = true }));
    }

    /// <summary>
    /// A face a correction named without a word, as the log takes each look: whoever follows the person hears of them once, at the first live
    /// look that says so again, whether its crop is a better one or not.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_corrected_name_a_later_look_says_again_rings_once_by_their_list(bool alsoByName)
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        Identity other = services.GetRequiredService<IdentityStore>().Create("faces", "person", "Person B", "admin");
        if (alsoByName)
        {
            (Filter? named, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Person A comes", new FilterConditions([new IdentityMatchCondition([box.Identity])]));
            Subscribe(services, box.Usera, named!.Id, box.Walk.Host.Time.GetUtcNow());
        }

        BoxEvent b = Seen(box, other.Id, "Person B");
        services.GetRequiredService<OpenEvents>().Record(b);
        await box.Walk.WalkAsync();
        BoxEvent corrected = await LookAsync(box, b, Seen(box, box.Identity, "Person A", box.List), quiet: true);
        // Old footage read again, a better crop this time: still no one's news.
        corrected = await LookAsync(box, corrected, Seen(box, box.Identity, "Person A", box.List), past: true);
        Assert.Empty(Pushes(box));

        BoxEvent live = await LookAsync(box, corrected, corrected with { Data = Without(corrected.Data, EnrichmentIngest.ListsQuietData) });
        Assert.StartsWith("Person A", Assert.Single(Pushes(box)).Title, StringComparison.Ordinal);

        await LookAsync(box, live, Seen(box, box.Identity, "Person A", box.List));
        Assert.Single(Pushes(box));
    }

    [Fact]
    public async Task A_pass_told_live_rings_no_second_time_once_a_re_index_over_it_is_followed_by_another_live_look()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (Filter? named, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Person A comes", new FilterConditions([new IdentityMatchCondition([box.Identity])]));
        Subscribe(services, box.Usera, named!.Id, box.Walk.Host.Time.GetUtcNow());

        BoxEvent live = Seen(box, box.Identity, "Person A", box.List);
        services.GetRequiredService<OpenEvents>().Record(live);
        await box.Walk.WalkAsync();
        Assert.Single(Pushes(box));

        BoxEvent reread = await LookAsync(box, live, Seen(box, box.Identity, "Person A", box.List), past: true);
        await LookAsync(box, reread, reread with { Data = Without(reread.Data, EnrichmentIngest.ListsQuietData) });

        Assert.Single(Pushes(box));
    }

    /// <summary>A face event of a track, as <see cref="FaceIngest"/> writes it for a named person, on the list given.</summary>
    private static BoxEvent Seen(Box box, string identity, string name, string? list = null)
    {
        IServiceProvider services = box.Walk.Host.Services;
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        string objectId = GlobalIds.New(now, Random);
        LogsHarness.PutObject(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, "door", AnalysisSources.ServerAnalytics, DetectorLabels.Person, null, now, null, null, 0.9, "t", null, null, now));
        var data = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [EnrichmentIngest.ObjectData] = objectId,
            [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
            [EnrichmentIngest.ModelData] = "arcface",
            [EnrichmentIngest.ModelVersionData] = "1",
            [EnrichmentIngest.ListsData] = list is null ? "[]" : JsonSerializer.Serialize(new[] { list }),
            [FaceIngest.IdentityData] = identity,
            [FaceIngest.NameData] = name,
            [FaceIngest.MethodData] = "face",
            [EnrichmentIngest.ConfidenceData] = "0.820",
            [FaceIngest.WordData] = "likely",
        };
        if (list is not null)
        {
            data[EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(new Dictionary<string, string> { [list] = identity });
        }

        return new BoxEvent(EnrichmentIngest.EventIdOf("faces", objectId), AnalysisSources.ServerAnalytics, "face", "door", EventSeverity.Info, now, null,
            "Face recognition: face", data);
    }

    /// <summary>
    /// The next look at the same face, written over the held event and told as the log tells it: a correction (<paramref name="quiet"/>) or old
    /// footage read again (<paramref name="past"/>) marks its lists quiet.
    /// </summary>
    private static async Task<BoxEvent> LookAsync(Box box, BoxEvent held, BoxEvent says, bool quiet = false, bool past = false)
    {
        var data = new Dictionary<string, string>(says.Data, StringComparer.Ordinal) { [EnrichmentIngest.ObjectData] = held.Data[EnrichmentIngest.ObjectData] };
        if (quiet || past)
        {
            data[EnrichmentIngest.ListsQuietData] = "true";
        }

        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(4));
        BoxEvent now = box.Walk.Host.Services.GetRequiredService<OpenEvents>().Revise(held, held with { Data = data }, quiet, past: quiet || past);
        await box.Walk.WalkAsync();
        return now;
    }

    private static Dictionary<string, string> Without(IReadOnlyDictionary<string, string> data, string key) =>
        data.Where(fact => fact.Key != key).ToDictionary(StringComparer.Ordinal);

    [Fact]
    public async Task A_camera_wide_break_never_holds_a_list_match()
    {
        await using Box box = await StartAsync();
        box.Walk.Host.Services.GetRequiredService<SettingsStore>().SaveCamera("door", new SettingsLayer { NotificationBreakTime = TimeSpan.FromMinutes(10) });
        box.Walk.Host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { FaceListCooldown = TimeSpan.Zero });

        // A person event of the camera's own a moment before starts the camera's break: the face list match still goes.
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        await box.Walk.HandleAsync(new EventChange(new BoxEvent(EventIds.New(now, Random), "onvif_profile_m", CameraEventKinds.Person, "door", EventSeverity.Info, now, null,
            "Person", new Dictionary<string, string>()), EventPhase.Started));
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(2));
        await FaceAsync(box);

        Assert.Contains(Pushes(box), push => push.Trigger == NotificationTriggers.ForListMatch(box.List));
    }

    [Fact]
    public async Task A_camera_wide_break_never_hides_a_person_a_filter_names_and_holds_the_same_person_seen_again()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        services.GetRequiredService<SettingsStore>().SaveCamera("door", new SettingsLayer { NotificationBreakTime = TimeSpan.FromMinutes(10) });
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Person A comes", new FilterConditions([new IdentityMatchCondition([box.Identity])]));
        Subscribe(services, box.Usera, filter!.Id, box.Walk.Host.Time.GetUtcNow());
        string[] Named() => [.. Pushes(box).Select(push => push.Title).Where(title => title.StartsWith("Person A, Door", StringComparison.Ordinal))];

        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        await box.Walk.HandleAsync(new EventChange(new BoxEvent(EventIds.New(now, Random), "onvif_profile_m", CameraEventKinds.Person, "door", EventSeverity.Info, now, null,
            "Person", new Dictionary<string, string>()), EventPhase.Started));
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(2));
        await NamedTrackAsync(box, "door");
        Assert.Equal(["Person A, Door"], Named());

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(6));
        await NamedTrackAsync(box, "door");
        Assert.Equal(["Person A, Door"], Named());

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(5));
        await NamedTrackAsync(box, "door");
        Assert.Equal(["Person A, Door", "Person A, Door (and 1 more on Door)"], Named());
    }

    [Fact]
    public async Task The_same_identity_within_the_cooldown_is_held_and_counted()
    {
        await using Box box = await StartAsync();
        Assert.True(box.Walk.Host.Services.GetRequiredService<ListStore>().Update(box.List, "Staff", TimeSpan.FromMinutes(2), null));

        await FaceAsync(box);
        box.Walk.Host.Time.Advance(TimeSpan.FromSeconds(30));
        await FaceAsync(box);
        // Another camera has a break of its own.
        await FaceAsync(box, camera: "gate");
        Assert.Equal(2, Pushes(box).Count);

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(2));
        await FaceAsync(box);

        List<Notice> pushes = Pushes(box);
        Assert.Equal(3, pushes.Count);
        Assert.Equal("Person A on Staff (and 1 more on Door)", pushes[^1].Title);
    }

    [Fact]
    public async Task Without_a_break_of_its_own_a_face_list_follows_the_face_list_setting_not_the_cameras_break()
    {
        await using Box box = await StartAsync();
        SettingsStore settings = box.Walk.Host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("door", new SettingsLayer { NotificationBreakTime = TimeSpan.FromMinutes(30) });
        settings.SaveGlobal(new SettingsLayer { FaceListCooldown = TimeSpan.FromMinutes(5) });

        await FaceAsync(box);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(3));
        await FaceAsync(box);
        Assert.Single(Pushes(box));

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(3));
        await FaceAsync(box);
        Assert.Equal(2, Pushes(box).Count);
    }

    [Fact]
    public async Task A_face_lists_filter_with_a_mode_tells_only_matches_that_started_in_that_mode()
    {
        // Home and Away (2026-11-23): the list's filter takes a Mode condition beside its list_match, as any filter.
        await using Box box = await StartAsync();
        FilterStore filters = box.Walk.Host.Services.GetRequiredService<FilterStore>();
        (Filter? changed, _) = filters.Change(box.Filter, "Staff", new FilterConditions([new ListMatchCondition([box.List]), new ModeCondition(Pick.Only("away"))]),
            FilterVisibility.Public);
        Assert.NotNull(changed);

        await FaceAsync(box, mode: "home");
        Assert.Empty(Pushes(box));

        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(5));
        await FaceAsync(box, mode: "away");
        Assert.Equal("Person A on Staff", Assert.Single(Pushes(box)).Title);
    }

    [Fact]
    public async Task A_subscriber_who_views_plates_but_whose_lists_are_faces_is_told_by_the_faces_rule_and_a_plate_list_still_needs_plates()
    {
        // Permissions layer 1: a list's notice is gated by the module whose list it is, never by every module that offers list_match.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord nora = services.GetRequiredService<AccountStore>().CreateUser(new NewUser("nora", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password")
        {
            Features = new Dictionary<string, FeatureLevel> { ["plates"] = FeatureLevel.None, ["faces"] = FeatureLevel.View },
        });
        ListStore lists = services.GetRequiredService<ListStore>();
        IdentityList banned = lists.Create("plates", "Banned")!;
        Identity van = services.GetRequiredService<IdentityStore>().Create("plates", "plate", "Grey van", "admin");
        Assert.True(lists.AddMember("plates", banned.Id, van.Id, "admin"));
        (Filter? plateFilter, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Banned", new FilterConditions([new ListMatchCondition([banned.Id])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        Subscribe(services, nora.Id, plateFilter!.Id, now);
        Subscribe(services, nora.Id, box.Filter, now);

        var read = new BoxEvent(EventIds.New(now, Random), AnalysisSources.ServerAnalytics, "plate", "door", EventSeverity.Info, now, null, "Licence plates: read",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [EnrichmentIngest.TextData] = "QX7KZ93",
                [EnrichmentIngest.ConfidenceData] = "0.950",
                [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
                [ListMatchCondition.DataKey] = JsonSerializer.Serialize(new[] { banned.Id }),
                [ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { [banned.Id] = van.Id }),
            });
        await box.Walk.HandleAsync(new EventChange(read, EventPhase.Started));
        await FaceAsync(box);

        Notice[] noras = [.. box.Walk.Push.Calls.Where(call => call.UserId == nora.Id).Select(call => call.Notice)];
        Assert.DoesNotContain(noras, push => push.Trigger == NotificationTriggers.ForListMatch(banned.Id));
        Assert.Contains(noras, push => push.Trigger == NotificationTriggers.ForListMatch(box.List));
    }

    /// <summary>The plate list "Banned" with a grey van on it.</summary>
    private static (string List, string Van) PlateList(IServiceProvider services)
    {
        ListStore lists = services.GetRequiredService<ListStore>();
        IdentityList banned = lists.Create("plates", "Banned")!;
        Identity van = services.GetRequiredService<IdentityStore>().Create("plates", "plate", "Grey van", "admin");
        Assert.True(lists.AddMember("plates", banned.Id, van.Id, "admin"));
        return (banned.Id, van.Id);
    }

    /// <summary>A plate event as the ingest writes it, its plate on <paramref name="list"/>.</summary>
    private static async Task PlateAsync(Box box, string list, string van, string camera = "door")
    {
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        IServiceProvider services = box.Walk.Host.Services;
        string objectId = GlobalIds.New(now, Random);
        LogsHarness.PutObject(services.GetRequiredService<LogDatabase>(), services.GetRequiredService<ObjectStore>(),
            new ObjectRow(objectId, camera, AnalysisSources.ServerAnalytics, DetectorLabels.Vehicle, null, now, null, null, 0.9, "t", null, null, now));
        var read = new BoxEvent(EventIds.New(now, Random), AnalysisSources.ServerAnalytics, "plate", camera, EventSeverity.Info, now, null, "Licence plates: read",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [EnrichmentIngest.TextData] = "QX7KZ93",
                [EnrichmentIngest.ObjectData] = objectId,
                [EnrichmentIngest.ConfidenceData] = "0.950",
                [EnrichmentIngest.EnrichmentData] = GlobalIds.New(now, Random),
                [ListMatchCondition.DataKey] = JsonSerializer.Serialize(new[] { list }),
                [ListMatchCondition.IdentitiesKey] = JsonSerializer.Serialize(new Dictionary<string, string> { [list] = van }),
            });
        await box.Walk.HandleAsync(new EventChange(read, EventPhase.Started));
    }

    private static UserRecord Viewer(IServiceProvider services, string name, FeatureLevel plates, FeatureLevel faces, Permissions? permissions = null) =>
        services.GetRequiredService<AccountStore>().CreateUser(new NewUser(name, null, Role.Viewer, permissions ?? PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password")
        {
            Features = new Dictionary<string, FeatureLevel> { ["plates"] = plates, ["faces"] = faces },
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_filter_of_a_face_list_and_a_plate_list_tells_each_person_of_the_lists_they_may_view_and_no_other(bool inGroups)
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (string banned, string van) = PlateList(services);
        FilterConditions either = inGroups
            ? new([new AnyOfCondition([[new ListMatchCondition([box.List])], [new ListMatchCondition([banned])]])])
            : new([new ListMatchCondition([box.List, banned])]);
        (Filter? both, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Family or cars", either);
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        UserRecord cars = Viewer(services, "cars", FeatureLevel.View, FeatureLevel.None);
        UserRecord people = Viewer(services, "people", FeatureLevel.None, FeatureLevel.View);
        UserRecord all = Viewer(services, "all", FeatureLevel.View, FeatureLevel.View);
        UserRecord neither = Viewer(services, "neither", FeatureLevel.None, FeatureLevel.None);
        foreach (UserRecord user in new[] { cars, people, all, neither })
        {
            Subscribe(services, user.Id, both!.Id, now);
        }

        await PlateAsync(box, banned, van);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await FaceAsync(box);

        string[] Titles(UserRecord user) => [.. box.Walk.Push.Calls.Where(call => call.UserId == user.Id).Select(call => call.Notice.Title)];
        Assert.Equal(["Grey van on Banned"], Titles(cars));
        Assert.Equal(["Person A on Staff"], Titles(people));
        Assert.Equal(["Grey van on Banned", "Person A on Staff"], Titles(all));
        Assert.Empty(Titles(neither));
    }

    [Fact]
    public async Task A_filter_of_a_person_and_a_vehicle_by_name_tells_each_person_of_whom_they_may_see_and_no_other()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (string banned, string van) = PlateList(services);
        (Filter? both, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Family", new FilterConditions([new IdentityMatchCondition([box.Identity, van])]));
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        UserRecord cars = Viewer(services, "cars", FeatureLevel.View, FeatureLevel.None);
        UserRecord people = Viewer(services, "people", FeatureLevel.None, FeatureLevel.View);
        UserRecord all = Viewer(services, "all", FeatureLevel.View, FeatureLevel.View);
        UserRecord neither = Viewer(services, "neither", FeatureLevel.None, FeatureLevel.None);
        UserRecord live = Viewer(services, "live", FeatureLevel.View, FeatureLevel.View, PermissionRules.Preset(AccessLevel.LiveOnly));
        foreach (UserRecord user in new[] { cars, people, all, neither, live })
        {
            Subscribe(services, user.Id, both!.Id, now);
        }

        // Known by the list it was on, as a read made before a read named its vehicle.
        await PlateAsync(box, banned, van);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(10));
        await NamedTrackAsync(box, "door");

        string[] Titles(UserRecord user) => [.. box.Walk.Push.Calls.Where(call => call.UserId == user.Id).Select(call => call.Notice.Title)];
        Assert.Equal(["Grey van, Door"], Titles(cars));
        Assert.Equal(["Person A, Door"], Titles(people));
        Assert.Equal(["Grey van, Door", "Person A, Door"], Titles(all));
        Assert.Empty(Titles(neither));
        Assert.Equal(["Grey van, Door"], Titles(live));
    }

    [Fact]
    public async Task A_filter_of_both_lists_tells_someone_without_a_cameras_recordings_of_the_plate_there_and_not_of_the_face()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (string banned, string van) = PlateList(services);
        (Filter? both, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Family or cars", new FilterConditions([new ListMatchCondition([box.List, banned])]));
        UserRecord live = Viewer(services, "live", FeatureLevel.View, FeatureLevel.View, PermissionRules.Preset(AccessLevel.LiveOnly));
        Subscribe(services, live.Id, both!.Id, box.Walk.Host.Time.GetUtcNow());

        await PlateAsync(box, banned, van);
        box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(1));
        await FaceAsync(box);

        Assert.Equal(["Grey van on Banned"], box.Walk.Push.Calls.Where(call => call.UserId == live.Id).Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task A_list_that_is_gone_keeps_no_one_from_the_notices_of_the_filters_other_list()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (string banned, string van) = PlateList(services);
        (Filter? held, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Cars", new FilterConditions([new ListMatchCondition(["l-gone", banned])]));
        UserRecord cars = Viewer(services, "cars", FeatureLevel.View, FeatureLevel.None);
        Subscribe(services, cars.Id, held!.Id, box.Walk.Host.Time.GetUtcNow());

        await PlateAsync(box, banned, van);

        Assert.Equal(["Grey van on Banned"], box.Walk.Push.Calls.Where(call => call.UserId == cars.Id).Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task A_retry_of_a_match_of_a_list_deleted_since_is_not_sent_to_someone_who_lost_the_recordings()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        UserRecord user = Viewer(services, "watched", FeatureLevel.View, FeatureLevel.View);
        Subscribe(services, user.Id, box.Filter, box.Walk.Host.Time.GetUtcNow());
        box.Walk.Push.Outcome = _ => DeliveryOutcome.Retry;
        await FaceAsync(box, mode: "home");
        int Told() => box.Walk.Push.Calls.Count(call => call.UserId == user.Id);
        Assert.Equal(1, Told());

        services.GetRequiredService<AccountStore>().UpdateUser(user.Id, new UserChange(Permissions: PermissionRules.Preset(AccessLevel.LiveOnly)));
        Assert.True(services.GetRequiredService<ListStore>().Delete(box.List));
        box.Walk.Push.Outcome = _ => DeliveryOutcome.Sent;
        box.Walk.Host.Time.Advance(NotificationDispatcher.RetryDelays[0]);
        await services.GetRequiredService<NotificationDispatcher>().DeliverDueAsync(CancellationToken.None);

        Assert.Equal(1, Told());
    }

    [Fact]
    public async Task A_hidden_lists_match_is_not_told_through_another_branch_of_the_filter()
    {
        // "On the door, or on Banned": the face passes by the camera, but its notice would name the person.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (string banned, _) = PlateList(services);
        (Filter? wide, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Door or lists", new FilterConditions([new AnyOfCondition(
            [[new CameraCondition(Bullseye.Control.Domain.Alerts.Pick.Only("door"))], [new ListMatchCondition([box.List, banned])]])]));
        UserRecord cars = Viewer(services, "cars", FeatureLevel.View, FeatureLevel.None);
        Subscribe(services, cars.Id, wide!.Id, box.Walk.Host.Time.GetUtcNow());

        await FaceAsync(box);

        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == cars.Id);
    }

    [Fact]
    public async Task In_a_filter_of_both_lists_each_match_is_held_by_its_own_lists_break()
    {
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        (string banned, string van) = PlateList(services);
        ListStore lists = services.GetRequiredService<ListStore>();
        Assert.True(lists.Update(box.List, "Staff", TimeSpan.FromMinutes(30), null));
        Assert.True(lists.Update(banned, "Banned", TimeSpan.FromMinutes(2), null));
        (Filter? both, _) = services.GetRequiredService<FilterStore>().AddPublic(box.Usera, "Family or cars", new FilterConditions([new ListMatchCondition([box.List, banned])]));
        UserRecord all = Viewer(services, "all", FeatureLevel.View, FeatureLevel.View);
        Subscribe(services, all.Id, both!.Id, box.Walk.Host.Time.GetUtcNow());

        for (int i = 0; i < 2; i++)
        {
            await PlateAsync(box, banned, van);
            await FaceAsync(box);
            box.Walk.Host.Time.Advance(TimeSpan.FromMinutes(5));
        }

        Assert.Equal(["Grey van on Banned", "Person A on Staff", "Grey van on Banned"], box.Walk.Push.Calls.Where(call => call.UserId == all.Id).Select(call => call.Notice.Title));
    }

    [Fact]
    public async Task A_named_face_push_reaches_a_faces_viewer_for_their_cameras_only()
    {
        // A push naming a person goes to a user with the faces feature at view, for a camera they may see; seeing every
        // camera without the feature is not enough (a change on purpose). Admins have it.
        await using Box box = await StartAsync();
        IServiceProvider services = box.Walk.Host.Services;
        AlertWalk.AddCamera(box.Walk.Host, "yard", "Yard");
        AccountStore accounts = services.GetRequiredService<AccountStore>();
        UserRecord vic = accounts.CreateUser(new NewUser("vic", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.NoneExcept("door"), CameraScope.None, "a-long-enough-password")
        { Features = FaceAccessTests.Views });
        UserRecord carl = accounts.CreateUser(new NewUser("carl", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer),
            CameraScope.All, CameraScope.None, "a-long-enough-password"));
        UserRecord admin = accounts.ListUsers().Single(user => user.Role == Role.Admin);
        DateTimeOffset now = box.Walk.Host.Time.GetUtcNow();
        Subscribe(services, vic.Id, box.Filter, now);
        Subscribe(services, carl.Id, box.Filter, now);
        Subscribe(services, admin.Id, box.Filter, now);
        string trigger = NotificationTriggers.ForListMatch(box.List);
        int Told(string user) => box.Walk.Push.Calls.Count(call => call.UserId == user && call.Notice.Trigger == trigger);

        await FaceAsync(box, camera: "door");
        Assert.Equal(1, Told(vic.Id));
        Assert.Equal(1, Told(admin.Id));
        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == carl.Id);

        await FaceAsync(box, camera: "yard");
        Assert.Equal(1, Told(vic.Id));
        Assert.Equal(2, Told(admin.Id));
        Assert.DoesNotContain(box.Walk.Push.Calls, call => call.UserId == carl.Id);
    }
}
