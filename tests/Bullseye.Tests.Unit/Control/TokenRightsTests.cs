using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

/// <summary>What a token may do: the rights it holds, on the cameras in its list, and never more than its owner may now.</summary>
public class TokenRightsTests
{
    private const string Gate = "gate";
    private const string Yard = "yard";

    private static readonly AccessAction[] AllActions = Enum.GetValues<AccessAction>();

    private static readonly UserFeature Feature = new("demo", new FeatureDefaults(FeatureLevel.View, FeatureLevel.None));

    /// <summary>The whole of what is open to tokens, written out by hand. Every other action is closed to them.</summary>
    private static readonly Dictionary<AccessAction, TokenRights> Open = new()
    {
        [AccessAction.ViewEvents] = TokenRights.Read,
        [AccessAction.ViewRecordings] = TokenRights.Images,
        [AccessAction.SeeMode] = TokenRights.SeeMode,
        [AccessAction.SwitchMode] = TokenRights.SwitchMode,
    };

    public static TheoryData<int> AllSets => [.. Enumerable.Range(0, 32)];

    [Fact]
    public void Only_these_actions_are_open_to_a_token()
    {
        Assert.All(AllActions, action => Assert.Equal(Open.GetValueOrDefault(action, TokenRights.None), TokenRightRules.NeededFor(action)));
        Assert.Equal(TokenRights.None, TokenRightRules.NeededFor((AccessAction)(-1)));
        Assert.Equal(TokenRights.None, TokenRightRules.NeededFor((AccessAction)99));
    }

