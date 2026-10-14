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
    public void Failures_are_forgotten_half_an_hour_after_the_last_one()
    {
        GuessUntilRefused(Attacker, "admin");
        Assert.True(_throttle.TrackedEntries > 0);

        _time.Advance(SignInThrottle.Memory);

        for (int i = 0; i < SignInThrottle.PairFailuresBeforeDelay; i++)
        {
            Assert.True(Guess(Attacker, "admin").Allowed);
        }

        Assert.Equal(TimeSpan.FromMinutes(30), SignInThrottle.Memory);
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
        for (int i = 0; i < 50_000; i++)
        {
            var address = new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);
            Guess(address, "name-" + i.ToString(CultureInfo.InvariantCulture));
            Assert.True(_throttle.TrackedEntries <= SignInThrottle.MaxEntries);
        }

        Assert.InRange(_throttle.TrackedEntries, SignInThrottle.MaxEntries / 2, SignInThrottle.MaxEntries);
        Assert.Equal(10_000, SignInThrottle.MaxEntries);
    }

    [Fact]
    public void A_flood_evicts_the_entries_with_the_fewest_failures_so_a_wait_in_force_survives_it()
    {
        GuessUntilRefused(Attacker, "admin");

        for (int i = 0; i < 50_000; i++)
        {
            var address = new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);
            Guess(address, "name-" + i.ToString(CultureInfo.InvariantCulture));
        }

        Assert.False(Guess(Attacker, "admin").Allowed);
    }

    [Fact]
    public void A_name_of_any_length_takes_a_bounded_place_and_long_names_share_one()
    {
        string huge = new('n', 1_000_000);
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
        using var together = new Barrier(32);
        SignInAdmission[] admissions = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Factory.StartNew(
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
