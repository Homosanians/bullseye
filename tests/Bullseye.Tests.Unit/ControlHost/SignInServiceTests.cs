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

    private static readonly IPAddress Attacker = IPAddress.Parse("192.0.2.66");
    private static readonly IPAddress Owner = IPAddress.Parse("192.0.2.10");

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly MeterListener _listener = new();
    private readonly List<(string Instrument, long Value, KeyValuePair<string, object?>[] Tags)> _measured = [];
    private readonly ControlDatabase _database;
    private readonly AccountStore _accounts;
    private readonly SignInService _signIn;
    private readonly UserRecord _admin;

    public SignInServiceTests()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter, _meter))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (_measured)
            {
                _measured.Add((instrument.Name, value, tags.ToArray()));
            }
        });
        _listener.Start();

        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _accounts = new AccountStore(_database, _time, _meter, Cheap);
        _signIn = new SignInService(_accounts, new SignInThrottle(_time), _meter);
        _admin = _accounts.CreateFirstAdmin("Admin", Password)!;
    }

    public void Dispose()
    {
        _listener.Dispose();
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private long Measured(string instrument, string? tag = null, string? value = null)
    {
        lock (_measured)
        {
            return _measured
                .Where(entry => entry.Instrument == instrument)
                .Where(entry => tag is null || entry.Tags.Any(pair => pair.Key == tag && Equals(pair.Value, value)))
                .Sum(entry => entry.Value);
        }
    }

    private long Sessions()
    {
        using SqliteConnection connection = _database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sessions;";
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public void The_right_name_and_password_open_a_session_and_a_wrong_one_opens_none()
    {
        SignInResult wrong = _signIn.SignIn("admin", "not-the-password", Owner);
        SignInResult nobody = _signIn.SignIn("nobody", Password, Owner);
        SignInResult empty = _signIn.SignIn(null, null, Owner);

        Assert.Equal(SignInOutcome.Refused, wrong.Outcome);
        Assert.Equal(SignInOutcome.Refused, nobody.Outcome);
        Assert.Equal(SignInOutcome.Refused, empty.Outcome);
        Assert.Null(wrong.SessionToken);
        Assert.Null(wrong.User);
        Assert.Equal(0, Sessions());

        SignInResult right = _signIn.SignIn(" ADMIN ", Password, Owner);

        Assert.Equal(SignInOutcome.SignedIn, right.Outcome);
        Assert.Equal(_admin, right.User);
        Assert.Equal(0, right.RetryAfterSeconds);
        Assert.Equal(_admin, _accounts.FindSession(right.SessionToken));
        Assert.DoesNotContain(right.SessionToken!, right.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_attacker_who_guesses_all_day_is_refused_and_the_admin_signs_in_from_another_address()
    {
        for (int minute = 0; minute < 24 * 60; minute++)
        {
            Assert.NotEqual(SignInOutcome.SignedIn, _signIn.SignIn("admin", "guess-number-one", Attacker).Outcome);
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

    [Fact]
    public void A_throttled_attempt_does_not_run_the_password_hash()
    {
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.Equal(SignInOutcome.Refused, _signIn.SignIn("admin", "guess-number-one", Attacker).Outcome);
        }

        long before = Measured("bullseye.control.accounts.password_checks");
        Assert.Equal(SignInThrottle.PairFailuresBeforeDelay, before);

        for (int i = 0; i < 200; i++)
        {
            SignInResult refused = _signIn.SignIn("admin", Password, Attacker);
            Assert.Equal(SignInOutcome.TooManyAttempts, refused.Outcome);
            Assert.Equal(30, refused.RetryAfterSeconds);
        }

        Assert.Equal(before, Measured("bullseye.control.accounts.password_checks"));
        Assert.Equal(0, Sessions());
    }

    [Fact]
    public void Sign_ins_are_counted_by_outcome_and_no_measurement_names_a_user_or_an_address()
    {
        _signIn.SignIn("admin", Password, Owner);
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay + 2; i++)
        {
            _signIn.SignIn("admin", "guess-number-one", Attacker);
        }

        Assert.Equal(1, Measured("bullseye.control.sign_in.attempts", "outcome", "signed_in"));
        Assert.Equal(SignInThrottle.PairFailuresBeforeDelay, Measured("bullseye.control.sign_in.attempts", "outcome", "refused"));
        Assert.Equal(2, Measured("bullseye.control.sign_in.attempts", "outcome", "throttled"));
        Assert.Equal(1, Measured("bullseye.control.sessions.opened"));
        lock (_measured)
        {
            Assert.All(_measured.SelectMany(entry => entry.Tags), tag =>
            {
                Assert.True(tag.Key is "outcome" or "reason", tag.Key);
                string text = Assert.IsType<string>(tag.Value);
                Assert.DoesNotContain("admin", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("192.0.2", text, StringComparison.Ordinal);
            });
        }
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
        Assert.Equal(1, Measured("bullseye.control.sessions.ended", "reason", "signed_out"));
        Assert.Equal(1, Measured("bullseye.control.sessions.ended", "reason", "password_changed"));
        Assert.Equal(1, Measured("bullseye.control.sessions.ended", "reason", "expired"));
        Assert.Equal(0, Measured("bullseye.control.sessions.ended", "reason", "limit"));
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
