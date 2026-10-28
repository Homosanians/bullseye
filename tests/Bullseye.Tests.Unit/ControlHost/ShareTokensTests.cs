using System.Security.Cryptography;
using Bullseye.Control.Host.Sharing;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class ShareTokensTests
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

    [Fact]
    public void A_token_round_trips_and_one_changed_character_is_refused()
    {
        var tokens = new ShareTokens(RandomNumberGenerator.GetBytes(32));
        byte[] id = RandomNumberGenerator.GetBytes(16);

        string token = tokens.Issue(id);

        Assert.Equal(ShareTokens.Length, token.Length);
        Assert.True(tokens.TryRead(token, out byte[] read));
        Assert.Equal(id, read);

        // Every other character at every place, the last one's spare bits included, is another token and refused.
        for (int place = 0; place < token.Length; place++)
        {
            foreach (char other in Alphabet.Where(letter => letter != token[place]))
            {
                string changed = string.Concat(token.AsSpan(0, place), other.ToString(), token.AsSpan(place + 1));
                Assert.False(tokens.TryRead(changed, out byte[] none), $"a token changed at {place} to {other} was taken");
                Assert.Empty(none);
            }
        }

        Assert.False(tokens.TryRead(null, out _));
        Assert.False(tokens.TryRead(string.Empty, out _));
        Assert.False(tokens.TryRead(token + "A", out _));
        Assert.False(tokens.TryRead(token[..^1], out _));
        Assert.False(tokens.TryRead(token[..^1] + "=", out _));
        Assert.False(new ShareTokens(RandomNumberGenerator.GetBytes(32)).TryRead(token, out _));
    }
}
