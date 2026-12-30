using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>What a token was refused for last is remembered while it is not revoked, and no longer.</summary>
public sealed class RefusedRightsTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Start);
    private readonly Meter _meter = new("Bullseye.Control");
    private readonly ControlDatabase _database;
    private readonly AccessTokens _tokens;
    private readonly RefusedRights _refused;
    private readonly string _admin;

    public RefusedRightsTests()
    {
        _database = ControlDatabase.Open(Path.Combine(_directory.Path, ControlDatabase.FileName));
        _admin = new AccountStore(_database, _time, _meter, 1_000).CreateFirstAdmin("Root", "a-long-enough-password")!.Id;
        _tokens = new AccessTokens(_database, _time);
        _refused = new RefusedRights(_tokens, _time);
    }

    public void Dispose()
    {
        _meter.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private string Make(string name, DateTimeOffset? expires = null) =>
        _tokens.Create(name, TokenRights.Read, null, expires, _admin, "Root", out _)!.Value.Token.Id;

    [Fact]
    public void The_last_right_a_token_lacked_is_told_with_its_time()
    {
        string panel = Make("Wall panel");
        string script = Make("Script");
        Assert.Null(_refused.Of(panel));

        _refused.Note(panel, TokenRights.SeeMode);
        _time.Advance(TimeSpan.FromMinutes(5));
        _refused.Note(panel, TokenRights.SwitchMode);

        Assert.Equal(new RefusedRight(TokenRights.SwitchMode, Start.AddMinutes(5)), _refused.Of(panel));
        Assert.Null(_refused.Of(script));
    }

    [Fact]
    public void A_revoked_tokens_entry_goes_and_the_others_stay()
    {
        string revoked = Make("Wall panel");
        string kept = Make("Script");
        string expired = Make("Old script", Start.AddDays(1));
        foreach (string id in new[] { revoked, kept, expired })
        {
            _refused.Note(id, TokenRights.SeeMode);
        }

        // An expired token is still listed, and may be extended.
        _time.Advance(TimeSpan.FromDays(2));
        _tokens.Revoke(revoked);

        Assert.Null(_refused.Of(revoked));
        Assert.NotNull(_refused.Of(kept));
        Assert.NotNull(_refused.Of(expired));
    }

    [Fact]
    public void A_token_revoked_while_it_is_refused_leaves_nothing_behind()
    {
        string id = Make("Wall panel");
        _tokens.Revoke(id);

        // Its refusal was under way when it was revoked, so no end of a token comes after this.
        _refused.Note(id, TokenRights.SeeMode);
        _refused.Note("no-such-token", TokenRights.SeeMode);

        Assert.Null(_refused.Of(id));
        Assert.Null(_refused.Of("no-such-token"));
    }
}
