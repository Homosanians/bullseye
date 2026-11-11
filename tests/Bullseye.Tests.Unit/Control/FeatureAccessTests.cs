using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

/// <summary>Permissions layer 1: a level per feature and user, the defaults by preset, and the decision.</summary>
public class FeatureAccessTests
{
    private static readonly UserFeature Plates = new("lists_demo", new FeatureDefaults(FeatureLevel.View, FeatureLevel.None));

    private static User ViewOnly(params (string Id, FeatureLevel Level)[] chosen) =>
        User.Viewer("vic", CameraScope.NoneExcept("gate")) with { Features = new FeatureLevelDictionary(chosen.ToDictionary(each => each.Id, each => each.Level)) };

    private static User WithSet(Permissions set) =>
        new("cora", PermissionRules.RoleFor(AccessLevel.Custom, set), CameraScope.NoneExcept("gate"), CameraScope.None) { Permissions = set };

    [Fact]
    public void The_defaults_follow_the_preset_so_nobody_silently_gains_or_loses_much()
    {
        // The migration of existing users: full manages, view only views, live only has none, custom with Playback views.
        Assert.Equal(FeatureLevel.Manage, FeatureRules.LevelOf(User.Admin("amy"), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.View, FeatureRules.LevelOf(ViewOnly(), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.None, FeatureRules.LevelOf(WithSet(PermissionRules.Preset(AccessLevel.LiveOnly)), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.View, FeatureRules.LevelOf(WithSet(Permissions.Live | Permissions.Playback | Permissions.DeleteFootage), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.None, FeatureRules.LevelOf(WithSet(Permissions.Live | Permissions.Talk), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.View, FeatureRules.LevelOf(User.Editor("ed", CameraScope.All, CameraScope.All), FeatureRules.Cases));

        // A module's feature follows its own declared defaults the same way.
        var generous = new UserFeature("demo", new FeatureDefaults(FeatureLevel.Manage, FeatureLevel.View));
        Assert.Equal(FeatureLevel.Manage, FeatureRules.LevelOf(ViewOnly(), generous));
        Assert.Equal(FeatureLevel.View, FeatureRules.LevelOf(WithSet(Permissions.Live), generous));
    }

    [Fact]
    public void A_chosen_level_wins_over_the_default_and_an_admin_always_manages()
    {
        Assert.Equal(FeatureLevel.Manage, FeatureRules.LevelOf(ViewOnly(("cases", FeatureLevel.Manage)), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.None, FeatureRules.LevelOf(ViewOnly(("cases", FeatureLevel.None)), FeatureRules.Cases));
        Assert.Equal(FeatureLevel.View, FeatureRules.LevelOf(ViewOnly(("cases", FeatureLevel.None)), Plates));
        Assert.Equal(FeatureLevel.Manage, FeatureRules.LevelOf(User.Admin("amy") with { Features = new FeatureLevelDictionary(new Dictionary<string, FeatureLevel> { ["cases"] = FeatureLevel.None }) }, FeatureRules.Cases));
    }

    [Fact]
    public void The_decision_allows_the_level_and_every_level_below_it()
    {
        var who = new Principal(ViewOnly());
        Assert.True(AccessControl.DecideFeature(who, FeatureRules.Cases, FeatureLevel.View).Allowed);
        Assert.Equal(new AccessDecision(false, AccessReason.FeatureLevelTooLow), AccessControl.DecideFeature(who, FeatureRules.Cases, FeatureLevel.Manage));
        Assert.Equal(new AccessDecision(true, AccessReason.Admin), AccessControl.DecideFeature(new Principal(User.Admin("amy")), Plates, FeatureLevel.Manage));
        Assert.Equal(new AccessDecision(false, AccessReason.NoPrincipal), AccessControl.DecideFeature(null, Plates, FeatureLevel.None));
    }

    [Fact]
    public void A_token_never_has_more_than_its_owner_and_a_lower_role_caps_it_at_that_roles_default()
    {
        User manager = ViewOnly(("cases", FeatureLevel.Manage));
        Assert.True(AccessControl.DecideFeature(new Principal(manager, ApiToken.Create("t", "vic")), FeatureRules.Cases, FeatureLevel.Manage).Allowed);

        User viewer = ViewOnly(("cases", FeatureLevel.View));
        Assert.False(AccessControl.DecideFeature(new Principal(viewer, ApiToken.Create("t", "vic", Role.Admin)), FeatureRules.Cases, FeatureLevel.Manage).Allowed);

        // An admin's viewer token views cases, as a view-only user does, and changes none.
        User admin = User.Admin("amy");
        Assert.True(AccessControl.DecideFeature(new Principal(admin, ApiToken.Create("t", "amy")), FeatureRules.Cases, FeatureLevel.View).Allowed);
        Assert.Equal(
            new AccessDecision(false, AccessReason.TokenTooNarrow),
            AccessControl.DecideFeature(new Principal(admin, ApiToken.Create("t", "amy")), FeatureRules.Cases, FeatureLevel.Manage));
        Assert.True(AccessControl.DecideFeature(new Principal(admin, ApiToken.Create("t", "amy", Role.Admin)), FeatureRules.Cases, FeatureLevel.Manage).Allowed);

        // Someone else's token is refused.
        Assert.Equal(
            new AccessDecision(false, AccessReason.TokenOwnerMismatch),
            AccessControl.DecideFeature(new Principal(manager, ApiToken.Create("t", "amy")), FeatureRules.Cases, FeatureLevel.View));
    }

    [Theory]
    [InlineData("none", FeatureLevel.None)]
    [InlineData("view", FeatureLevel.View)]
    [InlineData("manage", FeatureLevel.Manage)]
    public void The_wire_names_go_both_ways(string wire, FeatureLevel level)
    {
        Assert.True(FeatureRules.TryParse(wire, out FeatureLevel read));
        Assert.Equal(level, read);
        Assert.Equal(wire, FeatureRules.WireName(level));
        Assert.False(FeatureRules.TryParse("Manage", out _));
        Assert.False(FeatureRules.TryParse(null, out _));
    }
}
