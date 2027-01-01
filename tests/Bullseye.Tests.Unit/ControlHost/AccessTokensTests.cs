using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The store of access tokens: a key is shown once and kept as a hash, a token ends when it is revoked or expires, and its rights and
/// cameras never grow by themselves.
/// </summary>
public sealed class AccessTokensTests : IDisposable
{
    private const TokenRights BothOfTheMode = TokenRights.SeeMode | TokenRights.SwitchMode;
    private const string Password = "a-long-enough-password";

    private static readonly DateTimeOffset Start = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;
    private readonly CameraStore _cameras;
    private readonly AccessTokens _tokens;
    private UserRecord? _ann;

    public AccessTokensTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, 1_000);
        _cameras = new CameraStore(_database, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), _time);
        _tokens = new AccessTokens(_database, _time);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private (AccessToken Token, string Key) Make(
        string name = "Door keypad", TokenRights rights = BothOfTheMode, IReadOnlyList<string>? cameras = null, DateTimeOffset? expires = null, string? by = null, string byName = "Ann") =>
        _tokens.Create(name, rights, cameras, expires, by ?? Ann.Id, byName, out TokenNotMade? why) ?? throw new InvalidOperationException($"No token: {why}.");

    /// <summary>The admin whose tokens they are where it does not matter, made when first asked for: some tests count the admins.</summary>
    private UserRecord Ann => _ann ??= Admin("Ann");

    private UserRecord Admin(string name) =>
        _accounts.CreateUser(new NewUser(name, null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));

    private string? Scalar(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }

    private void Run(string sql)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private void AddCamera(string id) => _cameras.Add(
        new CameraRecord(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, "main", "sub", Start),
        new CameraSecret("viewer", "sim-password", new Uri("rtsp://192.0.2.10:554/main"), new Uri("rtsp://192.0.2.10:554/sub")));

    private static bool Reaches(AccessToken token, string cameraId) =>
        AccessControl.Decide(new Principal(User.Admin(token.CreatedBy), token.ToApiToken()), AccessAction.ViewEvents, cameraId).Allowed;

    [Fact]
    public void A_key_is_shown_once_and_only_its_hash_is_kept()
    {
        AddCamera("gate");
        AddCamera("yard");
        (AccessToken made, string key) = Make(rights: TokenRights.Read | TokenRights.Images, cameras: ["yard", "gate", "yard"], expires: Start.AddDays(30));

        Assert.Equal(TokenKey.Length, key.Length);
        AccessToken listed = Assert.Single(_tokens.List());
        Assert.Equal((made.Id, "Door keypad", TokenRights.Read | TokenRights.Images), (listed.Id, listed.Name, listed.Rights));
        Assert.Equal(["gate", "yard"], listed.Cameras!);
        Assert.Equal(["gate", "yard"], made.Cameras!);
        Assert.Equal((Ann.Id, "Ann"), (listed.CreatedBy, listed.CreatedByName));
        Assert.Equal((Start, Start.AddDays(30), null), (listed.Created, listed.Expires, listed.LastUsed));

        string row = Scalar("SELECT id || name || hash || rights || cameras || created_by || created_by_name || created || expires FROM access_tokens;")!;
        Assert.Contains(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))), row, StringComparison.Ordinal);
        Assert.DoesNotContain(key, row, StringComparison.Ordinal);
        Assert.DoesNotContain(key, made.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_right_key_is_let_in()
    {
        (AccessToken made, string key) = Make();
        Make("Second");

        Assert.Equal(made.Id, _tokens.Verify(key)?.Id);
        Assert.Null(_tokens.Verify(null));
        Assert.Null(_tokens.Verify(string.Empty));
        Assert.Null(_tokens.Verify(TokenKey.New()));
        Assert.Null(_tokens.Verify(key.ToUpperInvariant()));
        Assert.Null(_tokens.Verify(Scalar("SELECT hash FROM access_tokens WHERE name = 'Door keypad';")));
    }

    [Fact]
    public void A_key_of_the_old_form_works_as_before()
    {
        const string Old = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_aBcDe";
        Run($"""
            INSERT INTO access_tokens (id, name, hash, rights, created_by, created_by_name, created)
            VALUES ('t-old', 'Door keypad', '{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Old)))}', 24, 'u1', 'Ann', '2026-11-24T08:00:00.0000000+00:00');
            """);

        AccessToken found = _tokens.Verify(Old)!;

        Assert.Equal(("t-old", BothOfTheMode), (found.Id, found.Rights));
        Assert.Null(found.Cameras);
        Assert.Null(found.Expires);
        Assert.Null(_tokens.Verify(Old[..^1] + "f"));
    }

    [Fact]
    public void A_name_is_taken_whatever_its_case_until_its_token_is_revoked()
    {
        (AccessToken made, _) = Make(expires: Start.AddDays(1));
        Assert.Null(_tokens.Create("DOOR keypad", BothOfTheMode, null, null, Ann.Id, "Ann", out _));

        // An expired token may be extended, so it still holds its name.
        _time.Advance(TimeSpan.FromDays(2));
        Assert.Null(_tokens.Create("door keypad", BothOfTheMode, null, null, Ann.Id, "Ann", out _));

        _tokens.Revoke(made.Id);
        Assert.NotNull(_tokens.Create("door keypad", BothOfTheMode, null, null, Ann.Id, "Ann", out _));
    }

    public enum Lost
    {
        AdminRights,
        Account,
        Access,
    }

    [Theory]
    [InlineData(Lost.AdminRights)]
    [InlineData(Lost.Account)]
    [InlineData(Lost.Access)]
    public void An_admin_who_is_one_no_more_when_the_token_is_written_makes_none(Lost lost)
    {
        _accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = Admin("Ada");
        Make("Door keypad");
        switch (lost)
        {
            case Lost.AdminRights:
                _accounts.UpdateUser(ada.Id, new UserChange(Role: Role.Viewer));
                break;
            case Lost.Account:
                _accounts.DeleteUser(ada.Id);
                break;
            default:
                _accounts.UpdateUser(ada.Id, new UserChange(Disabled: true));
                break;
        }

        Assert.Null(_tokens.Create("Gantry tablet", BothOfTheMode, null, null, ada.Id, "Ada", out TokenNotMade? why));
        Assert.Equal(TokenNotMade.MakerIsNoAdmin, why);

        // Said before the name is looked at: they are not told which names there are.
        Assert.Null(_tokens.Create("Door keypad", BothOfTheMode, null, null, ada.Id, "Ada", out why));
        Assert.Equal(TokenNotMade.MakerIsNoAdmin, why);
        Assert.Equal("1", Scalar("SELECT COUNT(*) FROM access_tokens;"));
    }

    [Fact]
    public void A_taken_name_is_told_apart_from_a_maker_who_is_no_admin()
    {
        Make();

        Assert.Null(_tokens.Create("Door keypad", BothOfTheMode, null, null, Ann.Id, "Ann", out TokenNotMade? why));
        Assert.Equal(TokenNotMade.NameTaken, why);
        Assert.NotNull(_tokens.Create("Second", BothOfTheMode, null, null, Ann.Id, "Ann", out why));
        Assert.Null(why);
    }

    [Fact]
    public void A_revoked_token_is_refused_at_once_and_its_row_is_kept()
    {
        (AccessToken made, string key) = Make();
        (_, string other) = Make("Second");

        Assert.Equal("Door keypad", _tokens.Revoke(made.Id)?.Name);

        Assert.Null(_tokens.Verify(key));
        Assert.False(_tokens.IsLive(made.Id));
        Assert.NotNull(_tokens.Verify(other));
        Assert.Equal(["Second"], _tokens.List().Select(token => token.Name));
        Assert.Equal("1", Scalar("SELECT COUNT(*) FROM access_tokens WHERE name = 'Door keypad' AND revoked IS NOT NULL;"));

        // Nothing brings it back.
        Assert.Null(_tokens.Revoke(made.Id));
        Assert.Null(_tokens.Extend(made.Id, Start.AddDays(30)));
        Assert.Null(_tokens.Extend(made.Id, null));
        Assert.Null(_tokens.Verify(key));
        Assert.Null(_tokens.Revoke("no-such-token"));
        Assert.False(_tokens.IsLive("no-such-token"));
    }

    [Fact]
    public void An_expired_token_is_refused_from_that_second()
    {
        (AccessToken made, string key) = Make(expires: Start.AddDays(30).ToOffset(TimeSpan.FromHours(5)));

        _time.Advance(TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
        Assert.NotNull(_tokens.Verify(key));
        Assert.True(_tokens.IsLive(made.Id));

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(_tokens.Verify(key));
        Assert.False(_tokens.IsLive(made.Id));

        // It is still listed: it can be extended.
        Assert.Equal(Start.AddDays(30), Assert.Single(_tokens.List()).Expires);
    }

    [Fact]
    public void An_expiry_that_cannot_be_read_has_passed()
    {
        (AccessToken made, string key) = Make(expires: Start.AddDays(30));
        Run("UPDATE access_tokens SET expires = 'later';");

        Assert.Null(_tokens.Verify(key));
        Assert.False(_tokens.IsLive(made.Id));
        Assert.Single(_tokens.List());
    }

    [Fact]
    public void Extending_an_expired_token_lets_it_in_again()
    {
        (AccessToken made, string key) = Make(expires: Start.AddDays(30));
        _time.Advance(TimeSpan.FromDays(40));
        Assert.Null(_tokens.Verify(key));

        Assert.Equal(Start.AddDays(70), _tokens.Extend(made.Id, Start.AddDays(70))?.Expires);
        Assert.NotNull(_tokens.Verify(key));

        Assert.Null(_tokens.Extend(made.Id, null)!.Expires);
        _time.Advance(TimeSpan.FromDays(4000));
        Assert.NotNull(_tokens.Verify(key));
        Assert.Null(_tokens.Extend("no-such-token", null));
    }

    [Fact]
    public void Extending_never_changes_rights_or_cameras()
    {
        AddCamera("gate");
        (AccessToken made, _) = Make("Events", TokenRights.Read, ["gate"], Start.AddDays(1));
        (AccessToken none, _) = Make("Nothing", TokenRights.Read, [], Start.AddDays(1));
        const string Rest = "SELECT group_concat(id || name || hash || rights || cameras || created_by || created_by_name || created) FROM (SELECT * FROM access_tokens ORDER BY id);";
        string before = Scalar(Rest)!;

        AccessToken extended = _tokens.Extend(made.Id, Start.AddDays(365))!;
        AccessToken extendedNone = _tokens.Extend(none.Id, null)!;

        Assert.Equal(before, Scalar(Rest));
        Assert.Equal(TokenRights.Read, extended.Rights);
        Assert.Equal(["gate"], extended.Cameras!);
        Assert.NotNull(extendedNone.Cameras);
        Assert.Empty(extendedNone.Cameras);
    }

    [Fact]
    public void A_token_is_never_given_an_end_that_has_passed()
    {
        (AccessToken made, string key) = Make();

        Assert.Throws<ArgumentException>(() => Make("Late", expires: Start));
        Assert.Throws<ArgumentException>(() => _tokens.Extend(made.Id, Start.AddSeconds(-1)));
        Assert.NotNull(_tokens.Verify(key));
        Assert.Single(_tokens.List());
    }

    [Theory]
    [InlineData(TokenRights.None)]
    [InlineData(TokenRights.Images)]
    [InlineData(TokenRights.SwitchMode)]
    [InlineData((TokenRights)33)]
    public void A_set_of_rights_that_is_empty_or_not_closed_makes_no_token(TokenRights rights)
    {
        Assert.Throws<ArgumentException>(() => Make(rights: rights));
        Assert.Empty(_tokens.List());
    }

    [Theory]
    [InlineData("Gate")]
    [InlineData(" gate")]
    [InlineData("")]
    [InlineData(null)]
    public void A_camera_id_that_is_not_canonical_makes_no_token(string? cameraId)
    {
        Assert.Throws<ArgumentException>(() => Make(cameras: ["yard", cameraId!]));
        Assert.Empty(_tokens.List());
    }

    [Fact]
    public void An_empty_list_of_cameras_is_no_camera_and_never_all_of_them()
    {
        (AccessToken none, string noneKey) = Make("None", TokenRights.Read, []);
        (_, string allKey) = Make("All", TokenRights.Read);

        Assert.False(Reaches(none, "gate"));
        Assert.False(Reaches(_tokens.Verify(noneKey)!, "gate"));
        Assert.Equal("[]", Scalar("SELECT cameras FROM access_tokens WHERE name = 'None';"));
        Assert.True(Reaches(_tokens.Verify(allKey)!, "gate"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("gate")]
    [InlineData("{}")]
    [InlineData("[\"gate\", null]")]
    [InlineData("[\"gate\", 5]")]
    [InlineData("[\"gate\", \"Yard\"]")]
    public void A_list_of_cameras_that_cannot_be_read_reaches_no_camera(string stored)
    {
        AddCamera("gate");
        (_, string key) = Make(rights: TokenRights.Read, cameras: ["gate"]);
        Run($"UPDATE access_tokens SET cameras = '{stored}';");

        AccessToken found = _tokens.Verify(key)!;

        Assert.NotNull(found.Cameras);
        Assert.Empty(found.Cameras);
        Assert.False(Reaches(found, "gate"));

        // A camera that comes or goes does not mend it either.
        AddCamera("yard");
        Assert.False(Reaches(_tokens.Verify(key)!, "gate"));
        Assert.False(Reaches(_tokens.Verify(key)!, "yard"));
    }

    [Fact]
    public void Last_use_is_written_at_most_once_a_minute()
    {
        (_, string key) = Make();
        CountStamps();

        Assert.Equal(Start, Used(key)?.LastUsed);
        _time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(Start, Used(key)?.LastUsed);
        Assert.Equal("1", Stamps());

        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(Start.AddMinutes(1), Used(key)?.LastUsed);
        Assert.Equal(Start.AddMinutes(1), Assert.Single(_tokens.List()).LastUsed);
        Assert.Equal("2", Stamps());

        // A clock set back does not stop the stamps until it has caught up.
        _time.StepWallClock(TimeSpan.FromDays(-1));
        Assert.Equal(Start.AddDays(-1).AddMinutes(1), Used(key)?.LastUsed);
        Assert.Equal("3", Stamps());
    }

    [Fact]
    public async Task Requests_at_the_same_moment_write_the_last_use_once()
    {
        (_, string key) = Make();
        CountStamps();
        using var together = new Barrier(8);

        AccessToken?[] found = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait();
                return Used(key);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.All(found, token => Assert.Equal(Start, token?.LastUsed));
        Assert.Equal("1", Stamps());
    }

    [Fact]
    public void Checking_a_key_is_not_a_use_of_its_token()
    {
        (_, string key) = Make();
        CountStamps();

        Assert.Null(_tokens.Verify(key)!.LastUsed);

        Assert.Equal("0", Stamps());
        Assert.Null(Assert.Single(_tokens.List()).LastUsed);
    }

    [Fact]
    public void A_token_that_ended_between_its_check_and_its_use_is_refused()
    {
        (AccessToken made, string key) = Make();
        (_, string expiring) = Make("Second", expires: Start.AddMinutes(1));
        AccessToken revoked = _tokens.Verify(key)!;
        AccessToken expired = _tokens.Verify(expiring)!;
        CountStamps();

        _tokens.Revoke(made.Id);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(_tokens.Use(revoked));
        Assert.Null(_tokens.Use(expired));
        Assert.Equal("0", Stamps());
    }

    [Fact]
    public void A_token_used_a_moment_ago_is_refused_once_it_is_revoked()
    {
        (AccessToken made, string key) = Make();
        CountStamps();
        Assert.NotNull(Used(key));
        AccessToken checkedJustNow = _tokens.Verify(key)!;

        _tokens.Revoke(made.Id);

        Assert.Null(_tokens.Use(checkedJustNow));
        Assert.Equal("1", Stamps());
    }

    /// <summary>The key's token once it is let in and used; null when it is not.</summary>
    private AccessToken? Used(string key) => _tokens.Verify(key) is { } token ? _tokens.Use(token) : null;

    /// <summary>Counts each write of a last use, whatever its value.</summary>
    private void CountStamps() => Run("""
        CREATE TABLE stamps (at TEXT);
        CREATE TRIGGER stamped AFTER UPDATE OF last_used ON access_tokens BEGIN INSERT INTO stamps VALUES (new.last_used); END;
        """);

    private string? Stamps() => Scalar("SELECT COUNT(*) FROM stamps;");

    [Fact]
    public void A_deleted_cameras_id_leaves_every_token()
    {
        AddCamera("gate");
        AddCamera("yard");
        (_, string both) = Make("Both", TokenRights.Read, ["gate", "yard"]);
        (_, string one) = Make("One", TokenRights.Read, ["gate"]);
        (AccessToken expired, string expiredKey) = Make("Expired", TokenRights.Read, ["gate"], Start.AddDays(1));
        (_, string all) = Make("All", TokenRights.Read);
        _time.Advance(TimeSpan.FromDays(2));

        // It goes as the camera does, though its footage and its id are kept for a while.
        _cameras.Delete("gate");
        Assert.Equal(["yard"], _tokens.Verify(both)!.Cameras!);
        Assert.Empty(_tokens.Verify(one)!.Cameras!);
        Assert.Null(_tokens.Verify(all)!.Cameras);
        Assert.True(_cameras.ReleaseRetiredId("gate"));

        // A new camera takes the id: only a token for all cameras reaches it, and an expired one that is extended does not either.
        AddCamera("gate");
        _tokens.Extend(expired.Id, null);
        Assert.False(Reaches(_tokens.Verify(both)!, "gate"));
        Assert.True(Reaches(_tokens.Verify(both)!, "yard"));
        Assert.False(Reaches(_tokens.Verify(one)!, "gate"));
        Assert.False(Reaches(_tokens.Verify(one)!, "yard"));
        Assert.False(Reaches(_tokens.Verify(expiredKey)!, "gate"));
        Assert.True(Reaches(_tokens.Verify(all)!, "gate"));
    }

    [Fact]
    public void An_id_a_token_kept_by_mistake_does_not_reach_the_camera_that_takes_it()
    {
        AddCamera("yard");
        (_, string key) = Make(rights: TokenRights.Read, cameras: ["yard"]);
        Run("UPDATE access_tokens SET cameras = '[\"gate\",\"yard\"]';");

        AddCamera("gate");

        Assert.Equal(["yard"], _tokens.Verify(key)!.Cameras!);
    }

    [Fact]
    public void Tokens_go_with_the_admin_who_made_them()
    {
        UserRecord root = _accounts.CreateFirstAdmin("Root", Password)!;
        UserRecord ada = _accounts.CreateUser(new NewUser("Ada", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
        UserRecord ben = _accounts.CreateUser(new NewUser("Ben", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
        (_, string roots) = Make("Root's", by: root.Id);
        (_, string adas) = Make("Ada's", by: ada.Id);
        (AccessToken expired, string expiredKey) = Make("Ada's expired", expires: Start.AddDays(1), by: ada.Id);
        (_, string bens) = Make("Ben's", by: ben.Id);
        _time.Advance(TimeSpan.FromDays(2));
        int told = 0;
        _accounts.TokensRevoked += () => told++;

        Assert.True(_accounts.DeleteUser(ada.Id, out IReadOnlyList<AccessToken> deleted));
        _accounts.UpdateUser(ben.Id, new UserChange(Role: Role.Viewer), out IReadOnlyList<AccessToken> demoted);

        Assert.Equal(["Ada's", "Ada's expired"], deleted.Select(token => token.Name).Order());
        Assert.Equal(["Ben's"], demoted.Select(token => token.Name));
        Assert.Equal(2, told);
        Assert.Null(_tokens.Verify(adas));
        Assert.Null(_tokens.Extend(expired.Id, null));
        Assert.Null(_tokens.Verify(expiredKey));
        Assert.Null(_tokens.Verify(bens));
        Assert.NotNull(_tokens.Verify(roots));
        Assert.Equal("3", Scalar("SELECT COUNT(*) FROM access_tokens WHERE revoked IS NOT NULL;"));
    }

    [Fact]
    public void A_listener_that_fails_on_the_end_of_tokens_does_not_keep_the_deletion_from_the_others()
    {
        _accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = Admin("Ada");
        Make(by: ada.Id);
        var deleted = new List<string>();
        _accounts.UserDeleted += deleted.Add;
        _accounts.TokensRevoked += () => throw new InvalidOperationException("A stream would not close.");

        Assert.Throws<InvalidOperationException>(() => _accounts.DeleteUser(ada.Id));

        Assert.Equal([ada.Id], deleted);
    }

    [Fact]
    public void A_listener_that_fails_on_the_deletion_does_not_keep_the_end_of_the_tokens_from_being_told()
    {
        _accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = Admin("Ada");
        Make(by: ada.Id);
        int told = 0;
        _accounts.UserDeleted += _ => throw new InvalidOperationException("The logs would not open.");
        _accounts.TokensRevoked += () => told++;

        Assert.Throws<InvalidOperationException>(() => _accounts.DeleteUser(ada.Id));

        Assert.Equal(1, told);
    }

    [Fact]
    public void A_refused_delete_revokes_nothing()
    {
        UserRecord root = _accounts.CreateFirstAdmin("Root", Password)!;
        (_, string key) = Make(by: root.Id);
        int told = 0;
        _accounts.TokensRevoked += () => told++;

        Assert.Throws<LastAdminException>(() => _accounts.DeleteUser(root.Id));
        Assert.Throws<LastAdminException>(() => _accounts.UpdateUser(root.Id, new UserChange(Role: Role.Viewer)));

        Assert.NotNull(_tokens.Verify(key));
        Assert.Equal(0, told);
    }

    [Fact]
    public void Disabling_an_admin_keeps_their_tokens()
    {
        // Disabling can be undone and revoking cannot.
        _accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = _accounts.CreateUser(new NewUser("Ada", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
        (AccessToken made, _) = Make(by: ada.Id);
        int told = 0;
        _accounts.TokensRevoked += () => told++;

        _accounts.UpdateUser(ada.Id, new UserChange(Disabled: true), out IReadOnlyList<AccessToken> revoked);
        _accounts.UpdateUser(ada.Id, new UserChange(Disabled: false, Name: "Ada L"));

        Assert.Empty(revoked);
        Assert.Equal(0, told);
        Assert.True(_tokens.IsLive(made.Id));
        Assert.Equal("0", Scalar("SELECT COUNT(*) FROM access_tokens WHERE revoked IS NOT NULL;"));
    }

    [Fact]
    public void Ended_is_raised_when_a_token_is_revoked_and_not_when_it_is_extended()
    {
        (AccessToken made, _) = Make();
        var liveThen = new List<bool>();

        // A look through another connection sees what is committed only.
        _tokens.Ended += () => liveThen.Add(_tokens.IsLive(made.Id));

        _tokens.Extend(made.Id, Start.AddDays(1));
        Assert.Empty(liveThen);
        _tokens.Revoke(made.Id);
        Assert.Equal([false], liveThen);
        _tokens.Revoke(made.Id);
        Assert.Single(liveThen);
    }

    [Fact]
    public async Task Ended_is_raised_when_an_admins_tokens_go_with_them()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        AccessTokens tokens = host.Services.GetRequiredService<AccessTokens>();
        accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = accounts.CreateUser(new NewUser("Ada", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
        UserRecord ben = accounts.CreateUser(new NewUser("Ben", null, Role.Admin, Permissions.All, CameraScope.All, CameraScope.All, Password));
        AccessToken adas = tokens.Create("Ada's", BothOfTheMode, null, null, ada.Id, "Ada", out _)!.Value.Token;
        AccessToken bens = tokens.Create("Ben's", BothOfTheMode, null, null, ben.Id, "Ben", out _)!.Value.Token;
        var live = new List<(bool Adas, bool Bens)>();
        tokens.Ended += () => live.Add((tokens.IsLive(adas.Id), tokens.IsLive(bens.Id)));

        accounts.DeleteUser(ada.Id);
        accounts.UpdateUser(ben.Id, new UserChange(Role: Role.Viewer));

        Assert.Equal([(false, true), (false, false)], live);
    }

    private TokenReplacement Replace(
        AccessToken old, bool stopNow = false, string? name = null, TokenRights rights = BothOfTheMode, IReadOnlyList<string>? cameras = null, DateTimeOffset? expires = null) =>
        _tokens.Replace(old.Id, name ?? old.Name, rights, cameras, expires, stopNow, Ann.Id, "Ann", out TokenNotMade? why) ?? throw new InvalidOperationException($"No token: {why}.");

    private AccessToken Listed(string id) => Assert.Single(_tokens.List(), token => token.Id == id);

    [Fact]
    public void The_old_token_works_for_24_hours_beside_the_new_one()
    {
        AddCamera("gate");
        (AccessToken old, string oldKey) = Make();
        int ended = 0;
        _tokens.Ended += () => ended++;

        TokenReplacement made = Replace(old, rights: TokenRights.Read, cameras: ["gate"], expires: Start.AddDays(30));

        Assert.NotEqual((old.Id, oldKey), (made.Token.Id, made.Key));
        Assert.Equal((TokenRights.Read, Start.AddDays(30)), (made.Token.Rights, made.Token.Expires));
        Assert.Equal(["gate"], made.Token.Cameras!);
        Assert.Equal(old.Id, made.Old.Id);
        Assert.Equal((BothOfTheMode, Start.AddHours(24), made.Token.Id), (Listed(old.Id).Rights, Listed(old.Id).Expires, Listed(old.Id).ReplacedBy));
        Assert.Null(Listed(made.Token.Id).ReplacedBy);

        _time.Advance(TimeSpan.FromHours(24) - TimeSpan.FromTicks(1));
        Assert.NotNull(_tokens.Verify(oldKey));
        Assert.NotNull(_tokens.Verify(made.Key));
        _time.Advance(TimeSpan.FromTicks(1));
        Assert.Null(_tokens.Verify(oldKey));
        Assert.NotNull(_tokens.Verify(made.Key));

        // Nothing was revoked, so nothing held open is to be looked at again.
        Assert.Equal(0, ended);
    }

    [Fact]
    public void Stopping_now_refuses_the_old_token_at_once()
    {
        (AccessToken old, string oldKey) = Make();
        var liveThen = new List<bool>();
        _tokens.Ended += () => liveThen.Add(_tokens.IsLive(old.Id));

        TokenReplacement made = Replace(old, stopNow: true);

        Assert.Null(_tokens.Verify(oldKey));
        Assert.NotNull(_tokens.Verify(made.Key));
        Assert.Equal(made.Token.Id, Assert.Single(_tokens.List()).Id);
        Assert.Equal([false], liveThen);
        Assert.Equal("Door keypad|" + made.Token.Id, Scalar($"SELECT name || '|' || replaced_by FROM access_tokens WHERE id = '{old.Id}' AND revoked IS NOT NULL;"));
    }

    [Fact]
    public void Replacing_never_gives_the_old_token_more_time()
    {
        (AccessToken ending, string endingKey) = Make("Ending", expires: Start.AddHours(3));
        (AccessToken expired, string expiredKey) = Make("Expired", expires: Start.AddHours(1));
        _time.Advance(TimeSpan.FromHours(2));

        Replace(ending);
        Replace(expired);

        Assert.Equal(Start.AddHours(3), Listed(ending.Id).Expires);
        Assert.Equal(Start.AddHours(1), Listed(expired.Id).Expires);
        Assert.NotNull(_tokens.Verify(endingKey));
        Assert.Null(_tokens.Verify(expiredKey));
    }

    [Theory]
    [InlineData("INSERT")]
    [InlineData("UPDATE")]
    public void A_replacement_that_fails_leaves_the_old_token_as_it_was(string broken)
    {
        (AccessToken old, string oldKey) = Make(expires: Start.AddDays(30));
        Make("Gantry tablet");
        int ended = 0;
        _tokens.Ended += () => ended++;

        Assert.Null(_tokens.Replace(old.Id, "gantry TABLET", BothOfTheMode, null, null, true, Ann.Id, "Ann", out TokenNotMade? why));
        Assert.Equal(TokenNotMade.NameTaken, why);
        Assert.Throws<ArgumentException>(() => _tokens.Replace(old.Id, old.Name, TokenRights.Images, null, null, true, Ann.Id, "Ann", out _));
        Assert.Throws<ArgumentException>(() => _tokens.Replace(old.Id, old.Name, BothOfTheMode, null, Start, true, Ann.Id, "Ann", out _));

        // The disk gives out at either of the two writes: the other is undone with it.
        Run($"CREATE TRIGGER broken BEFORE {broken} ON access_tokens BEGIN SELECT RAISE(ABORT, 'broken'); END;");
        Assert.Throws<SqliteException>(() => Replace(old));
        Assert.Throws<SqliteException>(() => Replace(old, stopNow: true));

        Assert.Equal(("Door keypad", Start.AddDays(30), null), (Listed(old.Id).Name, Listed(old.Id).Expires, Listed(old.Id).ReplacedBy));
        Assert.NotNull(_tokens.Verify(oldKey));
        Assert.Equal(2, _tokens.List().Count);
        Assert.Equal(0, ended);
    }

    [Fact]
    public void The_new_token_takes_the_name_and_the_old_one_is_marked_old()
    {
        (AccessToken first, _) = Make();

        TokenReplacement second = Replace(first);
        Assert.Equal(("Door keypad", "Door keypad (old)"), (second.Token.Name, Listed(first.Id).Name));
        Assert.Equal("Door keypad", second.Old.Name);

        // Again within the day: the first one still has its mark.
        TokenReplacement third = Replace(second.Token);
        Assert.Equal(("Door keypad", "Door keypad (old 2)", "Door keypad (old)"), (third.Token.Name, Listed(second.Token.Id).Name, Listed(first.Id).Name));

        // One marked already is not marked twice, and gives way to a new token that takes its name.
        TokenReplacement fourth = Replace(Listed(first.Id));
        Assert.Equal(("Door keypad (old)", "Door keypad (old 3)"), (fourth.Token.Name, Listed(first.Id).Name));
    }

    [Fact]
    public void The_mark_of_an_old_token_is_never_cut()
    {
        (AccessToken longest, _) = Make(new string('a', AccessTokens.MaxNameLength));
        (AccessToken spaced, _) = Make(new string('b', 53) + " " + new string('c', 6));
        (AccessToken pair, _) = Make(new string('d', 53) + "\U0001F511" + "eeeee");

        Replace(longest);
        Replace(spaced);
        Replace(pair);

        Assert.Equal(new string('a', 54) + " (old)", Listed(longest.Id).Name);
        Assert.Equal(new string('b', 53) + " (old)", Listed(spaced.Id).Name);
        Assert.Equal(new string('d', 53) + " (old)", Listed(pair.Id).Name);
    }

    [Fact]
    public void An_expired_token_can_be_replaced_and_a_revoked_or_unknown_one_cannot()
    {
        (AccessToken expired, _) = Make("Expired", expires: Start.AddHours(1));
        (AccessToken revoked, _) = Make("Revoked");
        _tokens.Revoke(revoked.Id);
        _time.Advance(TimeSpan.FromHours(2));

        Assert.NotNull(Replace(expired).Key);
        foreach (string id in new[] { revoked.Id, "no-such-token" })
        {
            Assert.Null(_tokens.Replace(id, "New", BothOfTheMode, null, null, true, Ann.Id, "Ann", out TokenNotMade? why));
            Assert.Equal(TokenNotMade.NothingToReplace, why);
        }

        Assert.DoesNotContain(_tokens.List(), token => token.Name == "New");
    }

    [Fact]
    public void The_new_token_is_the_one_who_replaces_its_and_they_have_to_be_an_administrator()
    {
        UserRecord ada = Admin("Ada");
        UserRecord ben = Admin("Ben");
        (AccessToken old, string oldKey) = Make(by: ada.Id, byName: "Ada");

        Assert.NotNull(_tokens.Replace(old.Id, old.Name, BothOfTheMode, null, null, false, ben.Id, "Ben", out _));
        AccessToken made = Assert.Single(_tokens.List(), token => token.Name == old.Name);
        Assert.Equal((ben.Id, "Ben"), (made.CreatedBy, made.CreatedByName));
        Assert.Equal((ada.Id, "Ada"), (Listed(old.Id).CreatedBy, Listed(old.Id).CreatedByName));

        _accounts.UpdateUser(ada.Id, new UserChange(Disabled: true));
        Assert.Null(_tokens.Replace(old.Id, "Mine", BothOfTheMode, null, null, true, ada.Id, "Ada", out TokenNotMade? why));
        Assert.Equal(TokenNotMade.MakerIsNoAdmin, why);
        Assert.NotNull(_tokens.Verify(oldKey));
    }

    [Fact]
    public void A_moved_end_is_told_once_it_is_written()
    {
        (AccessToken made, _) = Make();
        var ends = new List<DateTimeOffset?>();
        _tokens.EndMoved += () => ends.Add(Listed(made.Id).Expires);

        _tokens.Extend(made.Id, Start.AddDays(5));
        Assert.Null(_tokens.Extend("no-such-token", Start.AddDays(5)));
        Replace(made);

        Assert.Equal([Start.AddDays(5), Start.AddHours(24)], ends);
    }

    [Fact]
    public void A_listener_that_fails_never_costs_the_answer_nor_the_other_listeners()
    {
        // The change is written by then, and a key that is not answered now is known to no one ever.
        const string Secret = "what the listener was busy with";
        var logs = new CapturedLogs();
        var tokens = new AccessTokens(_database, _time, logs.CreateLogger("test"));
        int ended = 0;
        int moved = 0;
        tokens.Ended += () => throw new InvalidOperationException(Secret);
        tokens.Ended += () => ended++;
        tokens.EndMoved += () => throw new InvalidOperationException(Secret);
        tokens.EndMoved += () => moved++;
        AccessToken first = tokens.Create("Door keypad", BothOfTheMode, null, null, Ann.Id, "Ann", out _)!.Value.Token;

        TokenReplacement second = tokens.Replace(first.Id, first.Name, BothOfTheMode, null, null, stopNow: true, Ann.Id, "Ann", out _)!;
        Assert.NotNull(tokens.Verify(second.Key));
        Assert.Equal((1, 0), (ended, moved));
        TokenReplacement third = tokens.Replace(second.Token.Id, first.Name, BothOfTheMode, null, null, stopNow: false, Ann.Id, "Ann", out _)!;
        Assert.NotNull(tokens.Verify(third.Key));
        Assert.Equal(Start.AddDays(5), tokens.Extend(third.Token.Id, Start.AddDays(5))!.Expires);
        Assert.Equal((1, 2), (ended, moved));
        Assert.NotNull(tokens.Revoke(third.Token.Id));
        Assert.Equal((2, 2), (ended, moved));

        Assert.Equal(4, logs.Lines.Count(line => line.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal)));
        Assert.DoesNotContain(Secret, logs.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sessions")]
    [InlineData("user")]
    [InlineData("tokens")]
    public void Every_piece_of_news_of_a_deleted_user_is_told_whichever_listener_fails(string failing)
    {
        _accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = Admin("Ada");
        _accounts.OpenSession(ada.Id);
        Make(by: ada.Id);
        var told = new List<string>();
        void Hear(string news)
        {
            told.Add(news);
            if (news == failing)
            {
                throw new InvalidOperationException(news);
            }
        }

        _accounts.SessionsEnded += () => Hear("sessions");
        _accounts.UserDeleted += _ => Hear("user");
        _accounts.TokensRevoked += () => Hear("tokens");

        Assert.Equal(failing, Assert.Throws<InvalidOperationException>(() => _accounts.DeleteUser(ada.Id)).Message);

        Assert.Equal(["sessions", "user", "tokens"], told);
    }

    [Fact]
    public void The_end_of_a_demoted_admins_tokens_is_told_though_a_listener_of_their_sessions_fails()
    {
        _accounts.CreateFirstAdmin("Root", Password);
        UserRecord ada = Admin("Ada");
        _accounts.OpenSession(ada.Id);
        (AccessToken made, _) = Make(by: ada.Id);
        int told = 0;
        _accounts.SessionsEnded += () => throw new InvalidOperationException("A socket would not close.");
        _accounts.TokensRevoked += () => told++;

        Assert.Throws<InvalidOperationException>(() => _accounts.UpdateUser(ada.Id, new UserChange(Role: Role.Viewer)));

        Assert.False(_tokens.IsLive(made.Id));
        Assert.Equal(1, told);
    }

    [Fact]
    public void A_camera_that_is_gone_when_the_token_is_written_makes_no_token()
    {
        AddCamera("gate");
        AddCamera("yard");
        (AccessToken old, string oldKey) = Make();
        _cameras.Delete("yard");

        Assert.Null(_tokens.Create("Second", TokenRights.Read, ["gate", "yard"], null, Ann.Id, "Ann", out TokenNotMade? why));
        Assert.Equal(TokenNotMade.CameraUnknown, why);
        Assert.Null(_tokens.Replace(old.Id, old.Name, TokenRights.Read, ["gate", "yard"], null, true, Ann.Id, "Ann", out why));
        Assert.Equal(TokenNotMade.CameraUnknown, why);

        Assert.Equal(old.Id, Assert.Single(_tokens.List()).Id);
        Assert.Null(Listed(old.Id).ReplacedBy);
        Assert.NotNull(_tokens.Verify(oldKey));
        Assert.NotNull(_tokens.Create("Second", TokenRights.Read, ["gate"], null, Ann.Id, "Ann", out _));
    }

    [Fact]
    public void A_replaced_token_given_another_end_is_replaced_no_more()
    {
        (AccessToken old, string oldKey) = Make();
        Replace(old);

        AccessToken extended = _tokens.Extend(old.Id, Start.AddDays(30))!;

        Assert.Equal((Start.AddDays(30), null, "Door keypad (old)"), (extended.Expires, extended.ReplacedBy, extended.Name));
        Assert.Null(Listed(old.Id).ReplacedBy);
        _time.Advance(TimeSpan.FromDays(2));
        Assert.NotNull(_tokens.Verify(oldKey));
    }
}
