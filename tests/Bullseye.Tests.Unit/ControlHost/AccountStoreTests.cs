using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class AccountStoreTests : IDisposable
{
    /// <summary>The cost these tests hash at; the real one is pinned in <see cref="PasswordHasherTests"/>.</summary>
    private const int Cheap = 1_000;

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;

    public AccountStoreTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, Cheap);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private T? Scalar<T>(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        object? found = command.ExecuteScalar();
        return found is null or DBNull ? default : (T)found;
    }

    private long Sessions() => Scalar<long>("SELECT COUNT(*) FROM sessions;");

    [Fact]
    public void The_first_admin_is_made_once_and_a_second_attempt_makes_nobody()
    {
        Assert.False(_accounts.AnyUser());

        UserRecord? first = _accounts.CreateFirstAdmin("Admin", "sim-admin-1");
        UserRecord? second = _accounts.CreateFirstAdmin("intruder", "another-password");

        Assert.Equal(("Admin", Role.Admin), (first!.Name, first.Role));
        Assert.Null(second);
        Assert.True(_accounts.AnyUser());
        Assert.Null(_accounts.Verify("intruder", "another-password"));
    }

    [Fact]
    public async Task Two_browsers_that_race_to_make_the_first_admin_make_exactly_one()
    {
        using var together = new Barrier(8);
        UserRecord?[] made = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(30));
                return _accounts.CreateFirstAdmin($"admin{i}", "sim-admin-1");
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Single(made, user => user is not null);
        Assert.Equal(1, Scalar<long>("SELECT COUNT(*) FROM users;"));
    }

    [Theory]
    [InlineData("", "sim-admin-1", "username")]
    [InlineData("   ", "sim-admin-1", "username")]
    [InlineData("ad\nmin", "sim-admin-1", "username")]
    [InlineData("admin", "too-short", "password")]
    [InlineData("admin", "", "password")]
    public void A_name_or_password_outside_the_rules_makes_nobody(string name, string password, string field)
    {
        IReadOnlyList<AccountProblem> problems = AccountRules.Check(name, password);

        AccountProblem problem = Assert.Single(problems);
        Assert.Equal(field, problem.Path);
        ArgumentException refused = Assert.Throws<ArgumentException>(() => _accounts.CreateFirstAdmin(name, password));
        Assert.False(_accounts.AnyUser());
        if (password.Length > 0)
        {
            Assert.DoesNotContain(password, problem.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(password, refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_rules_state_their_limits_and_ask_for_no_kind_of_character()
    {
        Assert.Empty(AccountRules.Check("a", "aaaaaaaaaa"));
        Assert.Empty(AccountRules.Check(new string('n', AccountRules.MaxNameLength), new string('1', PasswordHasher.MaxPasswordLength)));
        Assert.Equal(["username"], AccountRules.Check(new string('n', AccountRules.MaxNameLength + 1), "aaaaaaaaaa").Select(problem => problem.Path));
        Assert.Equal(["password"], AccountRules.Check("a", new string('1', PasswordHasher.MaxPasswordLength + 1)).Select(problem => problem.Path));
        Assert.Equal(["username", "password"], AccountRules.Check(null, null).Select(problem => problem.Path));
        Assert.Equal(64, AccountRules.MaxNameLength);
    }

    [Fact]
    public void A_user_is_verified_by_name_in_any_case_and_the_right_password_only()
    {
        _accounts.CreateFirstAdmin("Admin", "sim-admin-1");

        Assert.NotNull(_accounts.Verify("admin", "sim-admin-1"));
        Assert.NotNull(_accounts.Verify("  ADMIN ", "sim-admin-1"));
        Assert.Null(_accounts.Verify("admin", "sim-admin-2"));
        Assert.Null(_accounts.Verify("admin", string.Empty));
        Assert.Null(_accounts.Verify("nobody", "sim-admin-1"));
        Assert.Null(_accounts.Verify(new string('n', 1_000_000), "sim-admin-1"));
        Assert.Null(_accounts.Verify("admin", new string('p', 1_000_000)));
    }

    [Fact]
    public void A_hash_stored_at_a_lower_cost_is_replaced_at_the_next_right_password_and_only_then()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);
        string old = Scalar<string>("SELECT password_hash FROM users;")!;
        Assert.StartsWith("pbkdf2-sha256$1000$", old, StringComparison.Ordinal);
        var raised = new AccountStore(_database, _time, _meter, Cheap * 2);

        Assert.Null(raised.Verify("admin", "sim-admin-2"));
        Assert.Equal(old, Scalar<string>("SELECT password_hash FROM users;"));

        Assert.Equal(admin, raised.Verify("admin", "sim-admin-1"));
        string renewed = Scalar<string>("SELECT password_hash FROM users;")!;
        Assert.StartsWith("pbkdf2-sha256$2000$", renewed, StringComparison.Ordinal);

        Assert.Equal(admin, raised.Verify("admin", "sim-admin-1"));
        Assert.Equal(renewed, Scalar<string>("SELECT password_hash FROM users;"));
        Assert.Null(raised.Verify("admin", "sim-admin-2"));
        Assert.Equal(admin, raised.FindSession(token));

        // A store at the lower cost does not take the hash back down.
        Assert.Equal(admin, _accounts.Verify("admin", "sim-admin-1"));
        Assert.Equal(renewed, Scalar<string>("SELECT password_hash FROM users;"));
    }

    [Fact]
    public void A_session_is_found_by_its_token_until_it_is_closed()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        string token = _accounts.OpenSession(admin.Id);

        Assert.Equal(admin, _accounts.FindSession(token));
        Assert.Null(_accounts.FindSession(token + "x"));
        Assert.Null(_accounts.FindSession(null));
        Assert.Null(_accounts.FindSession(new string('x', 100_000)));
        Assert.NotEqual(token, _accounts.OpenSession(admin.Id));

        _accounts.CloseSession(token);
        Assert.Null(_accounts.FindSession(token));
        _accounts.CloseSession(token);
        _accounts.CloseSession(null);
        Assert.Equal(1, Sessions());
    }

    [Fact]
    public void A_token_is_256_random_bits_and_only_its_sha256_is_stored()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        string token = _accounts.OpenSession(admin.Id);

        Assert.Equal(43, token.Length);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
        byte[] stored = Scalar<byte[]>("SELECT token_hash FROM sessions;")!;
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)), stored);
    }

    [Fact]
    public void A_session_lives_while_it_is_used_and_ends_after_thirty_idle_days()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);

        for (int week = 0; week < 8; week++)
        {
            _time.Advance(TimeSpan.FromDays(7));
            Assert.NotNull(_accounts.FindSession(token));
        }

        _time.Advance(AccountStore.SessionIdleLimit - TimeSpan.FromMinutes(1));
        Assert.NotNull(_accounts.FindSession(token));
        _time.Advance(AccountStore.SessionIdleLimit);
        Assert.Null(_accounts.FindSession(token));
    }

    [Fact]
    public void A_session_ends_ninety_days_after_it_was_opened_however_much_it_is_used()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);
        Assert.Equal(TimeSpan.FromDays(90), AccountStore.SessionLifetime);

        for (int day = 0; day < 89; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            Assert.NotNull(_accounts.FindSession(token));
        }

        _time.Advance(TimeSpan.FromDays(1));
        Assert.Null(_accounts.FindSession(token));
    }

    [Fact]
    public void The_time_of_last_use_is_written_at_most_once_per_touch_interval()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);
        long opened = Scalar<long>("SELECT last_seen_ms FROM sessions;");

        for (int i = 0; i < 50; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.NotNull(_accounts.FindSession(token));
        }

        Assert.Equal(opened, Scalar<long>("SELECT last_seen_ms FROM sessions;"));

        _time.Advance(AccountStore.TouchInterval);
        Assert.NotNull(_accounts.FindSession(token));
        long touched = Scalar<long>("SELECT last_seen_ms FROM sessions;");
        Assert.Equal(_time.GetUtcNow().ToUnixTimeMilliseconds(), touched);

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.NotNull(_accounts.FindSession(token));
        Assert.Equal(touched, Scalar<long>("SELECT last_seen_ms FROM sessions;"));
    }

    [Fact]
    public void An_expired_session_is_not_deleted_by_a_read_and_is_swept_by_the_next_write()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string idle = _accounts.OpenSession(admin.Id);
        _time.Advance(AccountStore.SessionIdleLimit);

        Assert.Null(_accounts.FindSession(idle));
        Assert.Equal(1, Sessions());

        string fresh = _accounts.OpenSession(admin.Id);

        Assert.Equal(1, Sessions());
        Assert.NotNull(_accounts.FindSession(fresh));
        Assert.Null(_accounts.FindSession(idle));
    }

    [Fact]
    public void A_user_has_at_most_sixteen_sessions_and_the_one_used_longest_ago_ends_first()
    {
        Assert.Equal(16, AccountStore.MaxSessionsPerUser);
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        var tokens = new List<string>();
        for (int i = 0; i < AccountStore.MaxSessionsPerUser; i++)
        {
            tokens.Add(_accounts.OpenSession(admin.Id));
            _time.Advance(TimeSpan.FromMinutes(10));
        }

        // The first one is used again, so the second is now the one used longest ago.
        Assert.NotNull(_accounts.FindSession(tokens[0]));
        string one = _accounts.OpenSession(admin.Id);
        string two = _accounts.OpenSession(admin.Id);

        Assert.Equal(AccountStore.MaxSessionsPerUser, Sessions());
        Assert.NotNull(_accounts.FindSession(tokens[0]));
        Assert.Null(_accounts.FindSession(tokens[1]));
        Assert.Null(_accounts.FindSession(tokens[2]));
        Assert.NotNull(_accounts.FindSession(tokens[3]));
        Assert.NotNull(_accounts.FindSession(one));
        Assert.NotNull(_accounts.FindSession(two));
    }

    [Fact]
    public void A_new_session_is_never_the_one_the_limit_ends_when_every_session_is_of_the_same_moment()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string last = string.Empty;
        for (int i = 0; i < AccountStore.MaxSessionsPerUser * 2; i++)
        {
            last = _accounts.OpenSession(admin.Id);
            Assert.NotNull(_accounts.FindSession(last));
        }

        Assert.Equal(AccountStore.MaxSessionsPerUser, Sessions());
    }

    [Fact]
    public void Changing_the_password_ends_every_other_session_and_the_old_password()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string elsewhere = _accounts.OpenSession(admin.Id);
        string here = _accounts.OpenSession(admin.Id);

        Assert.True(_accounts.ChangePassword(admin.Id, "sim-admin-22", here));

        Assert.Equal(admin, _accounts.FindSession(here));
        Assert.Null(_accounts.FindSession(elsewhere));
        Assert.Null(_accounts.Verify("admin", "sim-admin-1"));
        Assert.Equal(admin, _accounts.Verify("admin", "sim-admin-22"));

        Assert.True(_accounts.ChangePassword(admin.Id, "sim-admin-333", null));
        Assert.Equal(0, Sessions());
    }

    [Fact]
    public void Changing_the_password_of_nobody_or_to_one_outside_the_rules_changes_nothing()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);

        Assert.False(_accounts.ChangePassword("no-such-id", "sim-admin-22", null));
        ArgumentException refused = Assert.Throws<ArgumentException>(() => _accounts.ChangePassword(admin.Id, "short-one", null));

        Assert.DoesNotContain("short-one", refused.Message, StringComparison.Ordinal);
        Assert.Equal(admin, _accounts.FindSession(token));
        Assert.Equal(admin, _accounts.Verify("admin", "sim-admin-1"));
    }

    [Fact]
    public void A_user_record_and_its_text_hold_no_password_and_no_hash()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "a-password-nobody-else-uses")!;
        string hash = Scalar<string>("SELECT password_hash FROM users;")!;

        Assert.DoesNotContain("a-password-nobody-else-uses", admin.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(hash, admin.ToString(), StringComparison.Ordinal);
        Assert.Equal(["Id", "Name", "Role"], typeof(UserRecord).GetProperties().Select(property => property.Name).Where(name => name != "EqualityContract").Order());
    }

    [Fact]
    public void The_database_holds_neither_the_password_nor_the_session_token()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "a-password-nobody-else-uses")!;
        string token = _accounts.OpenSession(admin.Id);
        _database.Dispose();

        foreach (string file in Directory.GetFiles(_directory.Path))
        {
            string content = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("a-password-nobody-else-uses", content, StringComparison.Ordinal);
            Assert.DoesNotContain(token, content, StringComparison.Ordinal);
        }
    }
}
