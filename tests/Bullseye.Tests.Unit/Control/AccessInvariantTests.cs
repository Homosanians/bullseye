using Bullseye.Control.Domain.Access;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// Property-style tests: each seed draws many random users and tokens, and the
/// invariants must hold for every one, on every action and every camera.
/// </summary>
public class AccessInvariantTests
{
    private const int UsersPerSeed = 300;

    private static readonly string[] Cameras = ["c0", "c1", "c2", "c3", "c4", "c5"];
    private static readonly AccessAction[] AllActions = Enum.GetValues<AccessAction>();

    private static readonly AccessAction[] ViewActions =
    [
        AccessAction.ViewLive,
        AccessAction.ViewRecordings,
        AccessAction.Export,
        AccessAction.ViewEvents,
    ];

    private static readonly AccessAction[] EditActions =
    [
        AccessAction.EditCamera,
        AccessAction.AddCamera,
        AccessAction.DeleteCamera,
        AccessAction.ManageUsers,
        AccessAction.ChangeSystemSettings,
        AccessAction.TuneStream,
        AccessAction.ControlPtz,
        AccessAction.TestPtz,
    ];

    public static TheoryData<int> Seeds => [1, 2, 3, 5, 8, 13, 21, 34];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void An_admin_is_always_allowed_but_for_what_is_a_modules_alone(int seed)
    {
        foreach (User user in Users(seed).Where(user => user.Role == Role.Admin))
        {
            Assert.All(
                Requests().Where(request => request.Action != AccessAction.SendEvents),
                request => Assert.True(Allowed(new Principal(user), request), Describe(user, request)));
            Assert.All(
                Cameras,
                camera => Assert.Equal(
                    new AccessDecision(false, AccessReason.ModuleOnly),
                    AccessControl.Decide(new Principal(user), AccessAction.SendEvents, camera)));
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_viewer_is_never_allowed_an_edit_action(int seed)
    {
        foreach (User user in Users(seed).Where(user => user.Role == Role.Viewer))
        {
            Assert.All(
                Requests().Where(request => EditActions.Contains(request.Action)),
                request => Assert.False(Allowed(new Principal(user), request), Describe(user, request)));
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Nobody_but_an_admin_may_delete_and_no_token_may(int seed)
    {
        var random = new Random(seed);
        foreach (User user in Users(seed))
        {
            ApiToken token = Token(random, user);
            foreach (string camera in Cameras)
            {
                var request = (AccessAction.DeleteCamera, camera);
                Assert.Equal(user.Role == Role.Admin, Allowed(new Principal(user), request));
                Assert.False(Allowed(new Principal(user, token), request), Describe(user, request));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Editing_implies_viewing_and_no_token_edits(int seed)
    {
        var random = new Random(seed);
        int editableByUser = 0;
        int editableByToken = 0;
        int editableOutsideTheViewScope = 0;
        foreach (User user in Users(seed))
        {
            foreach (Principal who in new[] { new Principal(user), new Principal(user, Token(random, user)) })
            {
                foreach (string camera in Cameras.Where(camera => Allowed(who, (AccessAction.EditCamera, camera))))
                {
                    Assert.All(ViewActions, action => Assert.True(Allowed(who, (action, camera)), Describe(user, (action, camera))));
                    editableByUser += who.Token is null ? 1 : 0;
                    editableByToken += who.Token is null ? 0 : 1;
                    editableOutsideTheViewScope += user.Role == Role.Editor && !user.ViewScope.Contains(camera) ? 1 : 0;
                }
            }
        }

        Assert.Equal(0, editableByToken);

        // Guards the test itself: it must have met editable cameras, and the case the rule
        // exists for, a camera the view scope leaves out.
        Assert.True(editableByUser > 0);
        Assert.True(editableOutsideTheViewScope > 0);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_token_never_exceeds_its_owner(int seed)
    {
        var random = new Random(seed);
        int allowedByToken = 0;
        foreach (User user in Users(seed))
        {
            ApiToken token = Token(random, user);
            foreach ((AccessAction Action, string? Camera) request in Requests())
            {
                if (Allowed(new Principal(user, token), request))
                {
                    allowedByToken++;
                    Assert.True(Allowed(new Principal(user), request), Describe(user, request));
                }
            }
        }

        // Guards the test itself: tokens that allow nothing would pass it trivially.
        Assert.True(allowedByToken > 0);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_token_never_exceeds_its_owner_after_the_owner_is_narrowed(int seed)
    {
        var random = new Random(seed);
        int stillAllowed = 0;
        int lostByNarrowing = 0;
        foreach (User user in Users(seed))
        {
            ApiToken token = Token(random, user);
            User narrowed = user with
            {
                Role = (Role)random.Next((int)user.Role + 1),
                ViewScope = CameraScope.NoneExcept(Cameras.Where(camera => user.ViewScope.Contains(camera) && random.Next(2) == 0)),
                EditScope = CameraScope.NoneExcept(Cameras.Where(camera => user.EditScope.Contains(camera) && random.Next(2) == 0)),
            };

            foreach ((AccessAction Action, string? Camera) request in Requests())
            {
                bool before = Allowed(new Principal(user, token), request);
                if (Allowed(new Principal(narrowed, token), request))
                {
                    stillAllowed++;
                    Assert.True(Allowed(new Principal(narrowed), request), Describe(narrowed, request));
                    Assert.True(before, Describe(user, request));
                }
                else if (before)
                {
                    lostByNarrowing++;
                }
            }
        }

        // Guards the test itself: the same tokens must have kept some access and lost some.
        Assert.True(stillAllowed > 0);
        Assert.True(lostByNarrowing > 0);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_deleted_camera_is_in_no_list_and_no_other_camera_is_affected(int seed)
    {
        var random = new Random(seed);
        foreach (User user in Users(seed))
        {
            ApiToken token = Token(random, user);
            string deleted = Cameras[random.Next(Cameras.Length)];

            User userAfter = ScopeRules.CameraDeleted(user, deleted);
            ApiToken tokenAfter = ScopeRules.CameraDeleted(token, deleted);

            Assert.DoesNotContain(deleted, userAfter.ViewScope.Cameras);
            Assert.DoesNotContain(deleted, userAfter.EditScope.Cameras);
            Assert.DoesNotContain(deleted, tokenAfter.Scope?.Cameras ?? []);
            foreach ((AccessAction Action, string? Camera) request in Requests().Where(request => request.Camera != deleted))
            {
                Assert.Equal(Allowed(new Principal(user, token), request), Allowed(new Principal(userAfter, tokenAfter), request));

                bool before = Allowed(new Principal(user), request);
                bool after = Allowed(new Principal(userAfter), request);
                if (request.Action == AccessAction.ManageCases)
                {
                    // It asks whether a scope holds any camera: deleting one may close it, never open it.
                    Assert.True(!after || before, Describe(user, request));
                }
                else
                {
                    Assert.Equal(before, after);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Adding_a_camera_gives_only_the_editor_who_added_it_new_access(int seed)
    {
        const string Added = "new";
        var random = new Random(seed);
        foreach (User user in Users(seed))
        {
            string addedBy = random.Next(2) == 0 ? user.Id : "someone-else";

            User after = ScopeRules.CameraAdded(user, Added, addedBy);

            foreach ((AccessAction Action, string? Camera) request in Requests())
            {
                Assert.Equal(Allowed(new Principal(user), request), Allowed(new Principal(after), request));
            }

            bool editedBefore = Allowed(new Principal(user), (AccessAction.EditCamera, Added));
            bool editsAfter = Allowed(new Principal(after), (AccessAction.EditCamera, Added));
            bool addedIt = user.Role == Role.Editor && addedBy == user.Id;
            Assert.Equal(editedBefore || addedIt, editsAfter);
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_token_does_only_what_its_own_rights_allow_whoever_owns_it(int seed)
    {
        var random = new Random(seed);
        int allowedByToken = 0;
        foreach (User user in Users(seed))
        {
            ApiToken token = Token(random, user);

            // An admin's token with these rights and every camera: the most the rights can ever do.
            var rightsAlone = new Principal(User.Admin("r"), new ApiToken("t", "r", token.Rights));
            foreach ((AccessAction Action, string? Camera) request in Requests())
            {
                if (!Allowed(new Principal(user, token), request))
                {
                    continue;
                }

                allowedByToken++;
                Assert.True(Allowed(rightsAlone, request), $"token {token.Rights}, owner {Describe(user, request)}");
                Assert.DoesNotContain(request.Action, EditActions);
                Assert.True(TokenRightRules.IsClosed(token.Rights), $"token {token.Rights}, owner {Describe(user, request)}");
            }
        }

        Assert.True(allowedByToken > 0);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_token_presented_with_a_user_who_does_not_own_it_is_always_denied(int seed)
    {
        var random = new Random(seed);
        foreach (User user in Users(seed))
        {
            ApiToken foreign = Token(random, user) with { OwnerId = random.Next(3) == 0 ? null! : "someone-else" };

            foreach ((AccessAction Action, string? Camera) request in Requests())
            {
                Assert.Equal(
                    new AccessDecision(false, AccessReason.TokenOwnerMismatch),
                    AccessControl.Decide(new Principal(user, foreign), request.Action, request.Camera));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void A_camera_added_under_an_id_still_in_the_lists_is_treated_like_any_new_camera(int seed)
    {
        var random = new Random(seed);
        foreach (User user in Users(seed))
        {
            ApiToken token = Token(random, user);
            string id = Cameras[random.Next(Cameras.Length)];
            string addedBy = random.Next(2) == 0 ? user.Id : "someone-else";

            User after = ScopeRules.CameraAdded(user, id, addedBy);
            ApiToken tokenAfter = ScopeRules.CameraAdded(token, id);

            // Only the shape of a scope, the role and having added the camera decide; the old lists do not.
            bool addedIt = user.Role == Role.Editor && addedBy == user.Id;
            bool edits = user.Role == Role.Admin
                || (user.Role == Role.Editor && (addedIt || user.EditScope.Kind == ScopeKind.AllExcept));
            bool views = edits || (user.Role != Role.Admin && user.ViewScope.Kind == ScopeKind.AllExcept);
            Assert.Equal(edits, Allowed(new Principal(after), (AccessAction.EditCamera, id)));
            Assert.Equal(views, Allowed(new Principal(after), (AccessAction.ViewLive, id)));

            if (tokenAfter.Scope?.Kind == ScopeKind.NoneExcept)
            {
                Assert.All(
                    AllActions.Where(AccessControl.ConcernsCamera),
                    action => Assert.False(Allowed(new Principal(after, tokenAfter), (action, id))));
            }

            foreach ((AccessAction Action, string? Camera) request in Requests().Where(request => request.Camera != id))
            {
                Assert.Equal(Allowed(new Principal(user, token), request), Allowed(new Principal(after, tokenAfter), request));

                bool before = Allowed(new Principal(user), request);
                bool afterAllowed = Allowed(new Principal(after), request);
                if (request.Action == AccessAction.ManageCases)
                {
                    // Dropping a listed id may close ManageCases, never open it. The editor who added
                    // the camera is granted it, which may open ManageCases, so nothing is asserted for them.
                    if (!addedIt)
                    {
                        Assert.True(!afterAllowed || before, Describe(user, request));
                    }
                }
                else
                {
                    Assert.Equal(before, afterAllowed);
                }
            }
        }
    }

    private static bool Allowed(Principal who, (AccessAction Action, string? Camera) request) =>
        AccessControl.Decide(who, request.Action, request.Camera).Allowed;

    private static string Describe(User user, (AccessAction Action, string? Camera) request) =>
        $"{user.Role} view {user.ViewScope} edit {user.EditScope}: {request.Action} on {request.Camera ?? "no camera"}";

    /// <summary>Every well-formed request: camera actions on each camera, the rest without one.</summary>
    private static IEnumerable<(AccessAction Action, string? Camera)> Requests()
    {
        foreach (AccessAction action in AllActions)
        {
            if (!AccessControl.ConcernsCamera(action))
            {
                yield return (action, null);
                continue;
            }

            foreach (string camera in Cameras)
            {
                yield return (action, camera);
            }
        }
    }

    private static List<User> Users(int seed)
    {
        var random = new Random(seed);
        var users = new List<User>();
        for (int i = 0; i < UsersPerSeed; i++)
        {
            users.Add(new User($"user-{i}", (Role)random.Next(3), Scope(random), Scope(random)));
        }

        return users;
    }

    private static ApiToken Token(Random random, User owner) => new(
        "token",
        owner.Id,
        (TokenRights)random.Next((int)TokenRightRules.All + 1),
        random.Next(3) == 0 ? null : Scope(random));

    private static CameraScope Scope(Random random)
    {
        IEnumerable<string> listed = Cameras.Where(_ => random.Next(2) == 0).ToList();
        return random.Next(2) == 0 ? CameraScope.AllExcept(listed) : CameraScope.NoneExcept(listed);
    }
}
