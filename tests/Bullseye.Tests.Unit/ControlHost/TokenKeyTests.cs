using Bullseye.Control.Host.Tokens;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The key of an access token: its form, the checksum that tells a mistyped one, and the hash that is kept of it.</summary>
public sealed class TokenKeyTests
{
    private const string Middle = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_aBcDe";

    /// <summary>A key worked out by hand, so the form cannot change unseen: keys already given out are checked by it.</summary>
    private const string Known = "bse_" + Middle + "7bc129";

    [Fact]
    public void A_new_key_has_its_prefix_length_and_checksum()
    {
        string key = TokenKey.New();

        Assert.Equal(53, TokenKey.Length);
        Assert.Equal(TokenKey.Length, key.Length);
        Assert.Matches("^bse_[A-Za-z0-9_-]{43}[0-9a-f]{6}$", key);
        Assert.True(TokenKey.LooksRight(key));
        Assert.True(TokenKey.LooksRight(Known));
        Assert.NotEqual(key, TokenKey.New());
    }

    [Fact]
    public void One_changed_character_is_seen_without_the_database()
    {
        for (int position = 0; position < Known.Length; position++)
        {
            char[] changed = Known.ToCharArray();
            changed[position] = changed[position] == '3' ? '4' : '3';

            Assert.False(TokenKey.LooksRight(new string(changed)), $"A change at {position} was not seen.");
        }
    }

    [Fact]
    public void A_key_of_the_old_form_is_left_to_the_database()
    {
        Assert.Equal(43, TokenKey.OldLength);
        Assert.True(TokenKey.LooksRight(Middle));

        // An old key is random: one may begin like a new one, and it still works.
        Assert.True(TokenKey.LooksRight("bse_" + Middle[4..]));
    }

    [Fact]
    public void Nothing_else_looks_right()
    {
        Assert.False(TokenKey.LooksRight(null));
        Assert.False(TokenKey.LooksRight(string.Empty));
        Assert.False(TokenKey.LooksRight("bse_"));
        Assert.False(TokenKey.LooksRight(Known[..^1]));
        Assert.False(TokenKey.LooksRight(Known + "0"));
        Assert.False(TokenKey.LooksRight(" " + Middle));
    }

    [Fact]
    public void The_hash_is_over_the_whole_key_whatever_its_form()
    {
        Assert.Equal("7cd2005c981dd676688efad3a8f48caac85fde3b35291cb83d8fb801d664d716", Convert.ToHexStringLower(TokenKey.Hash(Known)));
        Assert.Equal("57717b93c3a8a76e43c1d0404abe244b543f07741a326ed056c363e6e89522f5", Convert.ToHexStringLower(TokenKey.Hash(Middle)));
    }
}
