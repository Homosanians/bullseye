using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// End to end on a real host: a person enrolled from a sighting, named on a later sighting that a face list pushes, then
/// deleted through the API. Afterwards no table of either database and no file or folder of the data directory holds the person's id
/// or name, except the audit log, which shows the delete's start and end. The plan's Docker e2e with the fake face family is CI's; this
/// one runs in the unit suite. The name and faces are synthetic.
/// </summary>
public sealed class IdentityDeletionEndToEndTests
{
    private const string People = "api/v1/faces/identities";
    private const string Name = "Person Xq";
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    [Fact]
    public async Task Enrolled_named_and_pushed_then_deleted_leaves_nothing_of_the_person_but_the_audit()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(path: NotificationPath.Subscriptions,
            services: collection => collection.AddSingleton(FacesApiTests.FacesAvailable()));
        ControlHostFixture host = walk.Host;
        IServiceProvider services = host.Services;
        AlertWalk.AddCamera(host, "door", "Door");
        services.GetRequiredService<SettingsStore>().SaveCamera("door", new SettingsLayer { FaceRecognition = true });
        await AuditHooksTests.StartAuditAsync(host);
        await host.SignInAsync();
        UserRecord usera = Follower(services, host.Time.GetUtcNow());

        // Enrolled from a sighting, and put on Staff, whose filter Usera follows.
        string first = FacesApiTests.Sighting(host, "door", new FacesApiTests.Face(140, 0.85, Seed: 3));
        string person;
        using (HttpResponseMessage enrolled = await host.Client.PostAsJsonAsync(People, new { name = Name, sightingId = first }))
        {
            Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
            person = (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        }

        ListStore lists = services.GetRequiredService<ListStore>();
        IdentityList staff = lists.Create("faces", "Staff")!;
        Assert.True(lists.AddMember("faces", staff.Id, person, "admin"));
        (Filter? filter, _) = services.GetRequiredService<FilterStore>().AddPublic(usera.Id, "Staff", new FilterConditions([new ListMatchCondition([staff.Id])]));
        Assert.True(services.GetRequiredService<SubscriptionStore>().Add(new Subscription(GlobalIds.New(host.Time.GetUtcNow(), Random), usera.Id, filter!.Id, [],
            NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null, SubscriptionPolicy.MayLeave, null)
        { FollowsLevel = true, Nudge = 0 }));

        // A later sighting names them, and the list pushes.
        string later = FacesApiTests.Sighting(host, "door", new FacesApiTests.Face(150, 0.9, Seed: 3));
        string[] faces = [.. services.GetRequiredService<EnrichmentStore>().ForObject(later).Select(face => face.Id)];
        services.GetRequiredService<FaceSightingStore>().SetNamed(later, person, faces);
        BoxEvent named = NamedEvent(host.Time.GetUtcNow(), later, faces[0], person, staff.Id);
        services.GetRequiredService<EventStore>().Insert(named);
        await walk.HandleAsync(new EventChange(named, EventPhase.Started));
        Assert.Contains(walk.Push.Calls, call => call.UserId == usera.Id && call.Notice.Title.Contains(Name, StringComparison.Ordinal));
        long events = Rows(services.GetRequiredService<LogDatabase>().Connect, "events");
        // A saved filter of the person, kept by the delete (PR 486 review: taking the condition out could widen it to anyone).
        Assert.NotNull(services.GetRequiredService<FilterStore>().AddPublic(usera.Id, "Them", new FilterConditions([new IdentityMatchCondition([person])])).Item1);
        int pushes = walk.Push.Calls.Count;
        var told = new List<EventChange>();
        using IDisposable listening = services.GetRequiredService<Bullseye.Control.Host.Events.IEventBus>().Subscribe("deletion-test", (change, _) =>
        {
            lock (told)
            {
                told.Add(change);
                Monitor.PulseAll(told);
            }

            return ValueTask.CompletedTask;
        });

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{person}?confirm={person}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        // What the delete told the bus goes through the dispatcher as the box's would: quiet, so no push goes out.
        EventChange[] rewrites = Told(services, told);
        Assert.Contains(rewrites, change => change.Event.Id == named.Id);
        Assert.All(rewrites.Where(change => change.Event.Kind == "face"), change => Assert.True(change.Quiet));
        foreach (EventChange change in rewrites)
        {
            await services.GetRequiredService<NotificationDispatcher>().HandleAsync(change, CancellationToken.None);
        }

        Assert.Equal(pushes, walk.Push.Calls.Count);
        using (SqliteConnection logs = services.GetRequiredService<LogDatabase>().Connect())
        {
            Assert.DoesNotContain(IdentityDeletionTests.Mentions(logs, null, [person, Name]), place => !place.StartsWith("audit.", StringComparison.Ordinal));
        }

        // Only the saved filter's condition may keep the id; it matches nothing now.
        Assert.DoesNotContain(services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
            IdentityDeletionTests.Mentions(connection, transaction, [person, Name])), place => !place.StartsWith("filter", StringComparison.Ordinal));
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(host.DataDirectory, "*", SearchOption.AllDirectories),
            path => path.Contains(person, StringComparison.Ordinal));
        Assert.Equal(events, Rows(services.GetRequiredService<LogDatabase>().Connect, "events"));
        Assert.NotNull(services.GetRequiredService<ObjectStore>().Find(first));
        Assert.NotNull(services.GetRequiredService<ObjectStore>().Find(later));

        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        Assert.Single(audit, entry => entry.Action == "identity_delete_started");
        Assert.Single(audit, entry => entry.Action == "identity_deleted");
    }

    /// <summary>Every change the bus delivered up to a marker published now, in order, the marker left out.</summary>
    private static EventChange[] Told(IServiceProvider services, List<EventChange> told)
    {
        var marker = new BoxEvent("marker-" + Guid.NewGuid().ToString("N"), "test_marker", "marker", null, EventSeverity.Info, DateTimeOffset.UtcNow, null, "-",
            new Dictionary<string, string>());
        services.GetRequiredService<Bullseye.Control.Host.Events.IEventBus>().Publish(new EventChange(marker, EventPhase.Started));
        lock (told)
        {
            DateTime limit = DateTime.UtcNow.AddSeconds(10);
            while (!told.Any(change => change.Event.Id == marker.Id))
            {
                TimeSpan left = limit - DateTime.UtcNow;
                Assert.True(left > TimeSpan.Zero && Monitor.Wait(told, left), "The bus did not deliver the delete's changes.");
            }

            return [.. told.TakeWhile(change => change.Event.Id != marker.Id)];
        }
    }

    /// <summary>Usera sees every camera and views faces; the box's filters and subscriptions are as an upgraded box has them.</summary>
    private static UserRecord Follower(IServiceProvider services, DateTimeOffset now)
    {
        UserRecord usera = services.GetRequiredService<AccountStore>().CreateUser(
            new NewUser("usera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password") { Features = FaceAccessTests.Views });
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
        return usera;
    }

    /// <summary>The track's face event as <see cref="FaceIngest"/> writes a name on a list.</summary>
    private static BoxEvent NamedEvent(DateTimeOffset now, string objectId, string lead, string person, string list) =>
        new(EnrichmentIngest.EventIdOf("faces", objectId), AnalysisSources.ServerAnalytics, "face", "door", EventSeverity.Info, now, null, "Face recognition: face",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [EnrichmentIngest.ObjectData] = objectId,
                [EnrichmentIngest.EnrichmentData] = lead,
                [EnrichmentIngest.ModelData] = "arcface",
                [EnrichmentIngest.ModelVersionData] = "1",
                [EnrichmentIngest.ListsData] = JsonSerializer.Serialize(new[] { list }),
                [EnrichmentIngest.ListIdentitiesData] = JsonSerializer.Serialize(new Dictionary<string, string> { [list] = person }),
                [FaceIngest.IdentityData] = person,
                [FaceIngest.NameData] = Name,
                [FaceIngest.MethodData] = "face",
                [EnrichmentIngest.ConfidenceData] = "0.820",
                [FaceIngest.WordData] = "likely",
            });

    private static long Rows(Func<SqliteConnection> connect, string table)
    {
        using SqliteConnection connection = connect();
        using SqliteCommand command = connection.CreateCommand();
#pragma warning disable CA2100 // A test's own table name.
        command.CommandText = $"SELECT count(*) FROM {table}";
#pragma warning restore CA2100
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
