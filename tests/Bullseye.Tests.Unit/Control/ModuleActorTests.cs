using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

/// <summary>What an added module may do: what its own rights say, on its own cameras. It has no role and stands for no user.</summary>
public class ModuleActorTests
{
    private const string Source = "module:1";
    private const string Dune = "dune";
    private const string Pantry = "pantry";

    private static readonly AccessAction[] AllActions = Enum.GetValues<AccessAction>();

    /// <summary>What needs an administrator when a person asks.</summary>
    private static readonly AccessAction[] AdminsAlone =
    [
        AccessAction.ManageUsers,
        AccessAction.ChangeSystemSettings,
        AccessAction.ViewAudit,
        AccessAction.TuneStream,
        AccessAction.TestPtz,
    ];

    /// <summary>The features that give names, and one that is open to everybody by default.</summary>
    private static readonly UserFeature[] Features =
    [
        new("faces", new FeatureDefaults(FeatureLevel.None, FeatureLevel.None)),
        new("plates", new FeatureDefaults(FeatureLevel.View, FeatureLevel.None)),
        new("open_demo", new FeatureDefaults(FeatureLevel.Manage, FeatureLevel.Manage)),
    ];

    /// <summary>The actions each set of rights opens, written out by hand. A right that stands without the one it needs opens nothing.</summary>
    private static readonly Dictionary<TokenRights, AccessAction[]> Opens = new()
    {
        [TokenRights.None] = [],
        [TokenRights.Read] = [AccessAction.ViewEvents],
        [TokenRights.Images] = [],
        [TokenRights.Names] = [],
        [TokenRights.SeeMode] = [AccessAction.SeeMode],
        [TokenRights.SwitchMode] = [],
        [TokenRights.SendEvents] = [AccessAction.SendEvents],
        [TokenRights.Read | TokenRights.Images] = [AccessAction.ViewEvents, AccessAction.ViewRecordings],
        [TokenRights.Read | TokenRights.Names] = [AccessAction.ViewEvents],
        [TokenRights.SeeMode | TokenRights.SwitchMode] = [AccessAction.SeeMode, AccessAction.SwitchMode],
        [ModuleRightRules.All] =
        [
            AccessAction.ViewEvents, AccessAction.ViewRecordings, AccessAction.SeeMode, AccessAction.SwitchMode, AccessAction.SendEvents,
        ],
    };

    public static TheoryData<TokenRights> Sets => [.. Opens.Keys];

    [Theory]
    [MemberData(nameof(Sets))]
    public void A_module_may_do_what_its_rights_say_and_nothing_else(TokenRights rights)
    {
        Principal who = Module(rights, CameraScope.NoneExcept(Dune));

        foreach (AccessAction action in AllActions)
        {
            bool open = Opens[rights].Contains(action);
            bool aboutNoCamera = action is AccessAction.SeeMode or AccessAction.SwitchMode;

            AccessDecision mine = AccessControl.Decide(who, action, Dune);
            AccessDecision other = AccessControl.Decide(who, action, Pantry);

            Assert.True(open == mine.Allowed, $"{rights}, {action} on its camera: {mine}");
            Assert.True((open && aboutNoCamera) == other.Allowed, $"{rights}, {action} on another camera: {other}");
            Assert.Equal(open, ModuleRightRules.Allows(rights, action));
            if (open)
            {
                Assert.Equal(aboutNoCamera ? AccessReason.RoleAllows : AccessReason.InViewScope, mine.Reason);
            }
        }
    }

    [Fact]
    public void A_refusal_says_whether_a_right_would_help()
    {
        Assert.Equal(Deny(AccessReason.TokenRightMissing), AccessControl.Decide(Module(TokenRights.Read), AccessAction.SendEvents, Dune));
        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(Module(ModuleRightRules.All), AccessAction.ViewLive, Dune));

