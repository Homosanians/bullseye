using System.Security.Cryptography;
using Bullseye.Media.Host;
using Bullseye.Security;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>The media core's check of the AI host's token (D21): read from the AI host's key file, and read again when it changes.</summary>
public sealed class AiTokenCheckTests : IDisposable
{
    private readonly TempDirectory _keys = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 10, 26, 8, 0, 0, TimeSpan.Zero));
    private readonly FeedHealth _health = new();
    private readonly RecordedLog _log = new();

    public void Dispose() => _keys.Dispose();

    [Fact]
    public void A_replaced_key_is_taken_up_without_a_restart_and_the_old_token_is_refused()
    {
        string first = WriteKey();
        var check = new AiTokenCheck(_keys.Path, _time, _health, _log);
        check.LookNow();
        Assert.True(check.IsAiHost(first));

        // Restored from a backup, or made again after it was removed: the next token that does not match reads the file again.
        string second = WriteKey();
        Assert.True(check.IsAiHost(second));
        Assert.False(check.IsAiHost(first));

        // Read again at most every few seconds: a third key within that is refused, and taken up after it.
        string third = WriteKey();
        Assert.False(check.IsAiHost(third));
        _time.Advance(AiTokenCheck.RetryEvery);
        Assert.True(check.IsAiHost(third));
        Assert.Null(_health.KeyProblem);
    }

    [Fact]
    public void A_key_that_appears_later_is_taken_up_and_one_that_cannot_be_used_is_said_in_the_status()
    {
        var check = new AiTokenCheck(_keys.Path, _time, _health, _log);
        check.LookNow();
        Assert.Null(_health.KeyProblem);

        string made = WriteKey();
        Assert.True(check.IsAiHost(made));

        File.WriteAllBytes(Path.Combine(_keys.Path, AiIdentity.FileName), new byte[7]);
        _time.Advance(AiTokenCheck.RetryEvery);
        Assert.False(check.IsAiHost("not the key"));
        Assert.False(check.IsAiHost(made));
        Assert.Contains("holds 7 bytes", _health.KeyProblem, StringComparison.Ordinal);
        Assert.Single(_log.At(Microsoft.Extensions.Logging.LogLevel.Error));
    }

    private string WriteKey()
    {
        byte[] key = RandomNumberGenerator.GetBytes(AiIdentity.KeyLength);
        File.WriteAllBytes(Path.Combine(_keys.Path, AiIdentity.FileName), key);
        return Convert.ToBase64String(key);
    }
}
