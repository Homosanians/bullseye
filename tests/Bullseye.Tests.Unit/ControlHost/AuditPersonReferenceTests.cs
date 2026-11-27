using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AuditPersonReferenceTests
{
    private const string People = "api/v1/faces/identities";
    private const string Lists = "api/v1/faces/lists";

    private static async Task<ControlHostFixture> StartAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { FaceRecognition = true });
        await AuditHooksTests.StartAuditAsync(host);
        await host.SignInAsync();
        return host;
    }

    private static async Task<string> EnrolAsync(ControlHostFixture host, string name)
    {
        string sighting = FacesApiTests.Sighting(host, "gate", new FacesApiTests.Face(140, 0.85, Seed: 3));
        using HttpResponseMessage enrolled = await host.Client.PostAsJsonAsync(People, new { name, sightingId = sighting });
        Assert.Equal(HttpStatusCode.Created, enrolled.StatusCode);
        return (await enrolled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private static async Task PutOnListAsync(ControlHostFixture host, string person, string list)
    {
        using HttpResponseMessage made = await host.Client.PostAsJsonAsync(Lists, new { name = list });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        string id = (await made.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        using HttpResponseMessage put = await host.Client.PostAsJsonAsync($"{Lists}/{id}/members", new { identityId = person });
        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
    }

    private static async Task<string[]> PageAsync(ControlHostFixture host, string query = "logs/audit?limit=500") =>
        [.. (await host.Client.GetFromJsonAsync<JsonElement>("api/v1/" + query)).GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("description").GetString()!)];

    private static StoredAudit Row(long id, DateTimeOffset at, string? target, string words) =>
        new(id, at, "user", "u1", "admin", AuditActions.IdentityChanged, "done", null, target, words, 1, null);

    [Fact]
    public async Task After_a_person_is_deleted_no_audit_row_names_them_and_every_row_stays()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await EnrolAsync(host, "Person Xq");
        await PutOnListAsync(host, person, "Staff");
        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{person}?confirm={person}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        IReadOnlyList<StoredAudit> stored = await AuditHooksTests.FlushAuditAsync(host);
        string target = AuditTargets.Identity(person);
        StoredAudit[] about = [.. stored.Where(row => row.Target == target)];
        Assert.Equal([AuditActions.IdentityChanged, AuditActions.ListChanged, AuditActions.IdentityDeleteStarted, AuditActions.IdentityDeleted],
            about.Select(row => row.Action));
        Assert.All(about, row => Assert.Contains(AuditTargets.Placeholder, row.Description, StringComparison.Ordinal));
        Assert.DoesNotContain(stored, row => row.Description.Contains("Person Xq", StringComparison.Ordinal));

        string[] page = await PageAsync(host);
        Assert.Equal(stored.Count, page.Length);
        Assert.DoesNotContain(page, text => text.Contains("Person Xq", StringComparison.Ordinal));
        Assert.DoesNotContain(page, text => text.Contains(AuditTargets.Placeholder, StringComparison.Ordinal));
        Assert.DoesNotContain(page, text => text.Contains(person, StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("enrolled a deleted person of", StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("put a deleted person on the list Staff", StringComparison.Ordinal));
        // The delete's own rows say "a person", never "deleted a deleted person".
        Assert.Contains(page, text => text.EndsWith("started deleting a person of Face recognition: their samples, their lists' entries, their reviews and the faces of every sighting that named or suggested them.", StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("deleted a person of Face recognition, with their samples", StringComparison.Ordinal));
        Assert.DoesNotContain(page, text => text.Contains("deleting a deleted person", StringComparison.Ordinal) || text.Contains("deleted a deleted person", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_name_read_before_the_delete_is_not_shown_after_it()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await EnrolAsync(host, "Person Wy");
        AuditRenderer renderer = host.Services.GetRequiredService<AuditRenderer>();
        StoredAudit row = Row(1, host.Time.GetUtcNow(), AuditTargets.Identity(person), $"admin enrolled {AuditTargets.Placeholder} of Face recognition.");
        var admin = new Principal(User.Admin("admin"));
        Assert.Equal("admin enrolled \"Person Wy\" of Face recognition.", Assert.Single(renderer.Page([row], admin)).Description);

        using HttpResponseMessage deleted = await host.Client.DeleteAsync($"{People}/{person}?confirm={person}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Equal("admin enrolled a deleted person of Face recognition.", Assert.Single(renderer.Page([row], admin)).Description);
    }

    [Fact]
    public async Task A_rename_shows_the_new_name_in_the_old_rows()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await EnrolAsync(host, "Person Ab");
        await PutOnListAsync(host, person, "Staff");
        using HttpResponseMessage renamed = await host.Client.PutAsJsonAsync($"{People}/{person}", new { name = "Person Cd" });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        IReadOnlyList<StoredAudit> stored = await AuditHooksTests.FlushAuditAsync(host);

        string[] page = await PageAsync(host);

        Assert.DoesNotContain(stored, row => row.Description.Contains("Person Ab", StringComparison.Ordinal) || row.Description.Contains("Person Cd", StringComparison.Ordinal));
        Assert.DoesNotContain(page, text => text.Contains("Person Ab", StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("enrolled \"Person Cd\" of", StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("put \"Person Cd\" on the list Staff", StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("changed the name of \"Person Cd\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_reader_not_shown_the_person_reads_a_person_and_the_row_stays()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await EnrolAsync(host, "Person Ef");
        AuditRenderer renderer = host.Services.GetRequiredService<AuditRenderer>();
        DateTimeOffset at = host.Time.GetUtcNow();
        StoredAudit[] rows =
        [
            Row(2, at, AuditTargets.Identity(person), $"admin put {AuditTargets.Placeholder} on the list Staff of Face recognition."),
            Row(1, at, AuditTargets.Identity(person), $"admin enrolled {AuditTargets.Placeholder} of Face recognition."),
        ];
        var noFaces = new Principal(User.Viewer("vic", CameraScope.All));
        var yardOnly = new Principal(User.Viewer("val", CameraScope.NoneExcept("yard")) with { Features = new FeatureLevelDictionary(FaceAccessTests.Views) });
        var gate = new Principal(User.Viewer("gil", CameraScope.NoneExcept("gate")) with { Features = new FeatureLevelDictionary(FaceAccessTests.Views) });

        foreach (Principal who in new[] { noFaces, yardOnly })
        {
            Assert.Equal(["admin put a person on the list Staff of Face recognition.", "admin enrolled a person of Face recognition."],
                renderer.Page(rows, who).Select(model => model.Description));
        }

        Assert.Equal(["admin put \"Person Ef\" on the list Staff of Face recognition.", "admin enrolled \"Person Ef\" of Face recognition."],
            renderer.Page(rows, gate).Select(model => model.Description));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("identity:")]
    [InlineData("identity:not an id")]
    [InlineData("identity:abc…")]
    [InlineData("camera:gate")]
    public async Task A_row_whose_target_is_no_person_reference_keeps_its_words(string? target)
    {
        // Only a row that refers to a person is read for one: any other keeps its words as typed, so a list named "x {target}" is never garbled.
        await using ControlHostFixture host = await StartAsync();
        StoredAudit row = Row(1, host.Time.GetUtcNow(), target, $"admin made the list x {AuditTargets.Placeholder} of Face recognition.");
        Assert.Equal(row.Description,
            Assert.Single(host.Services.GetRequiredService<AuditRenderer>().Page([row], new Principal(User.Admin("admin")))).Description);
    }

    [Fact]
    public async Task A_list_named_with_the_placeholder_reads_as_typed_and_never_stands_for_the_person()
    {
        await using ControlHostFixture host = await StartAsync();
        string person = await EnrolAsync(host, "Person Kl");
        await PutOnListAsync(host, person, "x {target}");
        IReadOnlyList<StoredAudit> stored = await AuditHooksTests.FlushAuditAsync(host);

        string[] page = await PageAsync(host);

        // A row that refers to no person keeps the name exactly as typed, stored and shown; a person row cannot let it stand for the person.
        Assert.Contains(stored, row => row.Target is null && row.Description.EndsWith("made the list x {target} of Face recognition.", StringComparison.Ordinal));
        Assert.Contains(page, text => text.EndsWith("made the list x {target} of Face recognition.", StringComparison.Ordinal));
        Assert.Contains(page, text => text.EndsWith("put \"Person Kl\" on the list x (target) of Face recognition.", StringComparison.Ordinal));
        Assert.Equal(stored.Count, page.Length);
    }

    [Fact]
    public async Task Deleting_a_persons_samples_takes_their_name_out_of_the_cache()
    {
        // FaceSampleStore.DeleteIdentity deletes the identity row itself: whoever calls it, a warm page never shows the name after.
        await using ControlHostFixture host = await StartAsync();
        string person = await EnrolAsync(host, "Person Mn");
        await AuditHooksTests.FlushAuditAsync(host);
        Assert.Contains(await PageAsync(host), text => text.Contains("enrolled \"Person Mn\" of", StringComparison.Ordinal));

        Assert.True(host.Services.GetRequiredService<FaceSampleStore>().DeleteIdentity(person));

        string[] page = await PageAsync(host);
        Assert.DoesNotContain(page, text => text.Contains("Person Mn", StringComparison.Ordinal));
        Assert.Contains(page, text => text.Contains("enrolled a deleted person of", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_module_data_delete_takes_its_names_out_of_the_cache()
    {
        // Faces is off on every camera, so its data may be deleted; its identities go with it.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(FacesApiTests.FacesAvailable()));
        await host.SignInAsync();
        Identity person = host.Services.GetRequiredService<IdentityStore>().Create("faces", "person", "Person Op", "admin");
        host.Services.GetRequiredService<AuditStore>().Append(
            [new AuditEntry(AuditActions.IdentityChanged, "done", "user", "u1", "admin", null, AuditTargets.Identity(person.Id),
                $"admin changed {AuditTargets.Placeholder} of Face recognition.", null)],
            host.Time.GetUtcNow());
        Assert.Contains("admin changed \"Person Op\" of Face recognition.", await PageAsync(host, "logs/audit?action=identity_changed"));

        using HttpResponseMessage deleted = await host.Client.DeleteAsync("api/v1/modules/faces/data?confirm=faces");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        Assert.Contains("admin changed a deleted person of Face recognition.", await PageAsync(host, "logs/audit?action=identity_changed"));
    }

    [Fact]
    public async Task An_old_row_with_a_name_in_its_words_stays_as_it_was()
    {
        await using ControlHostFixture host = await StartAsync();
        StoredAudit row = Row(1, host.Time.GetUtcNow(), null, "admin enrolled \"Person Old\" of Face recognition.");
        Assert.Equal(row.Description, Assert.Single(host.Services.GetRequiredService<AuditRenderer>().Page([row], new Principal(User.Admin("admin")))).Description);
    }

    [Fact]
    public async Task A_page_of_100_rows_looks_the_people_up_in_one_query_and_a_warm_page_in_none()
    {
        await using ControlHostFixture host = await StartAsync();
        IdentityStore identities = host.Services.GetRequiredService<IdentityStore>();
        DateTimeOffset at = host.Time.GetUtcNow();
        Identity[] people = [.. Enumerable.Range(0, 40).Select(n => identities.Create("faces", "person", $"Person {n:D2}", "admin"))];
        host.Services.GetRequiredService<AuditStore>().Append(
            [.. Enumerable.Range(0, 100).Select(n => new AuditEntry(AuditActions.IdentityChanged, "done", "user", "u1", "admin", null,
                AuditTargets.Identity(people[n % people.Length].Id), $"admin changed {AuditTargets.Placeholder} of Face recognition.", null) { At = at.AddSeconds(n) })],
            at);

        long before = identities.Lookups;
        string[] cold = await PageAsync(host, "logs/audit?limit=100&action=identity_changed");
        long coldLookups = identities.Lookups - before;
        string[] warm = await PageAsync(host, "logs/audit?limit=100&action=identity_changed");
        long warmLookups = identities.Lookups - before - coldLookups;

        Assert.Equal(100, cold.Length);
        Assert.Equal((1L, 0L), (coldLookups, warmLookups));
        Assert.Equal("admin changed \"Person 19\" of Face recognition.", cold[0]);
        Assert.Equal(cold, warm);
    }

    [Fact]
    public async Task A_rename_after_a_warm_page_is_read_at_once()
    {
        await using ControlHostFixture host = await StartAsync();
        IdentityStore identities = host.Services.GetRequiredService<IdentityStore>();
        Identity person = identities.Create("faces", "person", "Person Gh", "admin");
        host.Services.GetRequiredService<AuditStore>().Append(
            [new AuditEntry(AuditActions.IdentityChanged, "done", "user", "u1", "admin", null, AuditTargets.Identity(person.Id),
                $"admin changed {AuditTargets.Placeholder} of Face recognition.", null)],
            host.Time.GetUtcNow());
        Assert.Contains("admin changed \"Person Gh\" of Face recognition.", await PageAsync(host, "logs/audit?action=identity_changed"));

        Assert.True(identities.Rename(person.Id, "Person Ij"));

        Assert.Contains("admin changed \"Person Ij\" of Face recognition.", await PageAsync(host, "logs/audit?action=identity_changed"));
    }

    [Fact]
    public void A_person_reference_fits_the_target_and_only_an_id_makes_one()
    {
        string id = new('a', 32);
        Assert.Equal("identity:" + id, AuditTargets.Identity(id));
        Assert.True(AuditTargets.Identity(id).Length <= AuditLog.MaxTarget);
        Assert.True(AuditTargets.TryIdentity("identity:" + id, out string? parsed));
        Assert.Equal(id, parsed);
        Assert.Throws<ArgumentException>(() => AuditTargets.Identity(""));
        Assert.Throws<ArgumentException>(() => AuditTargets.Identity("has space"));
        Assert.Throws<ArgumentException>(() => AuditTargets.Identity(new string('a', AuditLog.MaxTarget)));
        Assert.False(AuditTargets.TryIdentity("identity:has space", out _));
        Assert.False(AuditTargets.TryIdentity("Ann", out _));
    }

    [Fact]
    public void A_name_typed_with_the_placeholder_never_stands_for_the_person()
    {
        Assert.DoesNotContain(AuditTargets.Placeholder, AuditTargets.Plain("my {target} list"), StringComparison.Ordinal);
        Assert.Equal("Staff", AuditTargets.Plain("Staff"));
    }

    [Fact]
    public void Keyset_paging_is_stable_while_rows_are_added()
    {
        using var harness = new LogsHarness();
        DateTimeOffset t0 = harness.Time.GetUtcNow();
        AuditEntry Entry(int n) => new(AuditActions.LiveViewed, "done", "user", "u1", "Ann", "gate", null, $"Row {n}.", null) { At = t0.AddSeconds(n) };
        harness.Audit.Append([.. Enumerable.Range(0, 10).Select(Entry)], t0);

        var seen = new List<string>();
        long? before = null;
        int added = 10;
        while (true)
        {
            IReadOnlyList<StoredAudit> page = harness.Audit.List(new AuditQuery(null, null, null, null, null, null, before, 3));
            if (page.Count == 0)
            {
                break;
            }

            seen.AddRange(page.Select(row => row.Description));
            before = page[^1].Id;
            harness.Audit.Append([Entry(added++), Entry(added++)], t0);
        }

        Assert.Equal(Enumerable.Range(0, 10).Reverse().Select(n => $"Row {n}."), seen);
    }

    [Fact]
    public void The_purge_deletes_in_bounded_batches_and_keeps_every_row_it_must()
    {
        using var harness = new LogsHarness();
        DateTimeOffset now = harness.Time.GetUtcNow();
        AuditEntry Entry(string text, DateTimeOffset at) => new(AuditActions.LiveViewed, "done", "user", "u1", "Ann", "gate", null, text, null) { At = at };
        harness.Audit.Append([.. Enumerable.Range(0, 25).Select(n => Entry($"Old {n}.", now.AddDays(-40).AddSeconds(n)))], now);
        harness.Audit.Append([Entry("At the cut.", now.AddDays(-30)), .. Enumerable.Range(0, 12).Select(n => Entry($"New {n}.", now.AddSeconds(n)))], now);
        var oldLeft = new List<int>();
        harness.Audit.BetweenPurgeBatches = () =>
        {
            oldLeft.Add(Texts(harness).Count(text => text.StartsWith("Old", StringComparison.Ordinal)));
            if (oldLeft.Count == 1)
            {
                harness.Audit.Append([Entry("Meanwhile.", now.AddSeconds(30))], now);
            }
        };
        long writes = harness.Audit.PurgeWrites;

        int removed = harness.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10);

        Assert.Equal(25 + 4, removed);

        // Each write removes at most a batch: 25 old rows go 10, 10 and 5. Then one write of the notice log (nothing old) and one of the cap.
        Assert.Equal([15, 5], oldLeft);
        Assert.Equal(3 + 1 + 1, harness.Audit.PurgeWrites - writes);
        string[] left = Texts(harness);
        Assert.Equal(10, left.Length);
        Assert.Equal("Meanwhile.", left[0]);
        Assert.DoesNotContain(left, text => text.StartsWith("Old", StringComparison.Ordinal));
    }

    [Fact]
    public void A_row_exactly_at_the_cut_and_every_newer_row_stay()
    {
        using var harness = new LogsHarness();
        DateTimeOffset now = harness.Time.GetUtcNow();
        Seed(harness, now, newRows: 12);

        int removed = harness.Audit.Purge(now.AddDays(-30), keepAtMost: 1_000, batch: 10);

        Assert.Equal(25, removed);
        Assert.Equal([.. Enumerable.Range(0, 12).Reverse().Select(n => $"New {n}."), "At the cut."], Texts(harness));
    }

    [Fact]
    public void The_notice_log_loses_its_old_rows_in_batches_and_keeps_the_rest()
    {
        using var harness = new LogsHarness();
        DateTimeOffset now = harness.Time.GetUtcNow();
        for (int n = 0; n < 25; n++)
        {
            Notice(harness, $"old-{n}", now.AddDays(-40).AddSeconds(n));
        }

        Notice(harness, "at-the-cut", now.AddDays(-30));
        Notice(harness, "new-1", now.AddDays(-1));
        Notice(harness, "new-2", now);
        int calls = 0;
        harness.Audit.BetweenPurgeBatches = () => calls++;
        long writes = harness.Audit.PurgeWrites;

        int removed = harness.Audit.Purge(now.AddDays(-30), keepAtMost: 1_000, batch: 10);

        // Notice rows are not counted with the audit's; they go 10, 10 and 5, one write each.
        Assert.Equal(0, removed);
        Assert.Equal(2, calls);
        Assert.Equal(1 + 3 + 1, harness.Audit.PurgeWrites - writes);
        Assert.Equal(["at-the-cut", "new-1", "new-2"], NoticeEvents(harness));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void A_purge_stopped_between_writes_ends_where_a_whole_one_does_when_run_again(int stopAt)
    {
        // Call 1 is between the first two writes by age; call 3 between the first two of the cap.
        using var clean = new LogsHarness();
        using var stopped = new LogsHarness();
        DateTimeOffset now = clean.Time.GetUtcNow();
        Seed(clean, now, newRows: 30);
        Seed(stopped, now, newRows: 30);
        Assert.Equal(25 + 21, clean.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10));
        int calls = 0;
        stopped.Audit.BetweenPurgeBatches = () =>
        {
            if (++calls == stopAt)
            {
                throw new InvalidOperationException("Stopped.");
            }
        };

        Assert.Throws<InvalidOperationException>(() => stopped.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10));
        stopped.Audit.BetweenPurgeBatches = null;
        stopped.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10);

        Assert.Equal(Texts(clean), Texts(stopped));
        Assert.Equal([.. Enumerable.Range(20, 10).Reverse().Select(n => $"New {n}.")], Texts(clean));
        Assert.Equal(0, clean.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10));
        Assert.Equal(0, stopped.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10));
    }

    [Fact]
    public void A_row_added_between_two_writes_of_the_cap_counts_toward_it()
    {
        using var harness = new LogsHarness();
        DateTimeOffset now = harness.Time.GetUtcNow();
        harness.Audit.Append([.. Enumerable.Range(0, 30).Select(n => Plain($"New {n}.", now.AddSeconds(n)))], now);
        int calls = 0;
        harness.Audit.BetweenPurgeBatches = () =>
        {
            if (calls++ == 0)
            {
                harness.Audit.Append([Plain("Meanwhile.", now.AddSeconds(60))], now);
            }
        };

        long writes = harness.Audit.PurgeWrites;

        int removed = harness.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 5);

        // 31 rows, 10 kept: 21 go, 5 at a time, the cut found again at each write. One write by age and one of the notice log (nothing old),
        // then the cap's 5, 5, 5, 5 and 1; a cap in one statement would make 4.
        Assert.Equal(21, removed);
        Assert.Equal(1 + 1 + 5, harness.Audit.PurgeWrites - writes);
        Assert.Equal(["Meanwhile.", .. Enumerable.Range(21, 9).Reverse().Select(n => $"New {n}.")], Texts(harness));
    }

    private static AuditEntry Plain(string text, DateTimeOffset at) =>
        new(AuditActions.LiveViewed, "done", "user", "u1", "Ann", "gate", null, text, null) { At = at };

    /// <summary>25 rows 40 days old, one exactly 30 days old, and <paramref name="newRows"/> from now on, in that order of ids.</summary>
    private static void Seed(LogsHarness harness, DateTimeOffset now, int newRows)
    {
        harness.Audit.Append([.. Enumerable.Range(0, 25).Select(n => Plain($"Old {n}.", now.AddDays(-40).AddSeconds(n)))], now);
        harness.Audit.Append([Plain("At the cut.", now.AddDays(-30)), .. Enumerable.Range(0, newRows).Select(n => Plain($"New {n}.", now.AddSeconds(n)))], now);
    }

    /// <summary>Every audit row's words, newest first.</summary>
    private static string[] Texts(LogsHarness harness) =>
        [.. harness.Audit.List(new AuditQuery(null, null, null, null, null, null, null, 1_000)).Select(row => row.Description)];

    private static void Notice(LogsHarness harness, string eventId, DateTimeOffset at) => harness.Database.Write((connection, transaction) =>
    {
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO notice_log (at_ms, user_id, subscription_id, filter_id, filter_revision, event_id, phase, trigger, channel, level, result, updated_ms)
            VALUES ($at, 'u1', 's1', 'f1', 1, $event, 'start', 'match', 'push', 'normal', 'sent', $at);
            """;
        command.Parameters.AddWithValue("$at", at.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$event", eventId);
        return command.ExecuteNonQuery();
    });

    private static string[] NoticeEvents(LogsHarness harness)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT event_id FROM notice_log ORDER BY at_ms, event_id;";
        using Microsoft.Data.Sqlite.SqliteDataReader reader = command.ExecuteReader();
        var ids = new List<string>();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return [.. ids];
    }
}
