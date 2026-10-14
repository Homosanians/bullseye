using System.Diagnostics.Metrics;
using System.Net;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SignInServiceTests : IDisposable
{
    private const int Cheap = 1_000;
    private const string Password = "a-password-nobody-else-uses";
    private const string Checks = "bullseye.control.accounts.password_checks";
    private const string Attempts = "bullseye.control.sign_in.attempts";

    private static readonly IPAddress Attacker = IPAddress.Parse("192.0.2.66");
    private static readonly IPAddress Owner = IPAddress.Parse("192.0.2.10");
    private static readonly TimeSpan ShortWait = TimeSpan.FromMilliseconds(5);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly MeterReadings _measured;
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;
    private readonly SignInService _signIn;
    private readonly UserRecord _admin;

    public SignInServiceTests()
    {
        _measured = new MeterReadings(_meter);
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, Cheap);

        // No wait for a check at all: a test here makes one attempt at a time, so a check is always
        // free; and were one ever not given back, the tests fail at once. (Even a few milliseconds
        // of wait add up to minutes over the fourteen thousand attempts of the guesser tests.)
        _signIn = new SignInService(_accounts, new SignInThrottle(_time), _meter, SignInService.MaxConcurrentChecks, TimeSpan.Zero);
        _admin = _accounts.CreateFirstAdmin("Admin", Password)!;
    }

    /// <summary>One attempt, by the blocking path or by the awaited one: the two must not differ.</summary>
    private static SignInResult Try(SignInService service, bool awaited, string? name, string? password, IPAddress? source, string? browserToken = null) =>
        awaited
            ? service.SignInAsync(name, password, source, browserToken).GetAwaiter().GetResult()
            : service.SignIn(name, password, source, browserToken);

    public void Dispose()
    {
        _signIn.Dispose();
        _measured.Dispose();
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private long Sessions()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sessions;";
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>A second user, which no route can make in Phase 1: straight into the table.</summary>
    private void AddUser(string name, string password)
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO users (id, name, name_key, password_hash, role, created_ms) VALUES ($id, $name, $key, $hash, 'Admin', 0);";
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$key", AccountRules.NameKey(name)!);
        command.Parameters.AddWithValue("$hash", PasswordHasher.Hash(password, Cheap));
        command.ExecuteNonQuery();
    }

    private SignInOutcome Guess(IPAddress? source, string? browserToken = null, string name = "admin") =>
        _signIn.SignIn(name, "guess-number-one", source, browserToken).Outcome;

    [Fact]
    public void The_right_name_and_password_open_a_session_and_a_wrong_one_opens_none()
    {
        SignInResult wrong = _signIn.SignIn("admin", "not-the-password", Owner);
        SignInResult nobody = _signIn.SignIn("nobody", Password, Owner);
        SignInResult empty = _signIn.SignIn(null, null, Owner);
        SignInResult notText = _signIn.SignIn("ad\uD800min", "\uDC00" + Password, Owner);

        Assert.Equal(SignInOutcome.Refused, wrong.Outcome);
        Assert.Equal(SignInOutcome.Refused, nobody.Outcome);
        Assert.Equal(SignInOutcome.Refused, empty.Outcome);
        Assert.Equal(SignInOutcome.Refused, notText.Outcome);
        Assert.Null(wrong.SessionToken);
        Assert.Null(wrong.BrowserToken);
        Assert.Null(wrong.User);
        Assert.Equal(0, Sessions());

        SignInResult right = _signIn.SignIn(" ADMIN ", Password, Owner);

        Assert.Equal(SignInOutcome.SignedIn, right.Outcome);
        Assert.Equal(_admin, right.User);
        Assert.Equal(0, right.RetryAfterSeconds);
        Assert.Equal(_admin, _accounts.FindSession(right.SessionToken));
        Assert.Matches("^[A-Za-z0-9_-]{43}$", right.BrowserToken!);
        Assert.NotEqual(right.SessionToken, right.BrowserToken);
        Assert.Null(_accounts.FindSession(right.BrowserToken));
        Assert.DoesNotContain(right.SessionToken!, right.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(right.BrowserToken!, right.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_right_password_ten_times_in_a_row_from_one_address_signs_in_ten_times()
    {
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(SignInOutcome.SignedIn, _signIn.SignIn("admin", Password, Owner).Outcome);
        }
    }

    [Fact]
    public void A_right_password_forgets_the_slips_before_it_so_four_more_are_free_again()
    {
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay - 1; i++)
            {
                Assert.Equal(SignInOutcome.Refused, Guess(Owner));
            }

            Assert.Equal(SignInOutcome.SignedIn, _signIn.SignIn("admin", Password, Owner).Outcome);
        }
    }

    [Fact]
    public void An_attacker_who_guesses_all_day_is_refused_and_the_admin_signs_in_from_another_address()
    {
        for (int minute = 0; minute < 24 * 60; minute++)
        {
            Assert.NotEqual(SignInOutcome.SignedIn, Guess(Attacker));
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        // The attacker is waiting, and would be even with the right password.
        SignInResult attacker = _signIn.SignIn("admin", Password, Attacker);
        Assert.Equal(SignInOutcome.TooManyAttempts, attacker.Outcome);
        Assert.InRange(attacker.RetryAfterSeconds, 1, (int)SignInThrottle.MaxDelay.TotalSeconds);
        Assert.Null(attacker.SessionToken);

        // The admin, from an address that has not failed, is not.
        Assert.Equal(SignInOutcome.SignedIn, _signIn.SignIn("admin", Password, Owner).Outcome);

        // Nor after a slip of the finger.
        Assert.Equal(SignInOutcome.Refused, _signIn.SignIn("admin", Password + "x", IPAddress.Parse("192.0.2.11")).Outcome);
        _time.Advance(SignInThrottle.FirstDelay);
        Assert.Equal(SignInOutcome.SignedIn, _signIn.SignIn("admin", Password, IPAddress.Parse("192.0.2.11")).Outcome);
    }

    [Theory]
    [InlineData("2001:db8:1:2::66", "2001:db8:1:2::10")]
    [InlineData("fe80::66", "fe80::10")]
    [InlineData("192.0.2.1", "192.0.2.1")]
    public void A_guesser_on_the_owner_s_own_source_retrying_each_second_for_hours_does_not_keep_a_known_browser_out(string guesser, string owner)
    {
        IPAddress guesserAddress = IPAddress.Parse(guesser);
        IPAddress ownerAddress = IPAddress.Parse(owner);

        // The owner signed in from this browser once, before the guessing began.
        string browser = _signIn.SignIn("admin", Password, ownerAddress).BrowserToken!;
        int refusedWithoutIt = 0;

        for (int second = 0; second < 4 * 3600; second++)
        {
            Guess(guesserAddress);
            if (second >= 3600 && second % 600 == 0)
            {
                // A browser that never signed in is kept waiting by the guesser, with the right password too...
                if (_signIn.SignIn("admin", Password, ownerAddress).Outcome == SignInOutcome.TooManyAttempts)
                {
                    refusedWithoutIt++;
                }

                // ...and the owner's browser gets in, every time, and keeps its token.
                SignInResult known = _signIn.SignIn("admin", Password, ownerAddress, browser);
                Assert.Equal(SignInOutcome.SignedIn, known.Outcome);
                Assert.Equal(browser, known.BrowserToken);
            }

            _time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(18, refusedWithoutIt);
    }

    [Fact]
    public void A_known_browser_gets_in_after_its_own_slip_while_its_source_waits()
    {
        string browser = _signIn.SignIn("admin", Password, Owner).BrowserToken!;
        while (Guess(Owner) != SignInOutcome.TooManyAttempts)
        {
        }

        Assert.Equal(SignInOutcome.Refused, Guess(Owner, browser));
        Assert.Equal(SignInOutcome.SignedIn, _signIn.SignIn("admin", Password, Owner, browser).Outcome);
        Assert.Equal(SignInOutcome.TooManyAttempts, _signIn.SignIn("admin", Password, Owner).Outcome);
    }

    [Fact]
    public void A_token_gives_no_more_guesses_than_a_source_does_wherever_it_is_used_from()
    {
        string browser = _signIn.SignIn("admin", Password, Owner).BrowserToken!;
        int address = 0;
        IPAddress Next() => new([198, 51, 100, (byte)address++]);

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.Equal(SignInOutcome.Refused, Guess(Next(), browser));
        }

        int[] waits = [30, 60, 120, 240, 480, 900, 900];
        foreach (int seconds in waits)
        {
            SignInResult refused = _signIn.SignIn("admin", Password, Next(), browser);
            Assert.Equal(SignInOutcome.TooManyAttempts, refused.Outcome);
            Assert.Equal(seconds, refused.RetryAfterSeconds);
            _time.Advance(TimeSpan.FromSeconds(seconds));
            Assert.Equal(SignInOutcome.Refused, Guess(Next(), browser));
        }
    }

    [Fact]
    public void A_token_that_is_invented_or_another_user_s_is_the_same_as_none()
    {
        AddUser("Guest", "the-guest-s-password");
        string guestBrowser = _signIn.SignIn("guest", "the-guest-s-password", Attacker).BrowserToken!;
        string invented = new('x', 43);
        Assert.NotNull(_accounts.KnownBrowserKey(guestBrowser, "guest"));
        Assert.Null(_accounts.KnownBrowserKey(guestBrowser, "admin"));
        Assert.Null(_accounts.KnownBrowserKey(invented, "admin"));
        Assert.Null(_accounts.KnownBrowserKey(null, "admin"));
        Assert.Null(_accounts.KnownBrowserKey(guestBrowser, "ad\uD800min"));

        // Five failures for the admin's name from one address, whatever token rides along: the same count.
        string?[] tokens = [guestBrowser, invented, null, guestBrowser, invented];
        foreach (string? token in tokens)
        {
            Assert.Equal(SignInOutcome.Refused, Guess(Attacker, token));
        }

        Assert.Equal(SignInOutcome.TooManyAttempts, Guess(Attacker, guestBrowser));
        Assert.Equal(SignInOutcome.TooManyAttempts, Guess(Attacker, invented));
        Assert.Equal(SignInOutcome.TooManyAttempts, Guess(Attacker));

        // A sign-in with another user's token gets a token of its own and leaves the other's alone.
        SignInResult admin = _signIn.SignIn("admin", Password, Owner, guestBrowser);
        Assert.Equal(SignInOutcome.SignedIn, admin.Outcome);
        Assert.NotEqual(guestBrowser, admin.BrowserToken);
        Assert.NotNull(_accounts.KnownBrowserKey(admin.BrowserToken, "admin"));
        Assert.NotNull(_accounts.KnownBrowserKey(guestBrowser, "guest"));
    }

    [Fact]
    public void A_throttled_attempt_does_not_run_the_password_hash()
    {
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.Equal(SignInOutcome.Refused, Guess(Attacker));
        }

        long before = _measured.Sum(Checks);
        Assert.Equal(SignInThrottle.PairFailuresBeforeDelay, before);

        for (int i = 0; i < 200; i++)
        {
            SignInResult refused = _signIn.SignIn("admin", Password, Attacker);
            Assert.Equal(SignInOutcome.TooManyAttempts, refused.Outcome);
            Assert.Equal(30, refused.RetryAfterSeconds);
        }

        Assert.Equal(before, _measured.Sum(Checks));
        Assert.Equal(0, Sessions());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void When_every_password_check_is_busy_an_attempt_is_turned_away_for_a_second_uncounted_and_a_known_browser_is_not(bool awaited)
    {
        var throttle = new SignInThrottle(_time);
        using var busy = new SignInService(_accounts, throttle, _meter, concurrentChecks: 2, ShortWait);
        string browser = Try(busy, awaited, "admin", Password, Owner).BrowserToken!;
        Assert.True(busy.TryOccupyCheck());
        Assert.True(busy.TryOccupyCheck());
        Assert.False(busy.TryOccupyCheck());
        long checks = _measured.Sum(Checks);

        // Far more than the free failures: none of them is counted against the source.
        for (int i = 0; i < 30; i++)
        {
            SignInResult turnedAway = Try(busy, awaited, "admin", i % 2 == 0 ? Password : "guess-number-one", Attacker);
            Assert.Equal(SignInOutcome.TooManyAttempts, turnedAway.Outcome);
            Assert.Equal(1, turnedAway.RetryAfterSeconds);
            Assert.Null(turnedAway.SessionToken);
        }

        Assert.Equal(checks, _measured.Sum(Checks));
        Assert.Equal(30, _measured.Sum(Attempts, "outcome", "busy"));
        Assert.Equal(0, _measured.Sum(Attempts, "outcome", "throttled"));
        Assert.Equal(0, throttle.TrackedEntries);

        Assert.Equal(SignInOutcome.SignedIn, Try(busy, awaited, "admin", Password, Attacker, browser).Outcome);
        Assert.Equal(SignInOutcome.Refused, Try(busy, awaited, "admin", "guess-number-one", Attacker, browser).Outcome);
        Assert.Equal(checks + 2, _measured.Sum(Checks));

        // With a check free again, the source is where it was: all its free failures left.
        busy.ReleaseCheck();
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.Equal(SignInOutcome.Refused, Try(busy, awaited, "admin", "guess-number-one", Attacker).Outcome);
        }

        Assert.Equal(30, Try(busy, awaited, "admin", Password, Attacker).RetryAfterSeconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void With_one_check_at_a_time_each_attempt_gives_its_check_back_whatever_came_of_it(bool awaited)
    {
        using var single = new SignInService(_accounts, new SignInThrottle(_time), _meter, concurrentChecks: 1, ShortWait);

        // Were the check not given back, the second of these would be turned away as busy.
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(SignInOutcome.Refused, Try(single, awaited, "admin", "guess-number-one", Attacker).Outcome);
        }

        Assert.Equal(SignInOutcome.SignedIn, Try(single, awaited, "admin", Password, Owner).Outcome);
        Assert.Equal(SignInOutcome.SignedIn, Try(single, awaited, "admin", Password, Owner).Outcome);
        Assert.True(single.TryOccupyCheck());
        Assert.False(single.TryOccupyCheck());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Both_paths_sign_in_refuse_and_throttle_alike(bool awaited)
    {
        SignInResult right = Try(_signIn, awaited, " ADMIN ", Password, Owner);
        Assert.Equal(SignInOutcome.SignedIn, right.Outcome);
        Assert.Equal(_admin, _accounts.FindSession(right.SessionToken));
        Assert.NotNull(_accounts.KnownBrowserKey(right.BrowserToken, "admin"));

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            SignInResult wrong = Try(_signIn, awaited, "admin", "guess-number-one", Attacker);
            Assert.Equal(SignInOutcome.Refused, wrong.Outcome);
            Assert.Null(wrong.SessionToken);
        }

        SignInResult waiting = Try(_signIn, awaited, "admin", Password, Attacker);
        Assert.Equal(SignInOutcome.TooManyAttempts, waiting.Outcome);
        Assert.Equal(30, waiting.RetryAfterSeconds);

        // The known browser, on that waiting source, gets in and keeps its token.
        SignInResult known = Try(_signIn, awaited, "admin", Password, Attacker, right.BrowserToken);
        Assert.Equal(SignInOutcome.SignedIn, known.Outcome);
        Assert.Equal(right.BrowserToken, known.BrowserToken);
        Assert.Equal(SignInOutcome.Refused, Try(_signIn, awaited, null, null, Owner).Outcome);
        Assert.Equal(SignInOutcome.Refused, Try(_signIn, awaited, "ad\uD800min", "\uDC00" + Password, Owner).Outcome);
    }

    [Fact]
    public async Task An_awaited_attempt_waits_for_a_check_without_a_thread_and_goes_on_when_one_is_free()
    {
        using var slow = new SignInService(_accounts, new SignInThrottle(_time), _meter, concurrentChecks: 1, TimeSpan.FromSeconds(30));
        Assert.True(slow.TryOccupyCheck());

        Task<SignInResult> waiting = slow.SignInAsync("admin", Password, Owner);

        // The call came back to this thread with the attempt still waiting.
        Assert.False(waiting.IsCompleted);
        slow.ReleaseCheck();
        SignInResult result = await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(SignInOutcome.SignedIn, result.Outcome);
        Assert.True(slow.TryOccupyCheck());
    }

    [Fact]
    public async Task An_awaited_attempt_cancelled_while_it_waits_is_taken_back_uncounted()
    {
        var throttle = new SignInThrottle(_time);
        using var slow = new SignInService(_accounts, throttle, _meter, concurrentChecks: 1, TimeSpan.FromSeconds(30));
        using var gone = new CancellationTokenSource();
        Assert.True(slow.TryOccupyCheck());
        long checks = _measured.Sum(Checks);

        Task<SignInResult> waiting = slow.SignInAsync("admin", "guess-number-one", Attacker, null, gone.Token);
        Assert.Equal(3, throttle.TrackedEntries);
        await gone.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, throttle.TrackedEntries);
        Assert.Equal(checks, _measured.Sum(Checks));
    }

    [Fact]
    public void A_check_that_ends_after_the_service_was_disposed_does_not_throw()
    {
        var late = new SignInService(_accounts, new SignInThrottle(_time), _meter, concurrentChecks: 1, ShortWait);
        Assert.True(late.TryOccupyCheck());
        late.Dispose();

        // What a request that outlived the shutdown does when its check ends: it gives its place back to nothing.
        SignInResult result = late.FinishCheck("admin", Password, Owner);

        Assert.Equal(SignInOutcome.SignedIn, result.Outcome);
    }

    [Fact]
    public void Half_the_processors_and_at_least_one_check_passwords_at_once_and_the_wait_for_one_is_short()
    {
        Assert.Equal(Math.Max(1, Environment.ProcessorCount / 2), SignInService.MaxConcurrentChecks);
        Assert.Equal(TimeSpan.FromMilliseconds(500), SignInService.QueueWait);
    }

    [Fact]
    public void Sign_ins_are_counted_by_outcome_and_no_measurement_names_a_user_or_an_address()
    {
        _signIn.SignIn("admin", Password, Owner);
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay + 2; i++)
        {
            Guess(Attacker);
        }

        Assert.Equal(1, _measured.Sum(Attempts, "outcome", "signed_in"));
        Assert.Equal(SignInThrottle.PairFailuresBeforeDelay, _measured.Sum(Attempts, "outcome", "refused"));
        Assert.Equal(2, _measured.Sum(Attempts, "outcome", "throttled"));
        Assert.Equal(1, _measured.Sum("bullseye.control.sessions.opened"));
        Assert.Equal(1 + SignInThrottle.PairFailuresBeforeDelay, _measured.Count("bullseye.control.accounts.password_check.duration"));
        Assert.All(_measured.Tags, tag =>
        {
            Assert.True(tag.Key is "outcome" or "reason", tag.Key);
            string text = Assert.IsType<string>(tag.Value);
            Assert.DoesNotContain("admin", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("192.0.2", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Ended_sessions_are_counted_by_reason()
    {
        string first = _accounts.OpenSession(_admin.Id);
        string second = _accounts.OpenSession(_admin.Id);
        _accounts.CloseSession(first);
        _accounts.ChangePassword(_admin.Id, Password + "-2", null);
        _accounts.OpenSession(_admin.Id);
        _time.Advance(AccountStore.SessionIdleLimit);
        _accounts.OpenSession(_admin.Id);

        Assert.Null(_accounts.FindSession(second));
        Assert.Equal(1, _measured.Sum("bullseye.control.sessions.ended", "reason", "signed_out"));
        Assert.Equal(1, _measured.Sum("bullseye.control.sessions.ended", "reason", "password_changed"));
        Assert.Equal(1, _measured.Sum("bullseye.control.sessions.ended", "reason", "expired"));
        Assert.Equal(0, _measured.Sum("bullseye.control.sessions.ended", "reason", "limit"));
    }

    [Theory]
    [InlineData(null, null, FirstAdminOutcome.NotAsked)]
    [InlineData("", "", FirstAdminOutcome.NotAsked)]
    [InlineData("root", "a-password-of-the-install", FirstAdminOutcome.AccountExists)]
    [InlineData("root", "short", FirstAdminOutcome.AccountExists)]
    public void The_environment_makes_no_second_account(string? user, string? password, FirstAdminOutcome expected)
    {
        FirstAdminResult result = FirstAdminFromEnvironment.Apply(_accounts, user, password);

        Assert.Equal(expected, result.Outcome);
        Assert.Null(result.User);
        Assert.Empty(result.Problems);
        Assert.Null(_accounts.Verify("root", "a-password-of-the-install"));
        Assert.NotNull(_accounts.Verify("admin", Password));
    }
}
