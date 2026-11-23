using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.LiveViews;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class LiveViewStoreTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Start);
    private ControlDatabase _database;
    private LiveViewStore _store;
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly AccountStore _accounts;
    private readonly CameraStore _cameras;
    private readonly string _ann;
    private readonly string _bob;

    public LiveViewStoreTests()
    {
        _database = ControlDatabase.Open(DatabasePath);
        _store = new LiveViewStore(_database, _time);
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
        _cameras = new CameraStore(_database, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _time);
        foreach (string camera in new[] { "gate", "yard", "door", "lot" })
        {
            _cameras.Add(
                new CameraRecord(camera, camera, "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10/onvif/device_service"), "main", "sub", Start),
                new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10:554/main"), new Uri("rtsp://192.0.2.10:554/sub")));
        }

        _ann = Viewer("Ann");
        _bob = Viewer("Bob");
    }

    private string Viewer(string name) => _accounts.CreateUser(new NewUser(name, null, Role.Viewer, Permissions.Live, CameraScope.All, CameraScope.None, null)).Id;

    private string DatabasePath => Path.Combine(_directory.Path, ControlDatabase.FileName);

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private void Run(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static LiveViewDraft Fixed(string name, IReadOnlyList<string?> slots, bool shared = false, string preset = "2x2", int pages = 1) =>
        new(name, shared, LiveViewLayout.Fixed, preset, pages, slots, false, 10);

    private static LiveViewDraft Auto(string name, IReadOnlyList<string?> slots, bool shared = false) =>
        new(name, shared, LiveViewLayout.Auto, null, 1, slots, false, 10);

    private StoredLiveView Made(string owner, LiveViewDraft draft)
    {
        LiveViewWrite write = _store.Create(owner, draft);
        Assert.Equal(LiveViewWriteOutcome.Written, write.Outcome);
        return write.View!;
    }

    private void Reopen()
    {
        _database.Dispose();
        _database = ControlDatabase.Open(DatabasePath);
        _store = new LiveViewStore(_database, _time);
    }

    [Fact]
    public void A_fixed_view_with_empty_slots_reads_back_the_same_after_the_database_is_reopened()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", ["gate", null, null, "door"]) with { Cycle = true, CycleSeconds = 30 });

        Reopen();

        StoredLiveView read = _store.Get(made.Id)!;
        Assert.Equal(["gate", null, null, "door"], read.Slots);
        Assert.Equal(made with { Slots = read.Slots }, read);
        Assert.Equal((_ann, "Ann", "Wall", false, LiveViewLayout.Fixed, "2x2", 1, true, 30, 1L), (read.OwnerId, read.OwnerName, read.Name, read.Shared, read.Layout, read.Preset, read.Pages, read.Cycle, read.CycleSeconds, read.Revision));
        Assert.Equal(Start, read.UpdatedAt);
        Assert.Equal(32, read.Id.Length);
    }

    [Fact]
    public void A_fixed_view_of_two_pages_keeps_the_length_of_its_slots_with_the_last_ones_empty()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", ["gate", null, null, null, null, null, null, null], pages: 2));

        Assert.Equal(8, _store.Get(made.Id)!.Slots.Count);
    }

    [Fact]
    public void Deleting_a_camera_empties_its_slots_in_every_view_and_moves_nothing()
    {
        StoredLiveView mine = Made(_ann, Fixed("Mine", ["gate", "yard", "door", null]));
        StoredLiveView shared = Made(_ann, Fixed("Shared", [null, "gate", "yard", "lot"], shared: true));

        _cameras.Delete("yard");

        Assert.Equal(["gate", null, "door", null], _store.Get(mine.Id)!.Slots);
        Assert.Equal([null, "gate", null, "lot"], _store.Get(shared.Id)!.Slots);
    }

    [Fact]
    public void Deleting_a_camera_closes_the_gap_it_leaves_in_an_automatic_view()
    {
        StoredLiveView view = Made(_ann, Auto("Auto", ["gate", "yard", "door", "lot"]));

        _cameras.Delete("yard");

        Assert.Equal(["gate", "door", "lot"], _store.Get(view.Id)!.Slots);
    }

    [Fact]
    public void Deleting_a_user_deletes_their_private_views_and_keeps_their_shared_ones_without_an_owner()
    {
        StoredLiveView privateView = Made(_ann, Fixed("Mine", ["gate", null, null, null]));
        StoredLiveView sharedView = Made(_ann, Fixed("Shared", ["yard", null, null, null], shared: true));
        StoredLiveView bobs = Made(_bob, Fixed("Bobs", ["door", null, null, null]));

        Assert.True(_accounts.DeleteUser(_ann));

        Assert.Null(_store.Get(privateView.Id));
        StoredLiveView kept = _store.Get(sharedView.Id)!;
        Assert.Null(kept.OwnerId);
        Assert.Null(kept.OwnerName);
        Assert.Equal(["yard", null, null, null], kept.Slots);
        Assert.NotNull(_store.Get(bobs.Id));
        Assert.Equal("0", Count("live_view_slots WHERE view_id = '" + privateView.Id + "'").ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void A_save_with_a_stale_revision_changes_nothing_and_says_stale()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", ["gate", null, null, null]));
        Assert.Equal(LiveViewWriteOutcome.Written, _store.Update(made.Id, 1, Fixed("Wall", ["yard", null, null, null])).Outcome);

        LiveViewWrite stale = _store.Update(made.Id, 1, Fixed("Renamed", ["door", null, null, null]));

        Assert.Equal(LiveViewWriteOutcome.Stale, stale.Outcome);
        StoredLiveView read = _store.Get(made.Id)!;
        Assert.Equal("Wall", read.Name);
        Assert.Equal(["yard", null, null, null], read.Slots);
        Assert.Equal(2, read.Revision);
    }

    [Fact]
    public void Saving_a_view_that_is_not_there_says_not_found()
    {
        Assert.Equal(LiveViewWriteOutcome.NotFound, _store.Update("0123", 1, Fixed("Wall", [null, null, null, null])).Outcome);
        Assert.False(_store.Delete("0123"));
    }

    [Fact]
    public void Each_save_raises_the_revision_by_one()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", ["gate", null, null, null]));
        _time.Advance(TimeSpan.FromMinutes(5));

        LiveViewWrite second = _store.Update(made.Id, 1, Fixed("Wall", ["gate", "yard", null, null]));
        LiveViewWrite third = _store.Update(made.Id, 2, Fixed("Wall", ["gate", "yard", "door", null]));

        Assert.Equal(2, second.View!.Revision);
        Assert.Equal(3, third.View!.Revision);
        Assert.Equal(Start.AddMinutes(5), third.View.UpdatedAt);
    }

    [Fact]
    public void Two_private_views_of_one_user_may_not_share_a_name_but_two_users_may()
    {
        Made(_ann, Fixed("Wall", [null, null, null, null]));

        LiveViewWrite clash = _store.Create(_ann, Fixed("  WALL ", [null, null, null, null]));
        LiveViewWrite other = _store.Create(_bob, Fixed("Wall", [null, null, null, null]));

        Assert.Equal(LiveViewWriteOutcome.Invalid, clash.Outcome);
        Assert.Equal(new LiveViewFieldError("name", "You already have a view of this name."), clash.Error);
        Assert.Equal(LiveViewWriteOutcome.Written, other.Outcome);
    }

    [Fact]
    public void Two_shared_views_may_not_share_a_name_whatever_the_case()
    {
        Made(_ann, Fixed("Lobby", [null, null, null, null], shared: true));

        LiveViewWrite clash = _store.Create(_bob, Fixed("lOBBY", [null, null, null, null], shared: true));

        Assert.Equal(LiveViewWriteOutcome.Invalid, clash.Outcome);
        Assert.Equal(new LiveViewFieldError("name", "A shared view of this name exists."), clash.Error);
    }

    [Fact]
    public void A_private_and_a_shared_view_may_share_a_name()
    {
        Made(_ann, Fixed("Lobby", [null, null, null, null]));

        Assert.Equal(LiveViewWriteOutcome.Written, _store.Create(_ann, Fixed("Lobby", [null, null, null, null], shared: true)).Outcome);
    }

    [Fact]
    public void The_fifty_first_private_view_is_refused()
    {
        for (int i = 0; i < LiveViewRules.PrivateMax; i++)
        {
            Made(_ann, Auto($"View {i}", []));
        }

        LiveViewWrite refused = _store.Create(_ann, Auto("One more", []));

        Assert.Equal(LiveViewWriteOutcome.Invalid, refused.Outcome);
        Assert.Equal(new LiveViewFieldError("name", "You have 50 views. Delete one first."), refused.Error);
        Assert.Equal(LiveViewWriteOutcome.Written, _store.Create(_bob, Auto("Mine", [])).Outcome);
    }

    [Fact]
    public void Saving_the_fiftieth_private_view_again_is_not_a_fifty_first()
    {
        StoredLiveView last = null!;
        for (int i = 0; i < LiveViewRules.PrivateMax; i++)
        {
            last = Made(_ann, Auto($"View {i}", []));
        }

        Assert.Equal(LiveViewWriteOutcome.Written, _store.Update(last.Id, 1, Auto("Renamed", ["gate"])).Outcome);
    }

    [Fact]
    public void Stopping_sharing_makes_the_view_the_admins_own_private_view()
    {
        StoredLiveView shared = Made(_ann, Fixed("Lobby", ["gate", null, null, null], shared: true));
        Assert.True(_accounts.DeleteUser(_ann));
        Assert.Null(_store.Get(shared.Id)!.OwnerId);

        LiveViewWrite stopped = _store.Update(shared.Id, 1, Fixed("Lobby", ["gate", null, null, null], shared: false), newOwnerId: _bob);

        Assert.Equal(LiveViewWriteOutcome.Written, stopped.Outcome);
        Assert.False(stopped.View!.Shared);
        Assert.Equal(_bob, stopped.View.OwnerId);
        Assert.Equal([shared.Id], _store.ListFor(_bob).Select(v => v.Id));
        Assert.Empty(_store.ListFor(_ann));
    }

    [Fact]
    public void The_schema_alone_also_empties_slots_closes_gaps_and_applies_the_user_trigger()
    {
        Run("INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('raw', 'Raw', 'RAW', 'x', 'Viewer', 1);");
        StoredLiveView fixedView = Made("raw", Fixed("Mine", ["gate", "yard", "door", null]));
        StoredLiveView autoView = Made("raw", Auto("Auto", ["gate", "yard", "door"]));
        StoredLiveView shared = Made("raw", Fixed("Shared", ["yard", null, null, null], shared: true));
        _store.SaveOrder("raw", ["yard", "gate"]);

        Run("DELETE FROM cameras WHERE id = 'yard';");
        Run("DELETE FROM users WHERE id = 'raw';");

        Assert.Null(_store.Get(fixedView.Id));
        Assert.Null(_store.Get(autoView.Id));
        Assert.Null(_store.Get(shared.Id)!.OwnerId);
        Assert.Equal([null, null, null, null], _store.Get(shared.Id)!.Slots);
        Assert.Equal(0L, Count("live_order"));
    }

    [Fact]
    public void A_stale_and_invalid_save_says_stale()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", [null, null, null, null]));
        Assert.Equal(LiveViewWriteOutcome.Written, _store.Update(made.Id, 1, Fixed("Wall", ["gate", null, null, null])).Outcome);

        LiveViewWrite write = _store.Update(made.Id, 1, Fixed("", [null, null]));

        Assert.Equal(LiveViewWriteOutcome.Stale, write.Outcome);
    }

    [Fact]
    public void An_invalid_save_of_a_missing_view_says_not_found()
    {
        Assert.Equal(LiveViewWriteOutcome.NotFound, _store.Update("0123", 1, Fixed("", [null])).Outcome);
    }

    [Fact]
    public void An_invalid_save_of_a_current_view_says_invalid_and_changes_nothing()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", ["gate", null, null, null]));

        LiveViewWrite write = _store.Update(made.Id, 1, Fixed("Wall", [null, null]));

        Assert.Equal(LiveViewWriteOutcome.Invalid, write.Outcome);
        Assert.Equal(1, _store.Get(made.Id)!.Revision);
    }

    [Fact]
    public void The_fifty_first_shared_view_is_refused()
    {
        for (int i = 0; i < LiveViewRules.SharedMax; i++)
        {
            Made(_ann, Auto($"Shared {i}", [], shared: true));
        }

        LiveViewWrite refused = _store.Create(_bob, Auto("One more", [], shared: true));

        Assert.Equal(LiveViewWriteOutcome.Invalid, refused.Outcome);
        Assert.Equal(new LiveViewFieldError("name", "Bullseye already has 50 shared views. Delete one first."), refused.Error);
    }

    [Fact]
    public void Renaming_a_shared_view_to_the_name_of_another_is_refused_whatever_the_case()
    {
        Made(_ann, Auto("Lobby", [], shared: true));
        StoredLiveView other = Made(_ann, Auto("Yard", [], shared: true));

        LiveViewWrite clash = _store.Update(other.Id, 1, Auto("LOBBY", [], shared: true));
        LiveViewWrite same = _store.Update(other.Id, 1, Auto("YARD", [], shared: true));

        Assert.Equal(new LiveViewFieldError("name", "A shared view of this name exists."), clash.Error);
        Assert.Equal(LiveViewWriteOutcome.Written, same.Outcome);
    }

    [Fact]
    public void Moving_a_view_between_private_and_shared_counts_the_limit_of_the_group_it_enters()
    {
        for (int i = 0; i < LiveViewRules.SharedMax; i++)
        {
            Made(_ann, Auto($"Shared {i}", [], shared: true));
        }

        StoredLiveView mine = Made(_ann, Auto("Mine", []));
        LiveViewWrite blocked = _store.Update(mine.Id, 1, Auto("Mine", [], shared: true));
        Assert.Equal(new LiveViewFieldError("name", "Bullseye already has 50 shared views. Delete one first."), blocked.Error);

        // Room is made in the shared group: the move now goes through, and back again.
        Assert.True(_store.Delete(_store.ListFor(_ann).First(v => v.Shared).Id));
        LiveViewWrite moved = _store.Update(mine.Id, 1, Auto("Mine", [], shared: true));
        Assert.True(moved.View!.Shared);
        LiveViewWrite back = _store.Update(mine.Id, 2, Auto("Mine", [], shared: false), newOwnerId: _bob);
        Assert.False(back.View!.Shared);
        Assert.Equal(_bob, back.View.OwnerId);

        // A user with 50 private views cannot take one more by un-sharing.
        for (int i = 0; i < LiveViewRules.PrivateMax - 1; i++)
        {
            Made(_bob, Auto($"Bob {i}", []));
        }

        StoredLiveView shared = Made(_ann, Auto("To unshare", [], shared: true));
        LiveViewWrite refused = _store.Update(shared.Id, 1, Auto("To unshare", [], shared: false), newOwnerId: _bob);
        Assert.Equal(new LiveViewFieldError("name", "You have 50 views. Delete one first."), refused.Error);
    }

    [Fact]
    public void A_list_names_the_owner_of_a_view_of_someone_else_and_not_the_callers_own()
    {
        Made(_ann, Auto("Mine", []));
        Made(_bob, Auto("Lobby", [], shared: true));

        IReadOnlyList<StoredLiveView> views = _store.ListFor(_ann);

        Assert.Null(views.Single(v => v.Name == "Mine").OwnerName);
        Assert.Equal("Bob", views.Single(v => v.Name == "Lobby").OwnerName);
    }

    [Fact]
    public void A_private_view_without_an_owner_is_refused()
    {
        StoredLiveView shared = Made(_ann, Fixed("Lobby", [null, null, null, null], shared: true));
        Assert.True(_accounts.DeleteUser(_ann));

        LiveViewWrite refused = _store.Update(shared.Id, 1, Fixed("Lobby", [null, null, null, null], shared: false));

        Assert.Equal(LiveViewWriteOutcome.Invalid, refused.Outcome);
    }

    [Fact]
    public void A_camera_that_is_not_on_the_box_is_refused_as_no_such_camera()
    {
        LiveViewWrite refused = _store.Create(_ann, Fixed("Wall", ["nowhere", null, null, null]));

        Assert.Equal(LiveViewWriteOutcome.Invalid, refused.Outcome);
        Assert.Equal("No such camera.", refused.Error!.Message);
        Assert.Equal(0L, Count("live_views"));
    }

    [Fact]
    public void A_list_gives_the_users_private_views_then_the_shared_ones_each_by_name()
    {
        Made(_ann, Fixed("b mine", [null, null, null, null]));
        Made(_ann, Fixed("A mine", [null, null, null, null]));
        Made(_bob, Fixed("not ann's", [null, null, null, null]));
        Made(_bob, Fixed("Z shared", [null, null, null, null], shared: true));
        Made(_ann, Fixed("c shared", [null, null, null, null], shared: true));

        Assert.Equal(["A mine", "b mine", "c shared", "Z shared"], _store.ListFor(_ann).Select(v => v.Name));
    }

    [Fact]
    public void Deleting_a_view_takes_its_slots_with_it()
    {
        StoredLiveView made = Made(_ann, Fixed("Wall", ["gate", "yard", null, null]));

        Assert.True(_store.Delete(made.Id));

        Assert.Null(_store.Get(made.Id));
        Assert.Equal(0L, Count("live_view_slots"));
    }

    [Fact]
    public void The_order_is_replaced_whole_and_a_deleted_camera_leaves_it()
    {
        _store.SaveOrder(_ann, ["lot", "gate", "door"]);
        _store.SaveOrder(_bob, ["door"]);
        Assert.Equal(["lot", "gate", "door"], _store.Order(_ann));

        _store.SaveOrder(_ann, ["yard", "lot"]);
        Assert.Equal(["yard", "lot"], _store.Order(_ann));
        Assert.Equal(["door"], _store.Order(_bob));

        _cameras.Delete("yard");

        Assert.Equal(["lot"], _store.Order(_ann));
        Assert.Empty(_store.Order("nobody"));
    }

    [Fact]
    public void An_order_naming_a_camera_twice_changes_nothing()
    {
        _store.SaveOrder(_ann, ["lot", "gate"]);

        Assert.Throws<ArgumentException>(() => _store.SaveOrder(_ann, ["door", "door"]));

        Assert.Equal(["lot", "gate"], _store.Order(_ann));
    }

    [Fact]
    public void An_order_naming_an_unknown_camera_changes_nothing()
    {
        _store.SaveOrder(_ann, ["lot", "gate"]);

        Assert.Throws<SqliteException>(() => _store.SaveOrder(_ann, ["door", "nowhere"]));

        Assert.Equal(["lot", "gate"], _store.Order(_ann));
    }

    private long Count(string tableAndWhere)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableAndWhere};";
        return (long)command.ExecuteScalar()!;
    }
}