    [Fact]
    public void An_admins_token_with_every_right_may_do_nothing_else()
    {
        Principal who = AdminsToken(TokenRightRules.All);

        Assert.All(
            AllActions.Where(action => !Open.ContainsKey(action) && action != AccessAction.SendEvents),
            action => Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.Decide(who, action, Gate)));
        Assert.Equal(Deny(AccessReason.ModuleOnly), AccessControl.Decide(who, AccessAction.SendEvents, Gate));
        Assert.All(Open.Keys, action => Assert.Equal(Allow(AccessReason.Admin), AccessControl.Decide(who, action, Gate)));
    }

    [Theory]
    [MemberData(nameof(AllSets))]
    public void Every_set_of_rights_allows_exactly_its_actions(int bits)
    {
        // An independent oracle: bit 0 read, 1 images, 2 names, 3 see mode, 4 switch mode.
        bool read = (bits & 1) != 0;
        bool images = (bits & 2) != 0;
        bool names = (bits & 4) != 0;
        bool seeMode = (bits & 8) != 0;
        bool switchMode = (bits & 16) != 0;
        bool closed = (read || (!images && !names)) && (seeMode || !switchMode);
        Principal who = AdminsToken((TokenRights)bits, CameraScope.NoneExcept(Gate));

        Assert.Equal(closed, TokenRightRules.IsClosed((TokenRights)bits));
        foreach (AccessAction action in AllActions)
        {
            // Asked without a camera, for a request about all of them: the right alone.
            Assert.Equal(AccessControl.Decide(who, action, Gate).Allowed, TokenRightRules.Allows((TokenRights)bits, action));
            foreach (string camera in new[] { Gate, Yard })
            {
                bool inScope = camera == Gate;
                bool expected = closed && action switch
                {
                    AccessAction.ViewEvents => read && inScope,
                    AccessAction.ViewRecordings => images && inScope,

                    // The mode is no camera's, so the token's list of cameras does not touch it.
                    AccessAction.SeeMode => seeMode,
                    AccessAction.SwitchMode => switchMode,
                    _ => false,
                };

                AccessDecision decision = AccessControl.Decide(who, action, camera);

                Assert.True(expected == decision.Allowed, $"set {bits}, {action} on {camera}: expected {expected}, got {decision}");
                if (!closed)
                {
                    // Sending events is refused to the owner first, as a module's alone.
                    AccessReason reason = action == AccessAction.SendEvents ? AccessReason.ModuleOnly : AccessReason.TokenTooNarrow;
                    Assert.Equal(Deny(reason), decision);
                }
            }
        }
    }

    [Fact]
    public void A_right_missing_is_told_from_a_camera_out_of_scope()
    {
        Principal who = AdminsToken(TokenRights.Read, CameraScope.NoneExcept(Gate));

        Assert.Equal(Deny(AccessReason.TokenRightMissing), AccessControl.Decide(who, AccessAction.ViewRecordings, Gate));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(who, AccessAction.ViewEvents, Yard));

        // With both wrong the right is named: another camera would not help.
        Assert.Equal(Deny(AccessReason.TokenRightMissing), AccessControl.Decide(who, AccessAction.ViewRecordings, Yard));
    }

    [Fact]
    public void A_token_never_does_more_than_its_owner_now()
    {
        User owner = User.Viewer("v", CameraScope.NoneExcept(Gate));
        User withoutPlayback = owner with { Permissions = Permissions.Live };
        var token = new ApiToken("t", "v", TokenRightRules.All);

        Assert.True(AccessControl.Decide(new Principal(owner, token), AccessAction.ViewRecordings, Gate).Allowed);
        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.Decide(new Principal(withoutPlayback, token), AccessAction.ViewRecordings, Gate));
        Assert.True(AccessControl.Decide(new Principal(withoutPlayback, token), AccessAction.ViewEvents, Gate).Allowed);

        // The owner's cameras and the owner's own say over the mode hold too.
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.Decide(new Principal(owner, token), AccessAction.ViewEvents, Yard));
        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.Decide(new Principal(owner, token), AccessAction.SwitchMode));
    }

    [Fact]
    public void The_owners_refusal_comes_back_unchanged_whatever_the_token_holds()
    {
        User viewer = User.Viewer("v", CameraScope.NoneExcept(Gate));

        foreach (TokenRights rights in new[] { TokenRights.None, TokenRights.Images, TokenRightRules.All })
        {
            var who = new Principal(viewer, new ApiToken("t", "v", rights));
            foreach (AccessAction action in AllActions)
            {
                AccessDecision asOwner = AccessControl.Decide(new Principal(viewer), action, Yard);
                if (!asOwner.Allowed)
                {
                    Assert.Equal(asOwner, AccessControl.Decide(who, action, Yard));
                }
            }
        }
    }

    [Fact]
    public void Every_signed_in_user_sees_the_mode_and_only_a_token_with_the_right_does()
    {
        User nothing = User.Viewer("v", CameraScope.None) with { Permissions = Permissions.None };

        Assert.False(AccessControl.ConcernsCamera(AccessAction.SeeMode));
        Assert.Equal(Allow(AccessReason.RoleAllows), AccessControl.Decide(new Principal(nothing), AccessAction.SeeMode));
        Assert.Equal(Allow(AccessReason.Admin), AccessControl.Decide(new Principal(User.Admin("a")), AccessAction.SeeMode));
        Assert.True(AccessControl.Decide(new Principal(nothing, new ApiToken("t", "v", TokenRights.SeeMode)), AccessAction.SeeMode).Allowed);
        Assert.Equal(
            Deny(AccessReason.TokenRightMissing),
            AccessControl.Decide(new Principal(nothing, new ApiToken("t", "v", TokenRights.Read)), AccessAction.SeeMode));
    }

    [Fact]
    public void A_name_needs_the_right_the_feature_and_the_owners_recordings()
    {
        User owner = User.Viewer("v", CameraScope.NoneExcept(Gate));
        var names = new ApiToken("t", "v", TokenRights.Read | TokenRights.Names);

        Assert.True(AccessControl.DecideName(new Principal(owner, names), Feature, Gate).Allowed);

        // The right.
        var images = new ApiToken("t", "v", TokenRights.Read | TokenRights.Images);
        Assert.Equal(Deny(AccessReason.TokenRightMissing), AccessControl.DecideName(new Principal(owner, images), Feature, Gate));

        // The owner's recordings on the camera: the permission, and the camera in the owner's list.
        User withoutPlayback = owner with { Permissions = Permissions.Live, Features = Level(FeatureLevel.View) };
        Assert.Equal(Deny(AccessReason.PermissionMissing), AccessControl.DecideName(new Principal(withoutPlayback, names), Feature, Gate));
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.DecideName(new Principal(owner, names), Feature, Yard));

        // The owner's feature.
        User withoutFeature = owner with { Features = Level(FeatureLevel.None) };
        Assert.Equal(Deny(AccessReason.FeatureLevelTooLow), AccessControl.DecideName(new Principal(withoutFeature, names), Feature, Gate));
    }

    [Fact]
    public void A_name_is_held_to_the_tokens_owner_its_cameras_and_a_closed_set()
    {
        User admin = User.Admin("a");
        const TokenRights Names = TokenRights.Read | TokenRights.Names;

        Principal scoped = AdminsToken(Names, CameraScope.NoneExcept(Gate));
        Assert.True(AccessControl.DecideName(scoped, Feature, Gate).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.DecideName(scoped, Feature, Yard));

        Assert.Equal(Deny(AccessReason.TokenTooNarrow), AccessControl.DecideName(AdminsToken(TokenRights.Names), Feature, Gate));
        Assert.Equal(
            Deny(AccessReason.TokenOwnerMismatch),
            AccessControl.DecideName(new Principal(admin, new ApiToken("t", "someone-else", Names)), Feature, Gate));
    }

    [Fact]
    public void A_user_is_told_a_name_with_the_feature_and_the_recordings_of_the_camera()
    {
        User viewer = User.Viewer("v", CameraScope.NoneExcept(Gate));

        Assert.True(AccessControl.DecideName(new Principal(viewer), Feature, Gate).Allowed);
        Assert.Equal(Deny(AccessReason.OutsideViewScope), AccessControl.DecideName(new Principal(viewer), Feature, Yard));
        Assert.Equal(
            Deny(AccessReason.FeatureLevelTooLow),
            AccessControl.DecideName(new Principal(viewer with { Features = Level(FeatureLevel.None) }), Feature, Gate));
        Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.DecideName(null, Feature, Gate));
        Assert.Equal(Deny(AccessReason.NoPrincipal), AccessControl.DecideName(new Principal(null!), Feature, Gate));
    }

    [Theory]
    [InlineData(null, AccessReason.CameraRequired)]
    [InlineData("", AccessReason.CameraRequired)]
    [InlineData("Gate", AccessReason.InvalidCameraId)]
    [InlineData(" gate", AccessReason.InvalidCameraId)]
    [InlineData("gate/../yard", AccessReason.InvalidCameraId)]
    public void A_name_without_a_camera_or_on_an_id_that_is_not_canonical_is_refused_to_everyone(string? cameraId, AccessReason reason)
    {
        User viewer = User.Viewer("v", CameraScope.All);
        Principal[] everyone =
        [
            new(User.Admin("a")),
            new(viewer),
            new(viewer with { Features = Level(FeatureLevel.None) }),
            AdminsToken(TokenRightRules.All),
            AdminsToken(TokenRights.Read),

            // A token limited to one camera must not be told a name because the caller forgot which camera it was seen on.
            AdminsToken(TokenRightRules.All, CameraScope.NoneExcept(Gate)),
        ];

        Assert.All(everyone, who =>
        {
            Assert.Equal(Deny(reason), AccessControl.DecideName(who, Feature, cameraId!));
            Assert.Equal(AccessControl.Decide(who, AccessAction.ViewRecordings, cameraId), AccessControl.DecideName(who, Feature, cameraId!));
        });
    }

    [Fact]
    public void Rights_need_the_ones_they_stand_on()
    {
        Assert.False(TokenRightRules.IsClosed(TokenRights.Images));
        Assert.True(TokenRightRules.IsClosed(TokenRights.Images | TokenRights.Read));
        Assert.False(TokenRightRules.IsClosed(TokenRights.Names));
        Assert.True(TokenRightRules.IsClosed(TokenRights.Names | TokenRights.Read));
        Assert.False(TokenRightRules.IsClosed(TokenRights.SwitchMode));
        Assert.True(TokenRightRules.IsClosed(TokenRights.SwitchMode | TokenRights.SeeMode));
        Assert.True(TokenRightRules.IsClosed(TokenRightRules.All));

        // A right this version does not know.
        Assert.False(TokenRightRules.IsClosed(TokenRightRules.All | (TokenRights)64));
    }

    [Fact]
    public void Sending_events_is_no_right_of_a_token()
    {
        Assert.Equal((TokenRights)32, TokenRights.SendEvents);
        Assert.False(TokenRightRules.TryParse(["read", "send_events"], out TokenRights none));
        Assert.Equal(TokenRights.None, none);
        Assert.False(TokenRightRules.All.HasFlag(TokenRights.SendEvents));
        Assert.False(TokenRightRules.IsClosed(TokenRights.SendEvents));
        Assert.False(TokenRightRules.IsClosed(TokenRightRules.All | TokenRights.SendEvents));
        Assert.Equal(TokenRights.None, TokenRightRules.NeededFor(AccessAction.SendEvents));
        Assert.False(TokenRightRules.Allows(TokenRights.SendEvents, AccessAction.SendEvents));
        Assert.Equal(
            Deny(AccessReason.ModuleOnly),
            AccessControl.Decide(AdminsToken(TokenRightRules.All | TokenRights.SendEvents), AccessAction.SendEvents, Gate));
    }

    [Theory]
    [InlineData(TokenRights.Read, "read")]
    [InlineData(TokenRights.Images, "images")]
    [InlineData(TokenRights.Names, "names")]
    [InlineData(TokenRights.SeeMode, "see_mode")]
    [InlineData(TokenRights.SwitchMode, "switch_mode")]
    public void The_wire_names_go_both_ways(TokenRights right, string wire)
    {
        Assert.Equal(wire, TokenRightRules.WireName(right));
        Assert.True(TokenRightRules.TryParse([wire], out TokenRights read));
        Assert.Equal(right, read);
    }

    [Fact]
    public void Several_names_make_one_set_and_an_unknown_name_makes_none()
    {
        Assert.True(TokenRightRules.TryParse(["read", "images", "read"], out TokenRights set));
        Assert.Equal(TokenRights.Read | TokenRights.Images, set);
        Assert.True(TokenRightRules.TryParse([], out TokenRights empty));
        Assert.Equal(TokenRights.None, empty);

        foreach (string? unknown in new[] { "Read", "manage", "", "1", null })
        {
            Assert.False(TokenRightRules.TryParse(["read", unknown!], out TokenRights none));
            Assert.Equal(TokenRights.None, none);
        }

        Assert.Throws<ArgumentException>(() => TokenRightRules.WireName(TokenRights.None));
        Assert.Throws<ArgumentException>(() => TokenRightRules.WireName(TokenRights.Read | TokenRights.Images));
    }

    private static Principal AdminsToken(TokenRights rights, CameraScope? scope = null) =>
        new(User.Admin("a"), new ApiToken("t", "a", rights, scope));

    private static FeatureLevelDictionary Level(FeatureLevel level) => new([KeyValuePair.Create(Feature.Id, level)]);

    private static AccessDecision Allow(AccessReason reason) => new(true, reason);

    private static AccessDecision Deny(AccessReason reason) => new(false, reason);
}
