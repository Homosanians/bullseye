using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.LiveViews;

namespace Bullseye.Tests.Unit.Control;

public class LiveViewRulesTests
{
    private static readonly string[] Cameras = ["gate", "yard", "door", "lot"];

    private static readonly DateTimeOffset Now = new(2026, 10, 24, 8, 0, 0, TimeSpan.Zero);

    /// <summary>The matrix of AccessControlTests, with the cameras each one may not watch written out by hand.</summary>
    public static TheoryData<string, string[]> Matrix => new()
    {
        { "admin", [] },
        { "editor", ["yard"] },
        { "viewer-all-except", ["yard", "lot"] },
        { "viewer-none-except", ["yard", "door", "lot"] },
        { "live-only", ["door"] },
    };

    private static Principal Who(string kind) => new(kind switch
    {
        "admin" => User.Admin("u-admin"),
        "editor" => User.Editor("u-editor", CameraScope.AllExcept("yard"), CameraScope.NoneExcept("door")),
        "viewer-all-except" => User.Viewer("u-viewer", CameraScope.AllExcept("yard", "lot")),
        "viewer-none-except" => User.Viewer("u-narrow", CameraScope.NoneExcept("gate")),
        "live-only" => User.Viewer("u-live", CameraScope.AllExcept("door")) with { Permissions = Permissions.Live },
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    });

    private static StoredLiveView View(LiveViewLayout layout, IReadOnlyList<string?> slots, bool shared = false, string? owner = "u-viewer") =>
        new("v1", owner, "Owner", "Wall", shared, layout, layout == LiveViewLayout.Fixed ? "3x3" : null, 1, slots, false, 10, 3, Now);

    private static LiveViewDraft Fixed(IReadOnlyList<string?> slots, string preset = "2x2", int pages = 1) =>
        new("Wall", false, LiveViewLayout.Fixed, preset, pages, slots, false, 10);

    private static LiveViewDraft Auto(IReadOnlyList<string?> slots) =>
        new("Wall", false, LiveViewLayout.Auto, null, 1, slots, false, 10);

    private static bool Watchable(string camera) => Cameras.Contains(camera);

    [Theory]
    [MemberData(nameof(Matrix))]
    public void For_every_viewer_of_the_matrix_a_hidden_camera_reads_exactly_as_an_empty_slot(string kind, string[] hidden)
    {
        StoredLiveView view = View(LiveViewLayout.Fixed, ["gate", null, "yard", "door", "lot", null, null, null, null]);
        string?[] expected = [.. view.Slots.Select(c => c is not null && hidden.Contains(c) ? null : c)];

        ViewerLiveView seen = LiveViewRules.ForViewer(view, Who(kind));

        Assert.Equal(expected, seen.Slots);
        Assert.Equal(expected, seen.View.Slots);

        Assert.Equal(Who(kind).User.Id == "u-viewer", seen.Mine);
        Assert.False(LiveViewRules.ForViewer(view with { Shared = true, OwnerId = Who(kind).User.Id }, Who(kind)).Mine);
        Assert.True(LiveViewRules.ForViewer(view with { OwnerId = Who(kind).User.Id }, Who(kind)).Mine);

        // Nothing else about the answer differs: the stored view reads the same once its slots are put back.
        Assert.Equal(view, seen.View with { Slots = view.Slots });
    }

    [Fact]
    public void An_automatic_view_leaves_out_a_hidden_camera_and_keeps_the_others_in_order()
    {
        StoredLiveView view = View(LiveViewLayout.Auto, ["lot", "gate", "yard", "door"]);

        ViewerLiveView seen = LiveViewRules.ForViewer(view, Who("viewer-all-except"));

        Assert.Equal(["gate", "door"], seen.Slots);
        Assert.Equal(["gate", "door"], seen.View.Slots);
    }

    [Fact]
    public void A_private_view_is_read_and_edited_by_its_owner_only()
    {
        StoredLiveView view = View(LiveViewLayout.Fixed, ["gate"], shared: false, owner: "u-viewer");

        Assert.True(LiveViewRules.MayRead(view, Who("viewer-all-except")));
        Assert.True(LiveViewRules.MayEdit(view, Who("viewer-all-except")));
        foreach (string other in new[] { "admin", "editor", "viewer-none-except", "live-only" })
        {
            Assert.False(LiveViewRules.MayRead(view, Who(other)));
            Assert.False(LiveViewRules.MayEdit(view, Who(other)));
        }
    }

    [Fact]
    public void A_shared_view_is_read_by_everyone_and_edited_by_admins_only()
    {
        StoredLiveView view = View(LiveViewLayout.Fixed, ["gate", "yard"], shared: true, owner: null);

        foreach (string kind in new[] { "admin", "editor", "viewer-all-except", "viewer-none-except", "live-only" })
        {
            Assert.True(LiveViewRules.MayRead(view, Who(kind)));
            Assert.Equal(kind == "admin", LiveViewRules.MayEdit(view, Who(kind)));
        }
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("viewer-all-except")]
    public void No_token_reads_or_edits_a_live_view_its_owners_private_one_included(string kind)
    {
        User owner = Who(kind).User;
        StoredLiveView[] views =
        [
            View(LiveViewLayout.Fixed, ["gate"], shared: false, owner: owner.Id),
            View(LiveViewLayout.Fixed, ["gate", "yard"], shared: true, owner: owner.Id),
        ];

        foreach (StoredLiveView view in views)
        {
            Assert.True(LiveViewRules.MayRead(view, new Principal(owner)));
            foreach (TokenRights rights in new[] { TokenRights.None, TokenRights.Read | TokenRights.Images, TokenRightRules.All })
            {
                foreach (CameraScope? scope in new[] { null, CameraScope.NoneExcept("gate") })
                {
                    var token = new Principal(owner, new ApiToken("t1", owner.Id, rights, scope));

                    Assert.False(LiveViewRules.MayRead(view, token));
                    Assert.False(LiveViewRules.MayEdit(view, token));
                    ViewerLiveView seen = LiveViewRules.ForViewer(view, token);
                    Assert.False(seen.Mine);
                    Assert.False(seen.MayEdit);
                }
            }
        }
    }

