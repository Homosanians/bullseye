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
        Assert.False(PasswordHasher.Verify(new string('a', 1_000_000), hash));
        ArgumentException refused = Assert.Throws<ArgumentException>(() => PasswordHasher.Hash(tooLong, Cheap));
        Assert.DoesNotContain("aaaa", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_limits_are_ten_to_two_hundred_and_fifty_six_characters()
    {
        Assert.Equal(10, PasswordHasher.MinPasswordLength);
        Assert.Equal(256, PasswordHasher.MaxPasswordLength);
    }
}
