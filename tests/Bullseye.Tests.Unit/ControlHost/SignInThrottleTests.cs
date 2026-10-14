using System.Globalization;
using System.Net;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public class SignInThrottleTests
{
    private static readonly IPAddress Attacker = IPAddress.Parse("192.0.2.66");
    private static readonly IPAddress Owner = IPAddress.Parse("192.0.2.10");

    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));
    private readonly SignInThrottle _throttle;

    public SignInThrottleTests() => _throttle = new SignInThrottle(_time);

    /// <summary>A wrong guess: the attempt is let in, or it is not, and nothing says it went well.</summary>
    private SignInAdmission Guess(IPAddress? address, string name) => _throttle.Begin(address, name);

    /// <summary>Wrong guesses until one is refused; the refusal is returned.</summary>
    private SignInAdmission GuessUntilRefused(IPAddress? address, string name)
    {
        for (int i = 0; i < 1_000; i++)
        {
            SignInAdmission admission = Guess(address, name);
            if (!admission.Allowed)
            {
                return admission;
            }
        }

        throw new InvalidOperationException("A thousand guesses were let in.");
    }

    [Fact]
    public void Someone_who_guesses_the_admin_s_password_all_day_does_not_keep_the_admin_out()
    {
        // A whole day of guessing as fast as the throttle lets it, from one address.
        for (int minute = 0; minute < 24 * 60; minute++)
        {
            Guess(Attacker, "admin");
            _time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.False(Guess(Attacker, "admin").Allowed);

        SignInAdmission owner = Guess(Owner, "admin");
        Assert.True(owner.Allowed);
        Assert.Equal(0, owner.RetryAfterSeconds);
        _throttle.Succeeded(Owner, "admin");

        // The owner's next try is let in again; the attacker still waits.
        Assert.True(Guess(Owner, "admin").Allowed);
        Assert.False(Guess(Attacker, "admin").Allowed);
    }

    [Fact]
    public void The_fifth_wrong_guess_for_a_name_from_an_address_starts_a_wait_that_doubles_up_to_fifteen_minutes()
    {
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Attacker, "admin").Allowed);
        }

        int[] expected = [30, 60, 120, 240, 480, 900, 900, 900];
        foreach (int seconds in expected)
        {
            SignInAdmission refused = Guess(Attacker, "admin");
            Assert.False(refused.Allowed);
            Assert.Equal(seconds, refused.RetryAfterSeconds);

            _time.Advance(TimeSpan.FromSeconds(seconds - 1));
            Assert.Equal(new SignInAdmission(false, 1), Guess(Attacker, "admin"));
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.True(Guess(Attacker, "admin").Allowed);
        }

        Assert.Equal(TimeSpan.FromSeconds(30), SignInThrottle.FirstDelay);
        Assert.Equal(TimeSpan.FromMinutes(15), SignInThrottle.MaxDelay);
    }

    [Fact]
    public void The_wait_is_given_in_whole_seconds_rounded_up_and_a_refused_attempt_does_not_lengthen_it()
    {
        GuessUntilRefused(Attacker, "admin");
        _time.Advance(TimeSpan.FromMilliseconds(100));

        for (int i = 0; i < 100; i++)
        {
            Assert.Equal(new SignInAdmission(false, 30), Guess(Attacker, "admin"));
        }

        _time.Advance(TimeSpan.FromMilliseconds(28_950));
        Assert.Equal(new SignInAdmission(false, 1), Guess(Attacker, "admin"));
        _time.Advance(TimeSpan.FromMilliseconds(950));
        Assert.True(Guess(Attacker, "admin").Allowed);
    }

    [Fact]
    public void A_success_forgets_the_failures_for_that_name_from_that_address()
    {
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay - 1; i++)
        {
            Assert.True(Guess(Owner, "admin").Allowed);
        }

        Assert.True(Guess(Owner, "admin").Allowed);
        _throttle.Succeeded(Owner, "admin");

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Owner, "admin").Allowed);
        }

        Assert.False(Guess(Owner, "admin").Allowed);
    }

    [Fact]
    public void Failures_for_a_name_from_a_source_are_remembered_for_a_day_so_pausing_buys_no_free_guesses()
    {
        GuessUntilRefused(Attacker, "admin");

        // Half an hour of silence used to give the five free failures back.
        _time.Advance(TimeSpan.FromMinutes(30));
        Assert.True(Guess(Attacker, "admin").Allowed);
        Assert.Equal(new SignInAdmission(false, 60), Guess(Attacker, "admin"));

        _time.Advance(SignInThrottle.PairMemory - TimeSpan.FromSeconds(1));
        Assert.True(Guess(Attacker, "admin").Allowed);
        Assert.Equal(new SignInAdmission(false, 120), Guess(Attacker, "admin"));

        _time.Advance(SignInThrottle.PairMemory);
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Attacker, "admin").Allowed);
        }

        Assert.Equal(new SignInAdmission(false, 30), Guess(Attacker, "admin"));
        Assert.Equal(TimeSpan.FromHours(24), SignInThrottle.PairMemory);
    }

    [Fact]
    public void Failures_of_a_source_over_all_names_are_forgotten_after_half_an_hour()
    {
        for (int i = 0; i < SignInThrottle.AddressFailuresBeforeDelay - 1; i++)
        {
            Assert.True(Guess(Attacker, "name-" + i.ToString(CultureInfo.InvariantCulture)).Allowed);
        }

        _time.Advance(SignInThrottle.AddressMemory - TimeSpan.FromSeconds(1));
        Assert.True(Guess(Attacker, "one-more").Allowed);
        Assert.Equal(new SignInAdmission(false, 30), Guess(Attacker, "and-another"));

        _time.Advance(SignInThrottle.AddressMemory);
        for (int i = 0; i < SignInThrottle.AddressFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Attacker, "later-" + i.ToString(CultureInfo.InvariantCulture)).Allowed);
        }

        Assert.Equal(TimeSpan.FromMinutes(30), SignInThrottle.AddressMemory);
    }

    [Fact]
    public void A_right_password_from_a_source_past_its_twenty_failures_leaves_nobody_on_that_source_waiting()
    {
        for (int i = 0; i < SignInThrottle.AddressFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Owner, "name-" + (i % 7).ToString(CultureInfo.InvariantCulture)).Allowed);
        }

        Assert.Equal(new SignInAdmission(false, 30), Guess(Owner, "admin"));
        _time.Advance(TimeSpan.FromSeconds(30));

        // The attempt is let in (and arms the next, longer wait), and it is the right password.
        Assert.True(Guess(Owner, "admin").Allowed);
        _throttle.Succeeded(Owner, "admin");

        // A second browser behind the same address must not wait a minute for an attempt that went well.
        Assert.True(Guess(Owner, "admin").Allowed);
    }

    [Fact]
    public void An_attempt_that_was_let_in_and_never_checked_is_taken_back_from_every_count()
    {
        for (int i = 0; i < 50; i++)
        {
            Assert.True(Guess(Attacker, "admin").Allowed);
            _throttle.Withdraw(Attacker, "admin");
        }

        Assert.Equal(0, _throttle.TrackedEntries);

        // Unlike a success, it forgets nothing that was a real failure.
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay - 1; i++)
        {
            Assert.True(Guess(Attacker, "admin").Allowed);
        }

        Assert.True(Guess(Attacker, "admin").Allowed);
        _throttle.Withdraw(Attacker, "admin");
        Assert.True(Guess(Attacker, "admin").Allowed);
        Assert.Equal(new SignInAdmission(false, 30), Guess(Attacker, "admin"));
    }

    [Fact]
    public void A_known_browser_is_counted_apart_from_its_source_with_the_same_numbers()
    {
        const string browser = "0123ABCD";
        GuessUntilRefused(Attacker, "admin");
        for (int i = 0; i < SignInThrottle.AddressFailuresBeforeDelay; i++)
        {
            Guess(Attacker, "name-" + i.ToString(CultureInfo.InvariantCulture));
        }

        Assert.False(Guess(Attacker, "admin").Allowed);
        Assert.False(Guess(Attacker, "a-name-not-tried-yet").Allowed);

        // The browser's lane is open, whatever its source did.
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(_throttle.Begin(Attacker, "admin", browser).Allowed);
        }

        Assert.Equal(new SignInAdmission(false, 30), _throttle.Begin(Attacker, "admin", browser));
        Assert.Equal(new SignInAdmission(false, 30), _throttle.Begin(Owner, " ADMIN ", browser));
        Assert.True(_throttle.Begin(Attacker, "admin", "ANOTHER-BROWSER").Allowed);

        // And what the browser did does not reach a source that has not failed.
        Assert.True(Guess(Owner, "admin").Allowed);

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(_throttle.Begin(Owner, "admin", browser).Allowed);
        _throttle.Succeeded(Owner, "admin", browser);
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(_throttle.Begin(Owner, "admin", browser).Allowed);
        }

        Assert.False(_throttle.Begin(Owner, "admin", browser).Allowed);
    }

    [Fact]
    public void A_name_under_attack_does_not_take_a_known_browser_s_free_failures()
    {
        for (int i = 0; i <= SignInThrottle.NameFailureCeiling; i++)
        {
            Assert.True(Guess(new IPAddress([198, 51, 100, (byte)i]), "admin").Allowed);
        }

        Assert.True(Guess(Owner, "admin").Allowed);
        Assert.False(Guess(Owner, "admin").Allowed);

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(_throttle.Begin(Owner, "admin", "0123ABCD").Allowed);
        }

        Assert.False(_throttle.Begin(Owner, "admin", "0123ABCD").Allowed);
    }

    [Fact]
    public void A_clock_whose_steady_time_is_below_zero_changes_nothing()
    {
        var clock = new SteadyClock { Now = -TimeSpan.FromDays(400).Ticks };
        var throttle = new SignInThrottle(clock);

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay - 1; i++)
        {
            Assert.True(throttle.Begin(Owner, "admin").Allowed);
        }

        Assert.True(throttle.Begin(Owner, "admin").Allowed);
        throttle.Succeeded(Owner, "admin");
        Assert.True(throttle.Begin(Owner, "other").Allowed);
        throttle.Withdraw(Owner, "other");

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(throttle.Begin(Owner, "admin").Allowed);
        }

        Assert.Equal(new SignInAdmission(false, 30), throttle.Begin(Owner, "admin"));
        clock.Now += TimeSpan.FromSeconds(30).Ticks;
        Assert.True(throttle.Begin(Owner, "admin").Allowed);
    }

    [Fact]
    public void A_success_takes_its_attempt_back_from_the_name_s_count_and_the_ceiling_is_past_a_hundred_not_at_it()
    {
        // 99 failures for the name, from 99 addresses.
        for (int i = 0; i < SignInThrottle.NameFailureCeiling - 1; i++)
        {
            Assert.True(Guess(new IPAddress([198, 51, 100, (byte)i]), "admin").Allowed);
        }

        // A right password: counted as the hundredth when let in, and taken back.
        Assert.True(Guess(Owner, "admin").Allowed);
        _throttle.Succeeded(Owner, "admin");

        // The hundredth failure: at the ceiling, not past it, so this address keeps its free failures.
        IPAddress hundredth = IPAddress.Parse("203.0.113.1");
        Assert.True(Guess(hundredth, "admin").Allowed);
        Assert.True(Guess(hundredth, "admin").Allowed);

        // That was the hundred-and-first: past it. The next address waits after its first failure.
        IPAddress late = IPAddress.Parse("203.0.113.2");
        Assert.True(Guess(late, "admin").Allowed);
        Assert.Equal(new SignInAdmission(false, 30), Guess(late, "admin"));
    }

    private sealed class SteadyClock : TimeProvider
    {
        public long Now { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now;
    }

    [Fact]
    public void Names_that_differ_only_by_case_or_outer_spaces_share_one_count()
    {
        string[] spellings = ["Admin", "ADMIN", " admin ", "aDmIn", "admin"];
        foreach (string spelling in spellings)
        {
            Assert.True(Guess(Attacker, spelling).Allowed);
        }

        Assert.False(Guess(Attacker, "admin").Allowed);
        Assert.True(Guess(Attacker, "someone-else").Allowed);
    }

    [Fact]
    public void An_address_that_tries_many_names_is_slowed_for_every_name_after_twenty_failures()
    {
        for (int i = 0; i < SignInThrottle.AddressFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Attacker, "name-" + i.ToString(CultureInfo.InvariantCulture)).Allowed);
        }

        Assert.Equal(new SignInAdmission(false, 30), Guess(Attacker, "a-name-not-tried-yet"));
        Assert.Equal(new SignInAdmission(false, 30), Guess(Attacker, "admin"));
        Assert.True(Guess(Owner, "admin").Allowed);

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(Guess(Attacker, "admin").Allowed);
        Assert.Equal(new SignInAdmission(false, 60), Guess(Attacker, "admin"));
    }

    [Fact]
    public void A_success_takes_back_its_own_attempt_from_the_address_and_no_more()
    {
        for (int i = 0; i < SignInThrottle.AddressFailuresBeforeDelay - 1; i++)
        {
            Assert.True(Guess(Owner, "name-" + i.ToString(CultureInfo.InvariantCulture)).Allowed);
        }

        // The twentieth attempt is the right password: it must not leave the address waiting.
        Assert.True(Guess(Owner, "admin").Allowed);
        _throttle.Succeeded(Owner, "admin");
        Assert.True(Guess(Owner, "admin").Allowed);

        // That last one was wrong, the twentieth failure: now the address waits.
        Assert.False(Guess(Owner, "admin").Allowed);
    }

    [Fact]
    public void IPv6_addresses_of_one_64_bit_network_are_one_source_and_another_network_is_another()
    {
        IPAddress first = IPAddress.Parse("2001:db8:1:2::1");
        IPAddress sameNetwork = IPAddress.Parse("2001:db8:1:2:ffff:ffff:ffff:fffe");
        IPAddress otherNetwork = IPAddress.Parse("2001:db8:1:3::1");

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(i % 2 == 0 ? first : sameNetwork, "admin").Allowed);
        }

        Assert.False(Guess(first, "admin").Allowed);
        Assert.False(Guess(sameNetwork, "admin").Allowed);
        Assert.False(Guess(IPAddress.Parse("2001:db8:1:2::77"), "admin").Allowed);
        Assert.True(Guess(otherNetwork, "admin").Allowed);
        Assert.Equal(SignInThrottle.BucketOf(first), SignInThrottle.BucketOf(sameNetwork));
        Assert.NotEqual(SignInThrottle.BucketOf(first), SignInThrottle.BucketOf(otherNetwork));
    }

    [Fact]
    public void An_IPv4_address_written_as_IPv6_is_that_IPv4_address_and_no_two_IPv4_addresses_share_a_source()
    {
        IPAddress plain = IPAddress.Parse("192.0.2.66");
        IPAddress mapped = IPAddress.Parse("::ffff:192.0.2.66");
        IPAddress mappedNeighbour = IPAddress.Parse("::ffff:192.0.2.67");

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(i % 2 == 0 ? plain : mapped, "admin").Allowed);
        }

        Assert.False(Guess(plain, "admin").Allowed);
        Assert.False(Guess(mapped, "admin").Allowed);
        Assert.True(Guess(mappedNeighbour, "admin").Allowed);
        Assert.True(Guess(IPAddress.Parse("192.0.2.68"), "admin").Allowed);
        Assert.Equal(SignInThrottle.BucketOf(plain), SignInThrottle.BucketOf(mapped));
    }

    [Fact]
    public void Attempts_without_an_address_share_one_source()
    {
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(null, "admin").Allowed);
        }

        Assert.False(Guess(null, "admin").Allowed);
        Assert.True(Guess(Owner, "admin").Allowed);
    }

    [Fact]
    public void Past_a_hundred_failures_for_one_name_an_address_waits_after_its_first_failure_and_its_first_try_is_always_let_in()
    {
        // Under the ceiling an address has its free failures.
        IPAddress early = IPAddress.Parse("198.51.100.250");
        Assert.True(Guess(early, "admin").Allowed);
        Assert.True(Guess(early, "admin").Allowed);

        // Many addresses, a few guesses each: no address reaches a wait of its own.
        int guesses = 2;
        for (int i = 0; guesses < SignInThrottle.NameFailureCeiling; i++)
        {
            IPAddress address = IPAddress.Parse("198.51.100." + i.ToString(CultureInfo.InvariantCulture));
            Assert.True(Guess(address, "admin").Allowed);
            Assert.True(Guess(address, "admin").Allowed);
            guesses += 2;
        }

        // The name is over its ceiling. A new address is still let in at once...
        Assert.True(Guess(Owner, "admin").Allowed);

        // ...and, having failed, waits before its second try instead of having four more.
        Assert.Equal(new SignInAdmission(false, 30), Guess(Owner, "admin"));

        // Another name from a new address is not touched by any of it.
        IPAddress other = IPAddress.Parse("192.0.2.200");
        Assert.True(Guess(other, "someone-else").Allowed);
        Assert.True(Guess(other, "someone-else").Allowed);

        // The right password from an address that has not failed is taken, and takes its attempt back.
        IPAddress clean = IPAddress.Parse("192.0.2.201");
        Assert.True(Guess(clean, "admin").Allowed);
        _throttle.Succeeded(clean, "admin");
        Assert.True(Guess(clean, "admin").Allowed);
    }

    [Fact]
    public void A_flood_of_names_and_addresses_does_not_grow_the_memory_without_bound()
    {
        for (int i = 0; i < 5_000; i++)
        {
            var address = new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);
            Guess(address, "name-" + i.ToString(CultureInfo.InvariantCulture));
            Assert.True(_throttle.TrackedEntries <= SignInThrottle.MaxEntries);
        }

        Assert.InRange(_throttle.TrackedEntries, SignInThrottle.MaxEntries / 2, SignInThrottle.MaxEntries);
        Assert.Equal(10_000, SignInThrottle.MaxEntries);
    }

    [Fact]
    public void A_flood_evicts_the_counts_with_the_fewest_failures_so_a_guesser_s_count_survives_it()
    {
        // Six failures, and the wait after the sixth has run out: an old count that is not waiting.
        GuessUntilRefused(Attacker, "admin");
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.True(Guess(Attacker, "admin").Allowed);
        _time.Advance(TimeSpan.FromSeconds(60));

        Flood();

        // The seventh failure costs the two minutes it should; it is not the first of a new count.
        Assert.True(Guess(Attacker, "admin").Allowed);
        Assert.Equal(new SignInAdmission(false, 120), Guess(Attacker, "admin"));
    }

    [Fact]
    public void A_flood_evicts_counts_that_are_not_waiting_before_one_that_is_however_few_its_failures()
    {
        // A name past its ceiling: the owner's one failure is a wait in force, with a count of one.
        for (int i = 0; i <= SignInThrottle.NameFailureCeiling; i++)
        {
            Assert.True(Guess(new IPAddress([198, 51, 100, (byte)i]), "admin").Allowed);
        }

        Assert.True(Guess(Owner, "admin").Allowed);

        Flood();

        Assert.Equal(new SignInAdmission(false, 30), Guess(Owner, "admin"));
    }

    private void Flood()
    {
        for (int i = 0; i < 5_000; i++)
        {
            var address = new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);
            Guess(address, "name-" + i.ToString(CultureInfo.InvariantCulture));
        }

        Assert.InRange(_throttle.TrackedEntries, SignInThrottle.MaxEntries / 2, SignInThrottle.MaxEntries);
    }

    [Fact]
    public void A_name_of_any_length_takes_a_bounded_place_and_long_names_share_one()
    {
        string huge = new('n', 100_000);
        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Attacker, huge + i.ToString(CultureInfo.InvariantCulture)).Allowed);
        }

        Assert.False(Guess(Attacker, huge).Allowed);
        Assert.InRange(_throttle.TrackedEntries, 1, 3);
        Assert.True(SignInThrottle.NameKeyOf(huge).Length <= 64);
    }

    [Fact]
    public async Task Of_many_attempts_at_the_same_moment_only_the_free_ones_are_let_in()
    {
        using var together = new Barrier(16);
        SignInAdmission[] admissions = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait(TimeSpan.FromSeconds(30));
                return Guess(Attacker, "admin");
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Equal(SignInThrottle.PairFailuresBeforeDelay, admissions.Count(admission => admission.Allowed));
        Assert.All(admissions.Where(admission => !admission.Allowed), admission => Assert.Equal(30, admission.RetryAfterSeconds));
    }
}
