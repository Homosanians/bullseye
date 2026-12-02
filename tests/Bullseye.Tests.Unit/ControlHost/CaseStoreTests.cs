using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Cases;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class CaseStoreTests
{
    private static readonly DateTimeOffset Noon = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] GateAndYard = ["gate", "yard"];

    private static UserRecord AddUser(ControlHostFixture host, string name) =>
        host.Services.GetRequiredService<AccountStore>().CreateUser(new NewUser(name, null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

    [Fact]
    public async Task A_case_is_listed_for_its_owner_and_for_everyone_when_no_owner_is_asked_for()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        UserRecord userf = AddUser(host, "Userf");
        UserRecord wendy = AddUser(host, "Wendy");

        CaseRecord first = store.Create("Broken gate", userf.Id, userf.Name);
        host.Time.Advance(TimeSpan.FromMinutes(1));
        CaseRecord second = store.Create("Parcel", wendy.Id, wendy.Name);

        Assert.Equal(["open", "open"], [first.Status, second.Status]);
        Assert.Equal([first.Id], store.List(userf.Id).Select(found => found.Id));
        Assert.Equal([second.Id, first.Id], store.List(null).Select(found => found.Id));
        Assert.Equal("Broken gate", store.Find(first.Id)!.Title);
        Assert.Null(store.Find("nothing"));
    }

    [Fact]
    public async Task A_change_to_a_case_keeps_what_is_not_given_and_bumps_the_change_time()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord made = store.Create("Broken gate", userf.Id, userf.Name);
        host.Time.Advance(TimeSpan.FromMinutes(5));

        CaseRecord changed = store.Update(made.Id, null, "Seen at night.", "closed");

        Assert.Equal(("Broken gate", "Seen at night.", "closed"), (changed.Title, changed.Summary, changed.Status));
        Assert.Equal(made.CreatedUtc, changed.CreatedUtc);
        Assert.Equal(made.UpdatedUtc.AddMinutes(5), changed.UpdatedUtc);
        Assert.Throws<KeyNotFoundException>(() => store.Update("nothing", "x", null, null));
    }

    [Fact]
    public async Task Every_change_to_what_must_be_kept_takes_a_configuration_version_and_says_so()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        var database = host.Services.GetRequiredService<ControlDatabase>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord made = store.Create("Broken gate", userf.Id, userf.Name);
        int changes = 0;
        store.Changed += () => changes++;
        long version = database.ConfigVersion;

        ClipRecord clip = store.AddClip(made.Id, "gate", "main", Noon, Noon.AddMinutes(5), "First", "Userf");
        Assert.Equal((version + 1, 1), (database.ConfigVersion, changes));

        // A note alone moves nothing that is kept.
        store.UpdateClip(clip.Id, "Second", null, null);
        Assert.Equal((version + 1, 1), (database.ConfigVersion, changes));

        ClipRecord moved = store.UpdateClip(clip.Id, null, Noon.AddMinutes(1), null);
        Assert.Equal((version + 2, 2), (database.ConfigVersion, changes));
        Assert.Equal(("Second", Noon.AddMinutes(1), Noon.AddMinutes(5)), (moved.Note, moved.StartUtc, moved.EndUtc));

        Assert.True(store.RemoveClip(clip.Id));
        Assert.False(store.RemoveClip(clip.Id));
        Assert.Equal((version + 3, 3), (database.ConfigVersion, changes));

        // A case without clips holds nothing; one with clips lifts their locks when it goes.
        Assert.True(store.Delete(made.Id));
        Assert.Equal((version + 3, 3), (database.ConfigVersion, changes));
        CaseRecord second = store.Create("Parcel", userf.Id, userf.Name);
        store.AddClip(second.Id, "gate", "main", Noon, Noon.AddMinutes(5), string.Empty, "Userf");
        Assert.Single(store.AllClipSpans());
        Assert.True(store.Delete(second.Id));
        Assert.Empty(store.AllClipSpans());
        Assert.Equal((version + 5, 5), (database.ConfigVersion, changes));
        Assert.False(store.Delete(second.Id));
    }

    [Fact]
    public async Task A_closed_case_locks_nothing_and_re_opening_it_locks_its_clips_again()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord gate = store.Create("Broken gate", userf.Id, userf.Name);
        CaseRecord parcel = store.Create("Parcel", userf.Id, userf.Name);
        store.AddClip(gate.Id, "gate", "main", Noon, Noon.AddMinutes(5), string.Empty, "Userf");
        store.AddClip(parcel.Id, "yard", "main", Noon, Noon.AddMinutes(5), string.Empty, "Userf");

        store.Update(gate.Id, null, null, "closed");
        Assert.Equal(["yard"], store.AllClipSpans().Select(span => span.CameraId));
        Assert.True(store.HasLockedClips());

        store.Update(parcel.Id, null, null, "closed");
        Assert.Empty(store.AllClipSpans());
        Assert.False(store.HasLockedClips());

        store.Update(gate.Id, null, null, "open");
        Assert.Equal(["gate"], store.AllClipSpans().Select(span => span.CameraId));
        Assert.True(store.HasLockedClips());
    }

    [Fact]
    public async Task Closing_or_re_opening_a_case_with_clips_takes_a_configuration_version_and_nothing_else_does()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        var database = host.Services.GetRequiredService<ControlDatabase>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord empty = store.Create("Nothing yet", userf.Id, userf.Name);
        CaseRecord held = store.Create("Broken gate", userf.Id, userf.Name);
        store.AddClip(held.Id, "gate", "main", Noon, Noon.AddMinutes(5), string.Empty, "Userf");
        int changes = 0;
        store.Changed += () => changes++;
        long version = database.ConfigVersion;

        // A case without clips, a title or summary, or a status it has already: nothing kept changes.
        store.Update(empty.Id, null, null, "closed");
        store.Update(held.Id, "Gate, east side", "Seen at night.", null);
        store.Update(held.Id, null, null, "open");
        Assert.Equal((version, 0), (database.ConfigVersion, changes));

        store.Update(held.Id, null, null, "closed");
        Assert.Equal((version + 1, 1), (database.ConfigVersion, changes));
        store.Update(held.Id, null, null, "closed");
        Assert.Equal((version + 1, 1), (database.ConfigVersion, changes));
        store.Update(held.Id, null, null, "open");
        Assert.Equal((version + 2, 2), (database.ConfigVersion, changes));
    }

    [Fact]
    public async Task A_change_to_a_closed_case_s_clips_takes_no_configuration_version()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        var database = host.Services.GetRequiredService<ControlDatabase>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord made = store.Create("Broken gate", userf.Id, userf.Name);
        ClipRecord first = store.AddClip(made.Id, "gate", "main", Noon, Noon.AddMinutes(5), string.Empty, "Userf");
        store.Update(made.Id, null, null, "closed");
        int changes = 0;
        store.Changed += () => changes++;
        long version = database.ConfigVersion;

        ClipRecord second = store.AddClip(made.Id, "yard", "main", Noon, Noon.AddMinutes(5), string.Empty, "Userf");
        store.UpdateClip(second.Id, null, Noon.AddMinutes(1), null);
        Assert.True(store.RemoveClip(first.Id));
        Assert.True(store.Delete(made.Id));

        Assert.Equal((version, 0), (database.ConfigVersion, changes));
    }

    [Fact]
    public async Task A_case_takes_a_hundred_clips_and_no_more_and_the_list_counts_them()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord made = store.Create("Broken gate", userf.Id, userf.Name);

        for (int index = 0; index < CaseRules.MaxClipsPerCase; index++)
        {
            store.AddClip(made.Id, index % 2 == 0 ? "gate" : "yard", "main", Noon.AddMinutes(index), Noon.AddMinutes(index + 1), string.Empty, "Userf");
        }

        Assert.Throws<CaseLimitException>(() => store.AddClip(made.Id, "gate", "main", Noon, Noon.AddMinutes(1), string.Empty, "Userf"));
        Assert.Equal(CaseRules.MaxClipsPerCase, store.Clips(made.Id).Count);
        IReadOnlyList<(string Camera, int Clips)> counted = store.Overview()[made.Id];
        Assert.Equal(GateAndYard, counted.Select(entry => entry.Camera));
        Assert.Equal([50, 50], counted.Select(entry => entry.Clips));
        Assert.Throws<KeyNotFoundException>(() => store.AddClip("nothing", "gate", "main", Noon, Noon.AddMinutes(1), string.Empty, "Userf"));
    }

    [Fact]
    public async Task Clips_come_oldest_first_and_a_deleted_owner_leaves_the_case_without_one()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        var accounts = host.Services.GetRequiredService<AccountStore>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord made = store.Create("Broken gate", userf.Id, userf.Name);
        ClipRecord late = store.AddClip(made.Id, "gate", "main", Noon.AddHours(1), Noon.AddHours(2), string.Empty, "Userf");
        ClipRecord early = store.AddClip(made.Id, "gate", "sub", Noon, Noon.AddMinutes(1), string.Empty, "Userf");

        Assert.Equal([early.Id, late.Id], store.Clips(made.Id).Select(clip => clip.Id));
        Assert.Equal(early, store.FindClip(early.Id));
        Assert.Null(store.FindClip("nothing"));

        accounts.DeleteUser(userf.Id);

        CaseRecord orphan = store.Find(made.Id)!;
        Assert.Null(orphan.OwnerId);
        Assert.Equal("Userf", orphan.OwnerName);
        Assert.Equal(2, store.Clips(made.Id).Count);
    }

    [Fact]
    public async Task A_clip_keeps_the_event_it_came_from_and_a_clip_of_a_time_range_has_none()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var store = host.Services.GetRequiredService<CaseStore>();
        UserRecord userf = AddUser(host, "Userf");
        CaseRecord made = store.Create("Broken gate", userf.Id, userf.Name);

        ClipRecord fromEvent = store.AddClip(made.Id, "gate", "main", Noon, Noon.AddMinutes(1), string.Empty, "Userf", "event-1");
        ClipRecord fromRange = store.AddClip(made.Id, "gate", "main", Noon.AddMinutes(5), Noon.AddMinutes(6), string.Empty, "Userf");
        store.UpdateClip(fromEvent.Id, "Seen.", Noon.AddSeconds(-10), null);

        Assert.Equal(("event-1", null), (fromEvent.EventId, fromRange.EventId));
        Assert.Equal(["event-1", null], store.Clips(made.Id).Select(clip => clip.EventId));
        Assert.Equal("event-1", store.FindClip(fromEvent.Id)!.EventId);
    }

    [Fact]
    public void A_clip_stored_before_the_event_was_kept_reads_back_without_one()
    {
        using var directory = new Storage.TempDirectory();
        string path = Path.Combine(directory.Path, ControlDatabase.FileName);
        using (ControlDatabase old = ControlDatabase.Open(path, [.. ControlDatabase.Migrations.Take(31)]))
        {
            using Microsoft.Data.Sqlite.SqliteConnection connection = old.Connect();
            using Microsoft.Data.Sqlite.SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO cases (id, title, summary, status, owner_id, owner_name, created_ms, updated_ms) VALUES ('c1', 'Old', '', 'closed', NULL, 'Userf', 0, 0);
                INSERT INTO case_clips (id, case_id, camera_id, stream, start_ms, end_ms, note, added_by, added_ms) VALUES ('k1', 'c1', 'gate', 'main', 0, 5000, '', 'Userf', 0);
                """;
            insert.ExecuteNonQuery();
        }

        using ControlDatabase database = ControlDatabase.Open(path);
        var store = new CaseStore(database, TimeProvider.System);

        ClipRecord clip = Assert.Single(store.Clips("c1"));
        Assert.Equal(("k1", null), (clip.Id, clip.EventId));
    }
}