    [Fact]
    public void Nobody_but_a_person_reads_or_edits_a_live_view_one_under_their_own_id_included()
    {
        var module = new ModuleActor("module:1", ModuleRightRules.All, null);
        StoredLiveView[] views =
        [
            View(LiveViewLayout.Fixed, ["gate"], shared: true, owner: null),
            View(LiveViewLayout.Fixed, ["gate"], shared: false, owner: module.Source),
        ];

        // The last one is a module beside a person, which no code should make.
        Principal[] others = [Principal.Of(module), new(User.Nobody(module.Source)), new(User.Admin(module.Source), Module: module)];
        foreach (StoredLiveView view in views)
        {
            Assert.True(LiveViewRules.MayRead(view, new Principal(User.Admin(module.Source))));
            Assert.All(others, who =>
            {
                Assert.False(LiveViewRules.MayRead(view, who));
                Assert.False(LiveViewRules.MayEdit(view, who));
                Assert.False(LiveViewRules.ForViewer(view, who).Mine);
            });
        }
    }

    [Fact]
    public void A_shared_view_with_a_slot_that_is_no_camera_id_is_not_edited_by_an_admin()
    {
        StoredLiveView view = View(LiveViewLayout.Fixed, ["gate", "Not A Camera!"], shared: true, owner: null);

        Assert.False(LiveViewRules.MayEdit(view, Who("admin")));
        Assert.True(LiveViewRules.MayEdit(view with { Slots = ["gate", null] }, Who("admin")));
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(5, 1)]
    [InlineData(4, 2)]
    public void A_fixed_draft_must_have_exactly_the_slots_of_its_preset_and_pages(int slots, int pages)
    {
        IReadOnlyList<LiveViewFieldError> errors = LiveViewRules.Check(Fixed([.. new string?[slots]], "2x2", pages), Watchable);

        Assert.Contains(errors, e => e.Field == "slots" && e.Message == $"Must have {4 * pages} slots for this preset and these pages.");
    }

    [Fact]
    public void A_fixed_draft_of_the_right_size_with_empty_slots_is_accepted()
    {
        Assert.Empty(LiveViewRules.Check(Fixed(["gate", null, "yard", null]), Watchable));
        Assert.Empty(LiveViewRules.Check(Fixed([.. new string?[8]], "2x2", 2), Watchable));
    }

    [Fact]
    public void An_automatic_draft_with_an_empty_slot_is_refused()
    {
        IReadOnlyList<LiveViewFieldError> errors = LiveViewRules.Check(Auto(["gate", null]), Watchable);

        Assert.Contains(errors, e => e.Field == "slots" && e.Message == "An automatic view has no empty slots.");
    }

    [Fact]
    public void A_camera_twice_in_a_draft_is_refused_on_its_second_place()
    {
        IReadOnlyList<LiveViewFieldError> errors = LiveViewRules.Check(Fixed(["gate", "yard", "gate", null]), Watchable);

        LiveViewFieldError error = Assert.Single(errors);
        Assert.Equal(new LiveViewFieldError("slots[2]", "This camera is already in the view."), error);
    }

    [Fact]
    public void A_hidden_camera_and_an_unknown_camera_get_the_same_error()
    {
        IReadOnlyList<LiveViewFieldError> hidden = LiveViewRules.Check(Fixed(["gate", "yard", null, null]), static c => c == "gate");
        IReadOnlyList<LiveViewFieldError> unknown = LiveViewRules.Check(Fixed(["gate", "nowhere", null, null]), static c => c == "gate");
        IReadOnlyList<LiveViewFieldError> malformed = LiveViewRules.Check(Fixed(["gate", "Not A Camera!", null, null]), static c => c == "gate");

        Assert.Equal(new LiveViewFieldError("slots[1]", "No such camera."), Assert.Single(hidden));
        Assert.Equal(hidden, unknown);
        Assert.Equal(hidden, malformed);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(301)]
    [InlineData(0)]
    public void A_cycle_interval_outside_five_to_three_hundred_seconds_is_refused(int seconds)
    {
        LiveViewDraft draft = Auto(["gate"]) with { CycleSeconds = seconds };

        Assert.Contains(LiveViewRules.Check(draft, Watchable), e => e.Field == "cycle.seconds");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(300)]
    public void A_cycle_interval_at_either_end_is_accepted(int seconds)
    {
        Assert.Empty(LiveViewRules.Check(Auto(["gate"]) with { CycleSeconds = seconds }, Watchable));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void A_name_that_is_empty_is_refused(string? name)
    {
        Assert.Contains(LiveViewRules.Check(Auto(["gate"]) with { Name = name }, Watchable), e => e.Field == "name");
    }

    [Fact]
    public void A_name_of_sixty_one_characters_is_refused_and_sixty_is_not()
    {
        Assert.Contains(LiveViewRules.Check(Auto(["gate"]) with { Name = new string('x', 61) }, Watchable), e => e.Field == "name");
        Assert.Empty(LiveViewRules.Check(Auto(["gate"]) with { Name = new string('x', 60) }, Watchable));
    }
}
