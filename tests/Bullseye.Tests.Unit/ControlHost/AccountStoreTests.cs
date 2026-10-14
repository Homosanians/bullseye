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
    private const string Iterations = "bullseye.control.accounts.password_hash_iterations";

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly MeterReadings _measured;
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;

    public AccountStoreTests()
    {
        _measured = new MeterReadings(_meter);
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, Cheap);
    }

    public void Dispose()
    {
        _measured.Dispose();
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

    private long KnownBrowsers() => Scalar<long>("SELECT COUNT(*) FROM known_browsers;");

    private void Run(string sql, params (string Name, object Value)[] parameters)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_name_is_the_same_name_in_any_case_and_however_its_accents_were_typed()
    {
        const string composed = "José";
        const string decomposed = "José";
        UserRecord made = _accounts.CreateFirstAdmin(composed, "passéword-1")!;

        Assert.Equal(composed, made.Name);
        Assert.Equal("JOSÉ", Scalar<string>("SELECT name_key FROM users;"));
        Assert.Equal(AccountRules.NameKey(composed), AccountRules.NameKey(decomposed));
        Assert.Equal(AccountRules.NameKey(composed), AccountRules.NameKey("  JOSÉ "));
        Assert.Equal(AccountRules.NameKey("Ａdmin"), AccountRules.NameKey("admin"));

        Assert.Equal(made, _accounts.Verify(decomposed, "passéword-1"));
        Assert.Equal(made, _accounts.Verify("JOSÉ", "passéword-1"));
        Assert.Equal(made, _accounts.Verify("josé", "passéword-1"));
        Assert.Null(_accounts.Verify("Jose", "passéword-1"));
        Assert.Null(_accounts.Verify(composed, "PASSÉWORD-1"));
    }

    [Fact]
    public void A_process_that_does_not_normalise_text_is_refused_with_a_message_that_says_why()
    {
        // What string.Normalize does under invariant globalization: nothing, and it says nothing.
        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => AccountRules.RequireNormalisation(text => text));

        Assert.Contains("invariant globalization", refused.Message, StringComparison.Ordinal);
        Assert.Contains("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", refused.Message, StringComparison.Ordinal);
        Assert.Contains("ICU", refused.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => AccountRules.RequireNormalisation(text => text.ToUpperInvariant()));

        // This process does normalise, or no test here would mean anything: the store, the throttle and a hash can be made.
        Assert.True(AccountRules.RequireNormalisation());
        Assert.True(AccountRules.RequireNormalisation(text => text.Normalize(System.Text.NormalizationForm.FormKC)));
    }

    [Fact]
    public void A_name_key_is_unique_so_two_users_cannot_differ_by_case_or_composition_only()
    {
        _accounts.CreateFirstAdmin("José", "sim-admin-1");

        SqliteException refused = Assert.Throws<SqliteException>(() => Run(
            "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ('second', $name, $key, 'x', 'Admin', 0);",
            ("$name", "JOSÉ"),
            ("$key", AccountRules.NameKey("JOSÉ")!)));

        Assert.Equal(19, refused.SqliteErrorCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Text_with_half_a_surrogate_pair_is_refused_by_the_rules_and_paid_for_and_refused_by_a_check(int which)
    {
        // Not in the attributes: a test name must be well-formed text itself.
        string broken = new[] { "\uD800abcdefghij", "abcdefghij\uDC00", "abcde\uDC00\uD800fghij" }[which];
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        Assert.Equal(["username"], AccountRules.Check(broken, "sim-admin-1").Select(problem => problem.Path));
        Assert.Equal(["password"], AccountRules.Check("admin", broken).Select(problem => problem.Path));
        Assert.Null(AccountRules.NameKey(broken));
        Assert.False(PasswordHasher.TryPrepare(broken, out _));
        Assert.Throws<ArgumentException>(() => PasswordHasher.Hash(broken, Cheap));
        Assert.Throws<ArgumentException>(() => _accounts.ChangePassword(admin.Id, broken, null));

        long before = _measured.Sum(Iterations);
        Assert.Null(_accounts.Verify("admin", broken));
        Assert.Null(_accounts.Verify(broken, "sim-admin-1"));
        Assert.Equal(before + (2 * Cheap), _measured.Sum(Iterations));
        Assert.Equal(admin, _accounts.Verify("admin", "sim-admin-1"));
    }

    [Fact]
    public void Every_check_runs_the_hash_at_the_store_s_cost_whoever_is_named_and_whatever_is_stored()
    {
        _accounts.CreateFirstAdmin("Admin", "sim-admin-1");
        long before = _measured.Sum(Iterations);

        void CostsOneHash(string name, string password)
        {
            Assert.Null(_accounts.Verify(name, password));
            long after = _measured.Sum(Iterations);
            Assert.Equal(Cheap, after - before);
            before = after;
        }

        CostsOneHash("admin", "sim-admin-2");
        CostsOneHash("nobody", "sim-admin-1");
        CostsOneHash(string.Empty, "sim-admin-1");
        CostsOneHash(new string('n', AccountRules.MaxNameLength + 1), "sim-admin-1");
        CostsOneHash("admin", new string('p', 100_000));

        // A stored hash that cannot be read: the user is nobody, at the same price.
        Run("UPDATE users SET password_hash = 'not-a-hash';");
        CostsOneHash("admin", "sim-admin-1");

        // A stored role this release does not know: the same.
        Run("UPDATE users SET password_hash = $hash, role = 'Owner';", ("$hash", PasswordHasher.Hash("sim-admin-1", Cheap)));
        CostsOneHash("admin", "sim-admin-1");

        Assert.Equal(7, _measured.Sum("bullseye.control.accounts.password_checks"));
        Assert.Equal(7, _measured.Count("bullseye.control.accounts.password_check.duration"));
    }

    [Fact]
    public void A_rehash_does_not_put_back_a_password_that_was_changed_in_the_meantime()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string verified = Scalar<string>("SELECT password_hash FROM users;")!;
        _accounts.ChangePassword(admin.Id, "sim-admin-22", null);
        string changed = Scalar<string>("SELECT password_hash FROM users;")!;

        // The sign-in that verified the old hash gets to its rehash only now.
        _accounts.Rehash(admin.Id, "sim-admin-1", verified);

        Assert.Equal(changed, Scalar<string>("SELECT password_hash FROM users;"));
        Assert.Null(_accounts.Verify("admin", "sim-admin-1"));
        Assert.Equal(admin, _accounts.Verify("admin", "sim-admin-22"));
    }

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
    [InlineData("admin", "            ", "password")]
    [InlineData("admin-admin", "Admin-Admin", "password")]
    [InlineData("admin-admin", "  ＡDMIN-ADMIN ", "password")]
    [InlineData("ad​min", "sim-admin-1", "username")]
    [InlineData("ad‮min", "sim-admin-1", "username")]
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
        Assert.Null(_accounts.Verify(new string('n', 100_000), "sim-admin-1"));
        Assert.Null(_accounts.Verify("admin", new string('p', 100_000)));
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

        // A fresh one, so that the ninety days of its lifetime are far off: only idleness can end it.
        string fresh = _accounts.OpenSession(admin.Id);
        _time.Advance(AccountStore.SessionIdleLimit - TimeSpan.FromMinutes(1));
        Assert.NotNull(_accounts.FindSession(fresh));
        _time.Advance(AccountStore.SessionIdleLimit - TimeSpan.FromMinutes(1));
        Assert.NotNull(_accounts.FindSession(fresh));
        _time.Advance(AccountStore.SessionIdleLimit);
        Assert.Null(_accounts.FindSession(fresh));
        Assert.Equal(TimeSpan.FromDays(30), AccountStore.SessionIdleLimit);
    }

    [Fact]
    public void A_session_past_its_lifetime_is_swept_though_it_was_used_every_day()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);
        for (int day = 0; day < 90; day++)
        {
            _time.Advance(TimeSpan.FromDays(1));
            _accounts.FindSession(token);
        }

        Assert.Equal(1, Sessions());
        string next = _accounts.OpenSession(admin.Id);

        Assert.Equal(1, Sessions());
        Assert.NotNull(_accounts.FindSession(next));
    }

    [Fact]
    public void A_session_dated_more_than_a_day_ahead_of_the_clock_is_refused()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();

        // Opened while the clock was a little ahead: fine.
        Run("UPDATE sessions SET created_ms = $at, last_seen_ms = $at;", ("$at", now + (long)TimeSpan.FromHours(23).TotalMilliseconds));
        Assert.Equal(admin, _accounts.FindSession(token));

        // Opened while the clock was a year ahead: it would live a year and ninety days.
        Run("UPDATE sessions SET created_ms = $at, last_seen_ms = $at;", ("$at", now + (long)TimeSpan.FromDays(365).TotalMilliseconds));
        Assert.Null(_accounts.FindSession(token));
        Assert.Equal(TimeSpan.FromDays(1), AccountStore.ClockTolerance);
    }

    [Fact]
    public void A_sign_in_makes_the_browser_a_known_one_and_signing_out_keeps_it_so()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        SessionTokens first = _accounts.OpenSessionFromBrowser(admin.Id, null);

        Assert.Matches("^[A-Za-z0-9_-]{43}$", first.BrowserToken);
        Assert.NotEqual(first.SessionToken, first.BrowserToken);
        Assert.Equal(admin, _accounts.FindSession(first.SessionToken));
        Assert.Null(_accounts.FindSession(first.BrowserToken));
        Assert.NotNull(_accounts.KnownBrowserKey(first.BrowserToken, " ADMIN "));
        Assert.Null(_accounts.KnownBrowserKey(first.BrowserToken, "nobody"));
        Assert.Null(_accounts.KnownBrowserKey(first.SessionToken, "admin"));
        Assert.Null(_accounts.KnownBrowserKey(first.BrowserToken + "x", "admin"));
        Assert.Null(_accounts.KnownBrowserKey(new string('x', 100_000), "admin"));
        Assert.DoesNotContain(first.BrowserToken, first.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(first.SessionToken, first.ToString(), StringComparison.Ordinal);
        Assert.Equal(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(first.BrowserToken)),
            Scalar<byte[]>("SELECT token_hash FROM known_browsers;"));

        _accounts.CloseSession(first.SessionToken);
        Assert.NotNull(_accounts.KnownBrowserKey(first.BrowserToken, "admin"));

        // The same browser signs in again: it keeps its token, and no second row is made.
        SessionTokens again = _accounts.OpenSessionFromBrowser(admin.Id, first.BrowserToken);
        Assert.Equal(first.BrowserToken, again.BrowserToken);
        Assert.Equal(1, KnownBrowsers());

        // A token nobody gave out gets a new one; a plain session makes no browser known.
        SessionTokens other = _accounts.OpenSessionFromBrowser(admin.Id, new string('y', 43));
        Assert.NotEqual(first.BrowserToken, other.BrowserToken);
        _accounts.OpenSession(admin.Id);
        Assert.Equal(2, KnownBrowsers());
    }

    [Fact]
    public void A_known_browser_lapses_a_year_after_the_last_sign_in_from_it_and_is_then_swept()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string browser = _accounts.OpenSessionFromBrowser(admin.Id, null).BrowserToken;

        _time.Advance(TimeSpan.FromDays(300));
        Assert.Equal(browser, _accounts.OpenSessionFromBrowser(admin.Id, browser).BrowserToken);
        _time.Advance(TimeSpan.FromDays(364));
        Assert.NotNull(_accounts.KnownBrowserKey(browser, "admin"));
        _time.Advance(TimeSpan.FromDays(1));
        Assert.Null(_accounts.KnownBrowserKey(browser, "admin"));
        Assert.Equal(1, KnownBrowsers());

        string renewed = _accounts.OpenSessionFromBrowser(admin.Id, browser).BrowserToken;

        Assert.NotEqual(browser, renewed);
        Assert.Equal(1, KnownBrowsers());
        Assert.Equal(TimeSpan.FromDays(365), AccountStore.KnownBrowserLifetime);
    }

    [Fact]
    public void A_user_has_at_most_thirty_two_known_browsers_and_the_one_used_longest_ago_goes_first()
    {
        Assert.Equal(32, AccountStore.MaxKnownBrowsersPerUser);
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        var browsers = new List<string>();
        for (int i = 0; i < AccountStore.MaxKnownBrowsersPerUser; i++)
        {
            browsers.Add(_accounts.OpenSessionFromBrowser(admin.Id, null).BrowserToken);
            _time.Advance(TimeSpan.FromMinutes(10));
        }

        _accounts.OpenSessionFromBrowser(admin.Id, browsers[0]);
        string newest = _accounts.OpenSessionFromBrowser(admin.Id, null).BrowserToken;

        Assert.Equal(AccountStore.MaxKnownBrowsersPerUser, KnownBrowsers());
        Assert.NotNull(_accounts.KnownBrowserKey(browsers[0], "admin"));
        Assert.Null(_accounts.KnownBrowserKey(browsers[1], "admin"));
        Assert.NotNull(_accounts.KnownBrowserKey(browsers[2], "admin"));
        Assert.NotNull(_accounts.KnownBrowserKey(newest, "admin"));
    }

    [Fact]
    public void Changing_the_password_forgets_every_known_browser_but_the_one_that_changed_it()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        SessionTokens elsewhere = _accounts.OpenSessionFromBrowser(admin.Id, null);
        SessionTokens here = _accounts.OpenSessionFromBrowser(admin.Id, null);

        Assert.True(_accounts.ChangePassword(admin.Id, "sim-admin-22", here.SessionToken, here.BrowserToken));

        Assert.NotNull(_accounts.KnownBrowserKey(here.BrowserToken, "admin"));
        Assert.Null(_accounts.KnownBrowserKey(elsewhere.BrowserToken, "admin"));
        Assert.Equal(admin, _accounts.FindSession(here.SessionToken));

        Assert.True(_accounts.ChangePassword(admin.Id, "sim-admin-333", here.SessionToken));
        Assert.Equal(0, KnownBrowsers());
        ArgumentException refused = Assert.Throws<ArgumentException>(() => _accounts.ChangePassword(admin.Id, "ADMIN", null));
        Assert.Throws<ArgumentException>(() => _accounts.ChangePassword(admin.Id, new string(' ', 12), null));
        Assert.DoesNotContain("ADMIN", refused.Message, StringComparison.Ordinal);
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
