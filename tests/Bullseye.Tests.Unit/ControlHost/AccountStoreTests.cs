using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Modules.Added;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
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
    public void A_look_up_says_why_a_session_is_refused()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        Assert.Equal(SessionRefusal.UnknownToken, _accounts.LookUpSession(null).Refusal);
        Assert.Equal(SessionRefusal.UnknownToken, _accounts.LookUpSession("not a token of ours").Refusal);
        Assert.Equal(SessionRefusal.UnknownToken, _accounts.LookUpSession(new string('a', 43)).Refusal);

        string idle = _accounts.OpenSession(admin.Id);
        _time.Advance(TimeSpan.FromDays(31));
        SessionLookup idled = _accounts.LookUpSession(idle);
        Assert.Equal((SessionRefusal.Idle, admin.Id, (UserRecord?)null), (idled.Refusal, idled.UserId, idled.User));
        Assert.Equal(TimeSpan.FromDays(31), idled.IdleFor);

        string good = _accounts.OpenSession(admin.Id);
        SessionLookup found = _accounts.LookUpSession(good);
        Assert.Equal((SessionRefusal.None, admin), (found.Refusal, found.User));
        for (int week = 0; week < 12; week++)
        {
            _time.Advance(TimeSpan.FromDays(7));
            Assert.Equal(SessionRefusal.None, _accounts.LookUpSession(good).Refusal);
        }

        _time.Advance(TimeSpan.FromDays(6));
        SessionLookup old = _accounts.LookUpSession(good);
        Assert.Equal(SessionRefusal.Lifetime, old.Refusal);
        Assert.Equal(TimeSpan.FromDays(90), old.Age);

        string ahead = _accounts.OpenSession(admin.Id);
        long later = _time.GetUtcNow().ToUnixTimeMilliseconds();
        Run("UPDATE sessions SET created_ms = $at, last_seen_ms = $at WHERE created_ms = $now;", ("$at", later + (long)TimeSpan.FromDays(365).TotalMilliseconds), ("$now", later));
        Assert.Equal(SessionRefusal.ClockAhead, _accounts.LookUpSession(ahead).Refusal);

        string kept = _accounts.OpenSession(admin.Id);
        Run("UPDATE users SET status = 'disabled';");
        SessionLookup inactive = _accounts.LookUpSession(kept);
        Assert.Equal((SessionRefusal.UserNotActive, admin.Id), (inactive.Refusal, inactive.UserId));
    }

    [Fact]
    public void A_refusal_is_counted_by_its_reason()
    {
        _accounts.CountRefusal(SessionRefusal.NoCookie);
        _accounts.CountRefusal(SessionRefusal.Idle);
        _accounts.CountRefusal(SessionRefusal.Idle);
        _accounts.CountRefusal(SessionRefusal.None);

        Assert.Equal(1, _measured.Sum("bullseye.control.sessions.refused", "reason", "no_cookie"));
        Assert.Equal(2, _measured.Sum("bullseye.control.sessions.refused", "reason", "idle"));
        Assert.Equal(3, _measured.Sum("bullseye.control.sessions.refused"));
    }

    [Fact]
    public void Checking_a_session_counts_no_refusal_and_only_the_request_path_does()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = _accounts.OpenSession(admin.Id);
        _time.Advance(TimeSpan.FromDays(31));

        Assert.Null(_accounts.FindSession(token, touch: false));
        Assert.Equal(SessionRefusal.Idle, _accounts.LookUpSession(token).Refusal);
        Assert.Equal(0, _measured.Sum("bullseye.control.sessions.refused"));
    }

    [Fact]
    public void The_limits_come_from_the_settings_and_apply_to_open_sessions_at_the_next_request()
    {
        var limits = new SessionLimits(AccountStore.SessionIdleLimit, AccountStore.SessionLifetime);
        var accounts = new AccountStore(_database, _time, _meter, Cheap, limits: () => limits);
        UserRecord admin = accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string token = accounts.OpenSession(admin.Id);

        _time.Advance(TimeSpan.FromHours(2));
        Assert.NotNull(accounts.FindSession(token));

        // Sign out after an hour of inactivity: the session last used two hours ago is out at once.
        _time.Advance(TimeSpan.FromHours(2));
        limits = new SessionLimits(TimeSpan.FromHours(1), AccountStore.SessionLifetime);
        Assert.Equal(SessionRefusal.Idle, accounts.LookUpSession(token).Refusal);

        // Longer limits let a session live past the built-in ones; the one that ended stays ended.
        limits = new SessionLimits(TimeSpan.FromDays(200), TimeSpan.FromDays(365));
        Assert.Null(accounts.FindSession(token));
        token = accounts.OpenSession(admin.Id);
        for (int month = 0; month < 6; month++)
        {
            _time.Advance(TimeSpan.FromDays(31));
            Assert.NotNull(accounts.FindSession(token));
        }

        Assert.Equal(limits, accounts.Limits);
    }

    [Fact]
    public void A_raised_limit_never_brings_back_a_session_that_had_already_ended()
    {
        var limits = SessionLimits.Default;
        var accounts = new AccountStore(_database, _time, _meter, Cheap, limits: () => limits);
        UserRecord admin = accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string idle = accounts.OpenSession(admin.Id);
        string used = accounts.OpenSession(admin.Id);
        _time.Advance(TimeSpan.FromDays(20));
        Assert.NotNull(accounts.FindSession(used));
        _time.Advance(TimeSpan.FromDays(11));

        // Idle past thirty days, and not swept: no write but a touch happened since it ended.
        Assert.Equal(SessionRefusal.Idle, accounts.LookUpSession(idle).Refusal);
        Assert.Equal(2, Sessions());

        limits = new SessionLimits(TimeSpan.FromDays(60), TimeSpan.FromDays(365));

        Assert.NotEqual(SessionRefusal.None, accounts.LookUpSession(idle).Refusal);
        Assert.Null(accounts.FindSession(idle));
        Assert.Equal(1, Sessions());
        Assert.NotNull(accounts.FindSession(used));
    }

    [Fact]
    public void A_write_before_any_look_up_sweeps_by_the_stricter_of_the_old_and_new_limits()
    {
        var limits = SessionLimits.Default;
        var accounts = new AccountStore(_database, _time, _meter, Cheap, limits: () => limits);
        UserRecord admin = accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        string idle = accounts.OpenSession(admin.Id);
        _time.Advance(TimeSpan.FromDays(31));

        limits = new SessionLimits(TimeSpan.FromDays(60), TimeSpan.FromDays(365));
        accounts.OpenSession(admin.Id);

        Assert.Equal(1, Sessions());
        Assert.Null(accounts.FindSession(idle));
    }

    [Fact]
    public void The_sweep_ends_sessions_by_the_limits_of_the_settings()
    {
        var limits = SessionLimits.Default;
        var accounts = new AccountStore(_database, _time, _meter, Cheap, limits: () => limits);
        UserRecord admin = accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;
        accounts.OpenSession(admin.Id);
        _time.Advance(TimeSpan.FromHours(2));

        accounts.OpenSession(admin.Id);
        Assert.Equal(2, Sessions());

        limits = new SessionLimits(TimeSpan.FromHours(1), TimeSpan.FromDays(90));
        accounts.OpenSession(admin.Id);
        Assert.Equal(2, Sessions());
    }

    [Fact]
    public void Without_settings_the_limits_are_thirty_days_idle_and_ninety_days_in_all()
    {
        Assert.Equal(new SessionLimits(TimeSpan.FromDays(30), TimeSpan.FromDays(90)), SessionLimits.Default);
        Assert.Equal(SessionLimits.Default, _accounts.Limits);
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
        Assert.Equal(
            ["EditScope", "Email", "Features", "Id", "LastActiveUtc", "Level", "MustChangePassword", "Name", "Permissions", "Role", "Status", "ViewScope"],
            typeof(UserRecord).GetProperties().Select(property => property.Name).Where(name => name != "EqualityContract").Order());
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

    // ---- Levels, permissions, scopes, e-mail, status, invites ----

    private const string UserPassword = "a-long-enough-password";

    private UserRecord MakeUser(string name, Role role = Role.Viewer, Permissions? permissions = null, string? email = null, string? password = UserPassword, CameraScope? view = null, CameraScope? edit = null) =>
        _accounts.CreateUser(new NewUser(
            name,
            email,
            role,
            permissions ?? PermissionRules.DefaultFor(role),
            view ?? CameraScope.All,
            edit ?? CameraScope.None,
            password));

    [Fact]
    public void A_user_is_made_with_a_level_and_comes_back_with_the_same_permissions_and_scopes()
    {
        Permissions viewOnly = PermissionRules.Preset(AccessLevel.ViewOnly);
        UserRecord made = MakeUser("Ann", Role.Viewer, viewOnly, "Ann@Example.com", view: CameraScope.AllExcept("gate", "yard"));

        UserRecord? found = _accounts.FindUser(made.Id);

        Assert.NotNull(found);
        Assert.Equal(made, found);
        Assert.Equal(viewOnly, found.Permissions);
        Assert.Equal(AccessLevel.ViewOnly, found.Level);
        Assert.Equal(CameraScope.AllExcept("gate", "yard"), found.ViewScope);
        Assert.Equal(CameraScope.None, found.EditScope);
        Assert.Equal("Ann@Example.com", found.Email);
        Assert.Equal(UserStatus.Active, found.Status);
        Assert.Equal("live,playback,playbackDownload", Scalar<string>("SELECT permissions FROM users WHERE id = $id;", ("$id", made.Id)));
        Assert.Contains(made, _accounts.ListUsers());
        Assert.Equal(made.Id, _accounts.Verify("ann", UserPassword)!.Id);
    }

    [Fact]
    public void A_user_who_loses_editing_loses_the_edit_scope_and_a_new_grant_starts_from_none()
    {
        Permissions custom = Permissions.Live | Permissions.EditDeviceSettings;
        UserRecord made = MakeUser("Eddie", PermissionRules.RoleFor(AccessLevel.Custom, custom), custom, edit: CameraScope.NoneExcept("gate"));

        _accounts.UpdateUser(made.Id, new UserChange(Role: Role.Viewer, Permissions: Permissions.Live));
        Assert.Equal(CameraScope.None, _accounts.FindUser(made.Id)!.EditScope);

        _accounts.UpdateUser(made.Id, new UserChange(Role: Role.Editor, Permissions: custom));
        Assert.Equal(CameraScope.None, _accounts.FindUser(made.Id)!.EditScope);

        UserRecord without = MakeUser("Wade", Role.Viewer, Permissions.Live, edit: CameraScope.NoneExcept("gate"));
        Assert.Equal(CameraScope.None, _accounts.FindUser(without.Id)!.EditScope);
    }

    [Fact]
    public void An_issued_invite_reports_the_expiry_it_stored()
    {
        UserRecord made = _accounts.CreateUser(new NewUser("Ivy", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, null));

        (string token, DateTimeOffset expires) = _accounts.IssueInviteExpiring(made.Id);

        Assert.Equal(expires, _accounts.InspectInvite(token)!.ExpiresUtc);
    }

    [Fact]
    public void A_custom_user_with_editing_is_stored_as_an_editor()
    {
        Permissions custom = Permissions.Live | Permissions.EditDeviceSettings;
        UserRecord made = MakeUser("Eddie", PermissionRules.RoleFor(AccessLevel.Custom, custom), custom, edit: CameraScope.NoneExcept("gate"));

        Assert.Equal(Role.Editor, made.Role);
        Assert.Equal("Editor", Scalar<string>("SELECT role FROM users WHERE id = $id;", ("$id", made.Id)));
        UserRecord found = _accounts.FindUser(made.Id)!;
        Assert.Equal(AccessLevel.Custom, found.Level);
        Assert.Equal(custom, found.Permissions);
        Assert.Equal(CameraScope.NoneExcept("gate"), found.EditScope);
        User access = found.ToAccessUser();
        Assert.Equal((Role.Editor, custom), (access.Role, access.Permissions));
    }

    [Fact]
    public void An_admin_made_at_first_start_holds_all_six_permissions_and_any_admin_holds_them_whatever_is_stored()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        Assert.Equal("live,playback,playbackDownload,deleteFootage,editDeviceSettings,removeDevice,talk,ptz,switchMode", Scalar<string>("SELECT permissions FROM users;"));
        Assert.Equal(Permissions.All, _accounts.FindUser(admin.Id)!.ToAccessUser().Permissions);
        Assert.Equal(AccessLevel.Full, admin.Level);
        Run("UPDATE users SET permissions = 'live';");
        Assert.Equal(Permissions.All, _accounts.FindUser(admin.Id)!.ToAccessUser().Permissions);
    }

    [Fact]
    public void A_row_from_before_phase_1b_with_no_stored_permissions_holds_what_its_role_held()
    {
        UserRecord editor = MakeUser("Eddie", Role.Editor);
        UserRecord viewer = MakeUser("Userf", Role.Viewer);
        Run("UPDATE users SET permissions = '' WHERE id IN ($editor, $viewer);", ("$editor", editor.Id), ("$viewer", viewer.Id));

        UserRecord readEditor = _accounts.FindUser(editor.Id)!;
        UserRecord readViewer = _accounts.FindUser(viewer.Id)!;

        Assert.Equal(PermissionRules.DefaultFor(Role.Editor), readEditor.Permissions);
        Assert.Equal(PermissionRules.DefaultFor(Role.Viewer), readViewer.Permissions);
        Assert.NotEqual(Permissions.None, readEditor.ToAccessUser().Permissions);
        Assert.Equal(AccessLevel.ViewOnly, readViewer.Level);
        Assert.Equal(PermissionRules.DefaultFor(Role.Viewer), _accounts.FindSession(_accounts.OpenSession(viewer.Id))!.ToAccessUser().Permissions);
    }

    [Fact]
    public void A_stored_permission_nobody_knows_holds_nothing()
    {
        UserRecord viewer = MakeUser("Userf");
        Run("UPDATE users SET permissions = 'live,teleport';");

        Assert.Equal(Permissions.None, _accounts.FindUser(viewer.Id)!.Permissions);
    }

    [Fact]
    public void Changing_a_users_permissions_ends_their_sessions()
    {
        string other = _accounts.OpenSession(_accounts.CreateFirstAdmin("Admin", "sim-admin-1")!.Id);
        UserRecord user = MakeUser("Ann");
        string token = _accounts.OpenSession(user.Id);
        int raised = 0;
        _accounts.SessionsEnded += () => raised++;

        _accounts.UpdateUser(user.Id, new UserChange(Permissions: Permissions.Live));

        Assert.Null(_accounts.FindSession(token));
        Assert.NotNull(_accounts.FindSession(other));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Changing_a_users_scope_or_status_ends_their_sessions_too()
    {
        UserRecord user = MakeUser("Ann");
        string first = _accounts.OpenSession(user.Id);
        _accounts.UpdateUser(user.Id, new UserChange(ViewScope: CameraScope.NoneExcept("gate")));
        Assert.Null(_accounts.FindSession(first));

        // An edit scope counts only for a user who can edit devices.
        _accounts.UpdateUser(user.Id, new UserChange(Role: Role.Editor, Permissions: Permissions.Live | Permissions.EditDeviceSettings));
        string second = _accounts.OpenSession(user.Id);
        _accounts.UpdateUser(user.Id, new UserChange(EditScope: CameraScope.NoneExcept("gate")));
        Assert.Null(_accounts.FindSession(second));

        string third = _accounts.OpenSession(user.Id);
        _accounts.UpdateUser(user.Id, new UserChange(Disabled: true));
        Assert.Null(_accounts.FindSession(third));
        Assert.Equal(0, Sessions());
    }

    [Fact]
    public void Renaming_a_user_keeps_their_sessions()
    {
        UserRecord user = MakeUser("Ann", email: "ann@example.com");
        string token = _accounts.OpenSession(user.Id);
        int raised = 0;
        _accounts.SessionsEnded += () => raised++;

        UserRecord renamed = _accounts.UpdateUser(user.Id, new UserChange(Name: "Usera", Email: "usera@example.com"));

        Assert.Equal(("Usera", "usera@example.com"), (renamed.Name, renamed.Email));
        Assert.Equal("Usera", _accounts.FindSession(token)!.Name);
        Assert.Equal(0, raised);
        Assert.Equal(user.Id, _accounts.Verify("USERA", UserPassword)!.Id);
        Assert.Null(_accounts.Verify("Ann", UserPassword));
        Assert.Null(_accounts.UpdateUser(user.Id, new UserChange(ClearEmail: true)).Email);
    }

    [Fact]
    public void A_name_or_an_e_mail_address_used_by_another_user_is_refused_whatever_its_case()
    {
        UserRecord ann = MakeUser("Ann", email: "ann@example.com");
        MakeUser("Bob", email: "bob@example.com");

        Assert.Equal("name", Assert.Throws<AccountConflictException>(() => MakeUser("ANN")).Field);
        Assert.Equal("email", Assert.Throws<AccountConflictException>(() => MakeUser("Cy", email: "BOB@Example.com")).Field);
        Assert.Equal("email", Assert.Throws<AccountConflictException>(() => _accounts.UpdateUser(ann.Id, new UserChange(Email: "Bob@example.COM"))).Field);
        Assert.Equal("name", Assert.Throws<AccountConflictException>(() => _accounts.UpdateUser(ann.Id, new UserChange(Name: "bob"))).Field);

        // A user keeps their own name and address when they are sent again.
        Assert.Equal("ann@example.com", _accounts.UpdateUser(ann.Id, new UserChange(Name: "ANN", Email: "Ann@Example.com")).Email!.ToLowerInvariant());
    }

    [Fact]
    public void A_disabled_user_cannot_sign_in_and_is_told_the_usual_refusal()
    {
        UserRecord user = MakeUser("Ann");
        _accounts.UpdateUser(user.Id, new UserChange(Disabled: true));
        long before = _measured.Sum(Iterations);

        Assert.Null(_accounts.Verify("Ann", UserPassword));

        // The same one hash as for a wrong password: the time says nothing of who is disabled.
        Assert.Equal(Cheap, _measured.Sum(Iterations) - before);
        Assert.Equal(UserStatus.Disabled, _accounts.FindUser(user.Id)!.Status);

        // Enabled again, the same password signs in.
        _accounts.UpdateUser(user.Id, new UserChange(Disabled: false));
        Assert.Equal(UserStatus.Active, _accounts.FindUser(user.Id)!.Status);
        Assert.NotNull(_accounts.Verify("Ann", UserPassword));
    }

    [Fact]
    public void An_invited_user_cannot_sign_in_before_accepting()
    {
        UserRecord invited = MakeUser("Ann", password: null);
        long before = _measured.Sum(Iterations);

        Assert.Equal(UserStatus.Invited, invited.Status);
        Assert.Null(_accounts.Verify("Ann", UserPassword));
        Assert.Null(_accounts.Verify("Ann", "!"));
        Assert.Equal(2 * Cheap, _measured.Sum(Iterations) - before);

        string token = _accounts.IssueInvite(invited.Id);
        UserRecord accepted = _accounts.AcceptInvite(token, UserPassword)!;

        Assert.Equal((UserStatus.Active, false), (accepted.Status, accepted.MustChangePassword));
        Assert.NotNull(_accounts.Verify("Ann", UserPassword));
    }

    [Fact]
    public void An_invite_is_used_once_and_lasts_72_hours()
    {
        UserRecord invited = MakeUser("Ann", password: null);

        string expiring = _accounts.IssueInvite(invited.Id);
        InviteRecord live = _accounts.InspectInvite(expiring)!;
        Assert.Equal((invited.Id, "Ann", _time.GetUtcNow().AddHours(72)), (live.UserId, live.UserName, live.ExpiresUtc));
        _time.Advance(TimeSpan.FromHours(72) - TimeSpan.FromSeconds(1));
        Assert.NotNull(_accounts.InspectInvite(expiring));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(_accounts.InspectInvite(expiring));
        Assert.Null(_accounts.AcceptInvite(expiring, UserPassword));
        Assert.Null(_accounts.Verify("Ann", UserPassword));

        string once = _accounts.IssueInvite(invited.Id);
        Assert.NotNull(_accounts.AcceptInvite(once, UserPassword));
        Assert.Null(_accounts.InspectInvite(once));
        Assert.Null(_accounts.AcceptInvite(once, "another-long-password"));
        Assert.Equal(0, Scalar<long>("SELECT COUNT(*) FROM invites;"));
        Assert.NotNull(_accounts.Verify("Ann", UserPassword));
    }

    [Fact]
    public void A_password_the_rules_refuse_does_not_use_the_invite()
    {
        UserRecord invited = MakeUser("Ann", password: null);
        string token = _accounts.IssueInvite(invited.Id);

        Assert.Throws<ArgumentException>(() => _accounts.AcceptInvite(token, "short"));

        Assert.NotNull(_accounts.InspectInvite(token));
        Assert.NotNull(_accounts.AcceptInvite(token, UserPassword));
    }

    [Fact]
    public void A_new_invite_replaces_the_old_one()
    {
        UserRecord invited = MakeUser("Ann", password: null);
        string first = _accounts.IssueInvite(invited.Id);
        string second = _accounts.IssueInvite(invited.Id);

        Assert.NotEqual(first, second);
        Assert.Equal(43, second.Length);
        Assert.Null(_accounts.InspectInvite(first));
        Assert.NotNull(_accounts.InspectInvite(second));
        Assert.Equal(1, Scalar<long>("SELECT COUNT(*) FROM invites;"));
    }

    [Fact]
    public void The_invite_token_is_stored_only_as_its_hash()
    {
        UserRecord invited = MakeUser("Ann", password: null);
        string token = _accounts.IssueInvite(invited.Id);
        Assert.NotNull(_accounts.InspectInvite(token));
        _database.Dispose();

        foreach (string file in Directory.GetFiles(_directory.Path))
        {
            string content = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain(token, content, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_invite_ends_the_other_sessions_of_a_user_who_already_had_a_password()
    {
        UserRecord user = MakeUser("Ann");
        string session = _accounts.OpenSession(user.Id);
        string token = _accounts.IssueInvite(user.Id);

        Assert.NotNull(_accounts.AcceptInvite(token, "a-new-long-password"));

        Assert.Null(_accounts.FindSession(session));
        Assert.Null(_accounts.Verify("Ann", UserPassword));
        Assert.NotNull(_accounts.Verify("Ann", "a-new-long-password"));
    }

    [Fact]
    public void A_damaged_scope_reads_as_no_cameras_and_says_so_in_the_log()
    {
        var logs = new CapturedLogs();
        var accounts = new AccountStore(_database, _time, _meter, Cheap, logs.CreateLogger("test"));
        UserRecord user = _accounts.CreateUser(new NewUser("Ann", null, Role.Viewer, Permissions.Live, CameraScope.All, CameraScope.None, UserPassword));

        foreach (string damaged in new[] { "not json", "{\"kind\":\"everything\",\"cameras\":[]}", "{\"kind\":\"allExcept\",\"cameras\":[\"Not A Camera\"]}", "{\"kind\":\"allExcept\"}", "null", string.Empty })
        {
            Run("UPDATE users SET view_scope = $text, edit_scope = $text;", ("$text", damaged));

            UserRecord read = accounts.FindUser(user.Id)!;

            Assert.Equal(CameraScope.None, read.ViewScope);
            Assert.Equal(CameraScope.None, read.EditScope);
            Assert.False(read.ToAccessUser().ViewScope.Contains("gate"));
        }

        Assert.Contains(logs.Lines, line => line.Level == Microsoft.Extensions.Logging.LogLevel.Warning && line.Message.Contains(user.Id, StringComparison.Ordinal));
    }

    [Fact]
    public void The_last_active_admin_cannot_be_demoted_disabled_or_deleted_but_a_second_one_frees_the_first()
    {
        UserRecord admin = _accounts.CreateFirstAdmin("Admin", "sim-admin-1")!;

        Assert.Equal(1, _accounts.ActiveAdminCount());
        Assert.Throws<LastAdminException>(() => _accounts.UpdateUser(admin.Id, new UserChange(Disabled: true)));
        Assert.Throws<LastAdminException>(() => _accounts.UpdateUser(admin.Id, new UserChange(Role: Role.Viewer, Permissions: Permissions.Live)));
        Assert.Throws<LastAdminException>(() => _accounts.UpdateUser(admin.Id, new UserChange(Role: Role.Editor, Permissions: Permissions.Live | Permissions.EditDeviceSettings)));
        Assert.Throws<LastAdminException>(() => _accounts.DeleteUser(admin.Id));
        Assert.Equal(Role.Admin, _accounts.FindUser(admin.Id)!.Role);

        // A disabled admin is not an active one.
        UserRecord second = MakeUser("Second", Role.Admin, Permissions.All);
        _accounts.UpdateUser(second.Id, new UserChange(Disabled: true));
        Assert.Equal(1, _accounts.ActiveAdminCount());
        Assert.Throws<LastAdminException>(() => _accounts.DeleteUser(admin.Id));
        _accounts.UpdateUser(second.Id, new UserChange(Disabled: false));
        Assert.Equal(2, _accounts.ActiveAdminCount());

        Assert.Equal(Role.Viewer, _accounts.UpdateUser(admin.Id, new UserChange(Role: Role.Viewer, Permissions: Permissions.Live)).Role);
        Assert.Throws<LastAdminException>(() => _accounts.DeleteUser(second.Id));
    }

    [Fact]
    public void Deleting_a_user_ends_their_sessions_and_raises_the_event()
    {
        _accounts.CreateFirstAdmin("Admin", "sim-admin-1");
        UserRecord user = MakeUser("Ann");
        string token = _accounts.OpenSession(user.Id);
        int raised = 0;
        _accounts.SessionsEnded += () => raised++;

        Assert.True(_accounts.DeleteUser(user.Id));
        Assert.False(_accounts.DeleteUser(user.Id));

        Assert.Null(_accounts.FindSession(token));
        Assert.Null(_accounts.FindUser(user.Id));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Setting_a_password_ends_every_session_and_asks_for_a_change_at_the_next_sign_in()
    {
        UserRecord user = MakeUser("Ann");
        string token = _accounts.OpenSession(user.Id);
        _accounts.OpenSessionFromBrowser(user.Id, null);

        _accounts.SetPassword(user.Id, "set-by-an-admin-1", mustChange: true);

        Assert.Null(_accounts.FindSession(token));
        Assert.Equal(0, Sessions());
        Assert.Equal(0, KnownBrowsers());
        Assert.Null(_accounts.Verify("Ann", UserPassword));
        Assert.True(_accounts.Verify("Ann", "set-by-an-admin-1")!.MustChangePassword);
        Assert.Throws<KeyNotFoundException>(() => _accounts.SetPassword("nobody", "set-by-an-admin-1", mustChange: true));
        Assert.Throws<ArgumentException>(() => _accounts.SetPassword(user.Id, "short", mustChange: true));

        // Changing it oneself clears the mark.
        string session = _accounts.OpenSession(user.Id);
        Assert.True(_accounts.ChangePassword(user.Id, "chosen-by-ann-1", session));
        Assert.False(_accounts.Verify("Ann", "chosen-by-ann-1")!.MustChangePassword);
    }

    [Fact]
    public void A_session_is_not_opened_for_a_sign_in_that_checked_a_password_that_has_since_changed()
    {
        UserRecord user = MakeUser("Ann");
        long epoch = _accounts.PasswordEpoch;
        Assert.NotNull(_accounts.Verify("Ann", UserPassword));

        _accounts.ChangePassword(user.Id, "chosen-by-ann-1", keepSessionToken: null);

        Assert.Null(_accounts.TryOpenSessionFromBrowser(user.Id, null, epoch));
        Assert.Equal(0, Sessions());
        Assert.NotNull(_accounts.TryOpenSessionFromBrowser(user.Id, null, _accounts.PasswordEpoch));
    }

    [Fact]
    public void The_last_use_of_a_user_is_written_with_the_session_at_the_touch_interval()
    {
        UserRecord user = MakeUser("Ann");
        Assert.Null(_accounts.FindUser(user.Id)!.LastActiveUtc);
        string token = _accounts.OpenSession(user.Id);
        Assert.Null(_accounts.FindUser(user.Id)!.LastActiveUtc);

        _time.Advance(AccountStore.TouchInterval + TimeSpan.FromSeconds(1));
        _accounts.FindSession(token);

        Assert.Equal(_time.GetUtcNow(), _accounts.FindUser(user.Id)!.LastActiveUtc);
    }

    [Fact]
    public void An_e_mail_address_is_checked_by_a_plain_rule()
    {
        foreach (string good in new[] { "ann@example.com", "  a.b+c@mail.example.org ", string.Empty })
        {
            Assert.Null(AccountRules.CheckEmail(good));
        }

        foreach (string bad in new[] { "ann", "ann@", "@example.com", "ann@example", "ann@@example.com", "a nn@example.com", "ann@example..com", "ann@.example.com", new string('a', 255) + "@example.com" })
        {
            Assert.NotNull(AccountRules.CheckEmail(bad));
        }

        Assert.Equal("ann@example.com", AccountRules.EmailKey(" Ann@Example.COM "));
        Assert.Null(AccountRules.EmailKey(string.Empty));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Deleting_or_demoting_the_maker_ends_the_key_and_keeps_the_module(bool deleted)
    {
        var modules = new AddedModuleStore(_database, _time, new AddedModuleStoreTests.KeptAudit());
        var tokens = new AccessTokens(_database, _time);
        UserRecord root = _accounts.CreateFirstAdmin("Root", "sim-admin-1")!;
        UserRecord ann = MakeUser("Ann", Role.Admin);
        (AddedModule anns, string annsKey) = modules.Add(ann);
        (AddedModule roots, string rootsKey) = modules.Add(root);
        (AddedModule handedOn, string formerKey) = modules.Add(ann);
        string nextKey = modules.NewKey(handedOn.Number, root);
        modules.Change(anns.Number, module => module with { Rights = TokenRights.Read, Allowed = true, Cameras = ["dune"] });
        (_, string token) = tokens.Create("Door keypad", TokenRights.Read, null, null, ann.Id, "Ann", out _)!.Value;
        void End() => _ = deleted ? _accounts.DeleteUser(ann.Id) : _accounts.UpdateUser(ann.Id, new UserChange(Role: Role.Viewer)) is null;

        // Whichever part cannot be written, nothing is: the maker is an administrator still and both keys are let in.
        foreach (string table in new[] { "added_modules", "access_tokens" })
        {
            Run($"CREATE TRIGGER broken BEFORE UPDATE ON {table} BEGIN SELECT RAISE(ABORT, 'broken'); END;");
            Assert.Throws<SqliteException>(End);
            Run("DROP TRIGGER broken;");
            Assert.Equal(Role.Admin, _accounts.FindUser(ann.Id)!.Role);
            Assert.NotNull(tokens.Verify(token));
            Assert.NotNull(modules.FindByKey(annsKey, _time.GetUtcNow()));
        }

        End();

        Assert.Null(modules.FindByKey(annsKey, _time.GetUtcNow()));
        Assert.Null(tokens.Verify(token));
        AddedModule kept = modules.List().Single(module => module.Number == anns.Number);
        Assert.Equal((deleted ? "maker_deleted" : "maker_demoted", "Ann"), (kept.Key.EndedWhy, kept.Key.MakerName));
        Assert.Equal((TokenRights.Read, true), (kept.Rights, kept.Allowed));
        Assert.Equal(["dune"], kept.Cameras!);

        // A key belongs to who made it, not to who added the module.
        Assert.NotNull(modules.FindByKey(rootsKey, _time.GetUtcNow()));
        Assert.NotNull(modules.FindByKey(nextKey, _time.GetUtcNow()));
        Assert.Null(modules.FindByKey(formerKey, _time.GetUtcNow()));

        // An administrator again brings no key back; a new key goes on with the same module.
        if (!deleted)
        {
            _accounts.UpdateUser(ann.Id, new UserChange(Role: Role.Admin));
            Assert.Null(modules.FindByKey(annsKey, _time.GetUtcNow()));
        }

        var again = modules.FindByKey(modules.NewKey(anns.Number, root), _time.GetUtcNow())!;
        Assert.Equal((anns.Number, TokenRights.Read, null), (again.Number, again.Rights, again.Key.EndedWhy));
        Assert.Equal(3, modules.List().Count);
        Assert.Contains(modules.List(), module => module.Number == roots.Number);
    }

    [Fact]
    public void A_change_that_leaves_an_administrator_one_ends_no_key()
    {
        var modules = new AddedModuleStore(_database, _time, new AddedModuleStoreTests.KeptAudit());
        _accounts.CreateFirstAdmin("Root", "sim-admin-1");
        UserRecord ann = MakeUser("Ann", Role.Admin);
        (_, string key) = modules.Add(ann);

        _accounts.UpdateUser(ann.Id, new UserChange(Name: "Anna"));
        _accounts.UpdateUser(ann.Id, new UserChange(Disabled: true));
        _accounts.UpdateUser(ann.Id, new UserChange(Disabled: false));

        Assert.NotNull(modules.FindByKey(key, _time.GetUtcNow()));
    }
}