        // A set that is not closed allows nothing, not even what stands on its own in it.
        Principal broken = Module(TokenRights.Images | TokenRights.SendEvents);
        Assert.All(AllActions, action => Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(broken, action, Dune)));

        // With the right and the camera both wrong the right is named: another camera would not help.
        Assert.Equal(
            Deny(AccessReason.TokenRightMissing),
            AccessControl.Decide(Module(TokenRights.Read, CameraScope.None), AccessAction.SendEvents, Dune));
    }

    [Fact]
    public void A_module_is_never_an_administrator()
    {
        var actor = new ModuleActor(Source, ModuleRightRules.All, null);

        // The second is a mistake no code should make: the module decides, never the user beside it.
        foreach (Principal who in new[] { Principal.Of(actor), new Principal(User.Admin("a"), Module: actor) })
        {
            Assert.All(AdminsAlone, action => Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, action, Dune)));
            Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.Decide(who, AccessAction.ViewEvents, Dune));
            Assert.NotEqual(AccessReason.Admin, AccessControl.DecideFeature(who, Features[0], FeatureLevel.View).Reason);
        }

        Assert.NotEqual(Role.Admin, Principal.Of(actor).User.Role);
    }

    [Fact]
    public void A_camera_outside_its_list_reads_as_one_that_is_not_there()
    {
        Principal who = Module(ModuleRightRules.All, CameraScope.NoneExcept(Dune));

        foreach (AccessAction action in new[] { AccessAction.ViewEvents, AccessAction.ViewRecordings, AccessAction.SendEvents })
        {
            Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, action, Pantry));
            Assert.Equal(AccessControl.Decide(who, action, "no-such-camera"), AccessControl.Decide(who, action, Pantry));
        }
    }

    [Theory]
    [InlineData(null, AccessReason.CameraRequired)]
    [InlineData("", AccessReason.CameraRequired)]
    [InlineData("Dune", AccessReason.InvalidCameraId)]
    [InlineData(" dune", AccessReason.InvalidCameraId)]
    public void A_missing_or_misspelt_camera_is_refused_before_the_rights_are_asked(string? cameraId, AccessReason reason)
    {
        foreach (Principal who in new[] { Module(ModuleRightRules.All), Module(TokenRights.None) })
        {
            Assert.All(
                AllActions.Where(AccessControl.ConcernsCamera),
                action => Assert.Equal(Deny(reason), AccessControl.Decide(who, action, cameraId)));
            Assert.Equal(Deny(reason), AccessControl.DecideName(who, Features[0], cameraId!));
        }

        Assert.True(AccessControl.ConcernsCamera(AccessAction.SendEvents));
    }

    [Fact]
    public void An_action_this_version_does_not_know_is_refused()
    {
        Assert.Equal(Deny(AccessReason.UnknownAction), AccessControl.Decide(Module(ModuleRightRules.All), (AccessAction)(-1), Dune));
        Assert.Equal(Deny(AccessReason.UnknownAction), AccessControl.Decide(Module(ModuleRightRules.All), AllActions.Max() + 1, Dune));
    }

    [Fact]
    public void Every_camera_means_a_later_one_too()
    {
        Assert.True(AccessControl.Decide(Module(ModuleRightRules.All), AccessAction.SendEvents, "added-later").Allowed);
        Assert.True(AccessControl.DecideName(Module(ModuleRightRules.All), Features[0], "added-later").Allowed);
    }

    [Fact]
    public void Every_camera_but_some_leaves_those_out_and_takes_a_later_one_in()
    {
        Principal who = Module(ModuleRightRules.All, CameraScope.AllExcept(Pantry));

        foreach (string camera in new[] { Dune, "added-later" })
        {
            Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.Decide(who, AccessAction.SendEvents, camera));
            Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.DecideName(who, Features[0], camera));
        }

        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.SendEvents, Pantry));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.DecideName(who, Features[0], Pantry));
    }

    [Fact]
    public void An_empty_list_is_no_camera()
    {
        Principal who = Module(ModuleRightRules.All, CameraScope.NoneExcept());

        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.SendEvents, Dune));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.DecideName(who, Features[0], Dune));

        // The mode is no camera's.
        Assert.True(AccessControl.Decide(who, AccessAction.SeeMode).Allowed);
    }

    [Fact]
    public void Names_are_told_only_with_the_names_right()
    {
        Principal named = Module(TokenRights.Read | TokenRights.Names, CameraScope.NoneExcept(Dune));

        foreach (UserFeature feature in Features)
        {
            Assert.Equal(Allow(AccessReason.InViewScope), AccessControl.DecideName(named, feature, Dune));
            Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.DecideName(named, feature, Pantry));
            Assert.Equal(
                Deny(AccessReason.TokenRightMissing),
                AccessControl.DecideName(Module(ModuleRightRules.All & ~TokenRights.Names), feature, Dune));
            Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.DecideName(Module(TokenRights.Names), feature, Dune));
        }
    }

    [Fact]
    public void A_module_looks_at_a_feature_with_the_names_right_and_changes_none()
    {
        foreach (UserFeature feature in Features)
        {
            Principal all = Module(ModuleRightRules.All);
            Assert.Equal(Allow(AccessReason.RoleAllows), AccessControl.DecideFeature(all, feature, FeatureLevel.View));
            Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.DecideFeature(all, feature, FeatureLevel.Manage));
            Assert.Equal(Deny(AccessReason.UnknownAction), AccessControl.DecideFeature(all, feature, (FeatureLevel)(-1)));
            Assert.Equal(
                Deny(AccessReason.TokenRightMissing),
                AccessControl.DecideFeature(Module(ModuleRightRules.All & ~TokenRights.Names), feature, FeatureLevel.View));
        }
    }

    [Fact]
    public void Code_that_asks_only_for_the_user_is_refused()
    {
        User user = Principal.Of(new ModuleActor(Source, ModuleRightRules.All, null)).User;

        Assert.Equal(Source, user.Id);
        Assert.True(user.IsNobody);
        AssertRefusedEverything(user);
    }

    [Fact]
    public void Nobody_has_no_level_of_any_feature()
    {
        User nobody = User.Nobody("n");
        User dressedUp = nobody with { Role = Role.Admin, Features = new([KeyValuePair.Create("open_demo", FeatureLevel.Manage)]) };

        Assert.All(Features, feature =>
        {
            Assert.Equal(FeatureLevel.None, FeatureRules.LevelOf(nobody, feature));
            Assert.Equal(FeatureLevel.None, FeatureRules.LevelOf(dressedUp, feature));
            Assert.Equal(FeatureLevel.None, FeatureRules.LevelOf(dressedUp with { Role = Role.Viewer }, feature));
        });
    }

    [Fact]
    public void Only_a_signed_in_user_is_a_person()
    {
        var actor = new ModuleActor(Source, ModuleRightRules.All, null);
        User admin = User.Admin("a");

        Assert.True(new Principal(admin).IsPerson);
        Assert.True(new Principal(User.Viewer("v", CameraScope.None)).IsPerson);
        Assert.False(new Principal(admin, new ApiToken("t", "a", TokenRightRules.All)).IsPerson);
        Assert.False(Principal.Of(actor).IsPerson);
        Assert.False(new Principal(admin, Module: actor).IsPerson);
        Assert.False(new Principal(User.Nobody("n")).IsPerson);
        Assert.False(new Principal(null!).IsPerson);
    }

    [Fact]
    public void Nobody_is_refused_everything_whatever_is_added_to_them()
    {
        User nobody = User.Nobody("n");

        AssertRefusedEverything(nobody);
        AssertRefusedEverything(nobody with { Role = Role.Admin, ViewScope = CameraScope.All, EditScope = CameraScope.All, Permissions = Permissions.All });
        Assert.All(
            new[] { User.Admin("a"), User.Editor("e", CameraScope.All, CameraScope.All), User.Viewer("v", CameraScope.None) },
            somebody => Assert.False(somebody.IsNobody));
    }

    [Fact]
    public void Every_set_of_rights_is_closed_only_when_each_has_the_one_it_needs()
    {
        for (int bits = 0; bits < 64; bits++)
        {
            // Bit 0 read, 1 images, 2 names, 3 see mode, 4 switch mode, 5 send events, which needs none.
            bool closed = ((bits & 1) != 0 || (bits & 6) == 0) && ((bits & 8) != 0 || (bits & 16) == 0);
            Assert.True(closed == ModuleRightRules.IsClosed((TokenRights)bits), $"set {bits}");
        }

        Assert.Equal((TokenRights)63, ModuleRightRules.All);

        // A right this version does not know.
        Assert.False(ModuleRightRules.IsClosed(ModuleRightRules.All | (TokenRights)64));
        Assert.False(ModuleRightRules.Allows(ModuleRightRules.All | (TokenRights)64, AccessAction.SendEvents));
    }

    [Fact]
    public void The_wire_names_go_both_ways()
    {
        string[] names = ["read", "images", "names", "see_mode", "switch_mode", "send_events"];

        Assert.Equal(names, ModuleRightRules.NamesOf(ModuleRightRules.All));
        Assert.Empty(ModuleRightRules.NamesOf(TokenRights.None));
        Assert.True(ModuleRightRules.TryParse(names, out TokenRights all));
        Assert.Equal(ModuleRightRules.All, all);
        foreach (string name in names)
        {
            Assert.True(ModuleRightRules.TryParse([name], out TokenRights one));
            Assert.Equal([name], ModuleRightRules.NamesOf(one));
        }

        Assert.True(ModuleRightRules.TryParse([], out TokenRights empty));
        Assert.Equal(TokenRights.None, empty);
        foreach (string? unknown in new[] { "admin", "Send_events", "", null })
        {
            Assert.False(ModuleRightRules.TryParse(["send_events", unknown!], out TokenRights none));
            Assert.Equal(TokenRights.None, none);
        }
    }

    private static void AssertRefusedEverything(User user)
    {
        var who = new Principal(user);
        foreach (string? camera in new[] { Dune, null })
        {
            Assert.All(AllActions, action => Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.Decide(who, action, camera)));
        }

        foreach (UserFeature feature in Features)
        {
            Assert.All(
                Enum.GetValues<FeatureLevel>(),
                level => Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.DecideFeature(who, feature, level)));
            Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.DecideName(who, feature, Dune));
        }
    }

    private static Principal Module(TokenRights rights, CameraScope? scope = null) => Principal.Of(new ModuleActor(Source, rights, scope));

    private static AccessDecision Allow(AccessReason reason) => new(true, reason);

    private static AccessDecision Deny(AccessReason reason) => new(false, reason);
}
