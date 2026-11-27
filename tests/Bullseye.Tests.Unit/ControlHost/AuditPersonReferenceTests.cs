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
        Assert.Equal(2, page.Count(text => text.Contains("deleting a deleted person", StringComparison.Ordinal) || text.Contains("deleted a deleted person", StringComparison.Ordinal)));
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
    public async Task A_row_whose_target_is_no_person_reference_never_shows_the_placeholder(string? target)
    {
        await using ControlHostFixture host = await StartAsync();
        StoredAudit row = Row(1, host.Time.GetUtcNow(), target, $"admin enrolled {AuditTargets.Placeholder} of Face recognition.");
        Assert.Equal("admin enrolled a person of Face recognition.",
            Assert.Single(host.Services.GetRequiredService<AuditRenderer>().Page([row], new Principal(User.Admin("admin")))).Description);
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
        int batches = 0;
        harness.Audit.BetweenPurgeBatches = () =>
        {
            if (batches++ == 0)
            {
                harness.Audit.Append([Entry("Meanwhile.", now.AddSeconds(30))], now);
            }
        };
        long writes = harness.Audit.PurgeWrites;

        int removed = harness.Audit.Purge(now.AddDays(-30), keepAtMost: 10, batch: 10);

        Assert.Equal(25 + 4, removed);
        Assert.True(harness.Audit.PurgeWrites - writes >= 4);
        string[] left = [.. harness.Audit.List(new AuditQuery(null, null, null, null, null, null, null, 100)).Select(row => row.Description)];
        Assert.Equal(10, left.Length);
        Assert.Equal("Meanwhile.", left[0]);
        Assert.DoesNotContain(left, text => text.StartsWith("Old", StringComparison.Ordinal));
    }

    [Fact]
    public void The_audit_has_an_index_by_target_and_time()
    {
        using var harness = new LogsHarness();
        using Microsoft.Data.Sqlite.SqliteConnection connection = harness.Database.Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT group_concat(name, ',') FROM pragma_index_info('audit_by_target');";
        Assert.Equal("target,at_ms", command.ExecuteScalar());
    }
}
