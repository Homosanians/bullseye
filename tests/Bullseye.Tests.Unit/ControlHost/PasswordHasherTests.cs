using Bullseye.Control.Host.Store;

namespace Bullseye.Tests.Unit.ControlHost;

public class PasswordHasherTests
{
    /// <summary>What the tests hash at, so that the suite stays fast. One test below hashes at the real cost.</summary>
    private const int Cheap = 1_000;

    [Fact]
    public void A_hash_at_the_real_cost_states_its_algorithm_iterations_salt_and_key()
    {
        string hash = PasswordHasher.Hash("correct horse battery");

        string[] parts = hash.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("pbkdf2-sha256", parts[0]);
        Assert.Equal("600000", parts[1]);
        Assert.Equal(600_000, PasswordHasher.Iterations);
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
        Assert.True(PasswordHasher.Verify("correct horse battery", hash));
        Assert.False(PasswordHasher.NeedsRehash(hash, PasswordHasher.Iterations));
    }

    [Fact]
    public void A_hash_verifies_its_password_and_no_other_and_does_not_hold_it()
    {
        string hash = PasswordHasher.Hash("correct horse battery", Cheap);

        Assert.True(PasswordHasher.Verify("correct horse battery", hash));
        Assert.False(PasswordHasher.Verify("correct horse batterz", hash));
        Assert.False(PasswordHasher.Verify(string.Empty, hash));
        Assert.DoesNotContain("correct", hash, StringComparison.Ordinal);
        Assert.StartsWith("pbkdf2-sha256$1000$", hash, StringComparison.Ordinal);
    }

    [Fact]
    public void The_same_password_hashes_differently_each_time()
    {
        Assert.NotEqual(PasswordHasher.Hash("sim-admin-1", Cheap), PasswordHasher.Hash("sim-admin-1", Cheap));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain-text-password")]
    [InlineData("pbkdf2-sha256$600000$not-base64$also-not")]
    [InlineData("pbkdf2-sha256$0$AAAA$AAAA")]
    [InlineData("pbkdf2-sha256$-5$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$99999999999$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$1000$AAAA$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("pbkdf2-sha256$1000$AAAAAAAAAAAAAAAAAAAAAA==$AAAA")]
    [InlineData("bcrypt$10$AAAA$AAAA")]
    public void Anything_that_is_not_a_hash_verifies_nothing_and_does_not_throw(string? hash)
    {
        Assert.False(PasswordHasher.Verify("anything", hash));
        Assert.False(PasswordHasher.NeedsRehash(hash, PasswordHasher.Iterations));
    }

    [Fact]
    public void A_hash_with_a_longer_salt_or_another_cost_is_still_verified()
    {
        byte[] salt = [.. Enumerable.Range(0, 24).Select(i => (byte)i)];
        byte[] key = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            "sim-admin-1", salt, 777, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        string hash = $"pbkdf2-sha256$777${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";

        Assert.True(PasswordHasher.Verify("sim-admin-1", hash));
        Assert.False(PasswordHasher.Verify("sim-admin-2", hash));
    }

    [Fact]
    public void A_hash_below_the_wanted_cost_needs_rehashing_and_one_at_or_above_it_does_not()
    {
        string hash = PasswordHasher.Hash("sim-admin-1", Cheap);

        Assert.True(PasswordHasher.NeedsRehash(hash, Cheap + 1));
        Assert.False(PasswordHasher.NeedsRehash(hash, Cheap));
        Assert.False(PasswordHasher.NeedsRehash(hash, Cheap - 1));
    }

    [Fact]
    public void A_password_longer_than_the_maximum_is_not_hashed_and_never_verifies()
    {
        string longest = new('a', PasswordHasher.MaxPasswordLength);
        string tooLong = longest + "a";
        string hash = PasswordHasher.Hash(longest, Cheap);

        Assert.True(PasswordHasher.Verify(longest, hash));
        Assert.False(PasswordHasher.Verify(tooLong, hash));
        Assert.False(PasswordHasher.Verify(new string('a', 100_000), hash));
        ArgumentException refused = Assert.Throws<ArgumentException>(() => PasswordHasher.Hash(tooLong, Cheap));
        Assert.DoesNotContain("aaaa", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_password_is_the_same_however_its_accents_and_wide_letters_were_typed_and_case_still_counts()
    {
        string hash = PasswordHasher.Hash("passéword-１", Cheap);

        Assert.True(PasswordHasher.Verify("passéword-1", hash));
        Assert.True(PasswordHasher.Verify("passéword-1", hash));
        Assert.False(PasswordHasher.Verify("password-1", hash));
        Assert.False(PasswordHasher.Verify("Passéword-1", hash));
        Assert.True(PasswordHasher.TryPrepare("é", out string prepared));
        Assert.Equal("é", prepared);
    }

    [Fact]
    public void The_maximum_counts_the_normalised_form_and_a_text_far_past_it_is_not_normalised_at_all()
    {
        // 256 letters, each typed as a letter and its accent: 512 code units, 256 after normalisation.
        string decomposed = string.Concat(Enumerable.Repeat("é", PasswordHasher.MaxPasswordLength));
        string hash = PasswordHasher.Hash(decomposed, Cheap);

        Assert.True(PasswordHasher.Verify(new string('é', PasswordHasher.MaxPasswordLength), hash));
        Assert.False(PasswordHasher.TryPrepare(decomposed + "é", out _));
        Assert.False(PasswordHasher.TryPrepare(string.Concat(Enumerable.Repeat("é", 513)), out _));
        Assert.False(PasswordHasher.TryPrepare(null, out _));
    }

    [Fact]
    public void A_password_with_half_a_surrogate_pair_is_not_hashed_and_a_check_of_it_runs_the_hash_and_refuses_without_throwing()
    {
        string hash = PasswordHasher.Hash("sim-admin-1", Cheap);

        Assert.False(PasswordHasher.Verify("\uD800abcdefghij", hash, out int ran));
        Assert.Equal(Cheap, ran);
        Assert.False(PasswordHasher.Verify("sim-admin-1\uDC00", hash));
        Assert.Throws<ArgumentException>(() => PasswordHasher.Hash("abc\uD800defghij", Cheap));
        Assert.True(PasswordHasher.Verify("sim-admin-😀", PasswordHasher.Hash("sim-admin-😀", Cheap)));
    }

    [Fact]
    public void A_check_says_how_many_iterations_it_ran_and_a_text_that_is_no_hash_runs_none()
    {
        Assert.True(PasswordHasher.Verify("sim-admin-1", PasswordHasher.Hash("sim-admin-1", Cheap), out int right));
        Assert.False(PasswordHasher.Verify("sim-admin-2", PasswordHasher.Hash("sim-admin-1", Cheap + 7), out int wrong));
        Assert.False(PasswordHasher.Verify("sim-admin-1", "not-a-hash", out int none));

        Assert.Equal((Cheap, Cheap + 7, 0), (right, wrong, none));
        Assert.True(PasswordHasher.IsReadable(PasswordHasher.Hash("sim-admin-1", Cheap)));
        Assert.False(PasswordHasher.IsReadable("not-a-hash"));
        Assert.False(PasswordHasher.IsReadable(null));
    }

    [Fact]
    public void The_limits_are_ten_to_two_hundred_and_fifty_six_characters()
    {
        Assert.Equal(10, PasswordHasher.MinPasswordLength);
        Assert.Equal(256, PasswordHasher.MaxPasswordLength);
    }
}
