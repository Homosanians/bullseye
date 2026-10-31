using Bullseye.Security;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Security;

public sealed class AiIdentityTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void The_token_is_compared_in_constant_time_and_a_wrong_one_is_refused()
    {
        AiIdentity identity = AiIdentity.LoadOrCreate(_directory.Path);
        string token = identity.Token;

        Assert.True(identity.IsAiHost(token));

        // Wrong in the last character, the first, shorter, longer, empty, absent: every one is refused the same way.
        Assert.False(identity.IsAiHost(token[..^1] + (token[^1] == 'A' ? 'B' : 'A')));
        Assert.False(identity.IsAiHost((token[0] == 'A' ? 'B' : 'A') + token[1..]));
        Assert.False(identity.IsAiHost(token[..^1]));
        Assert.False(identity.IsAiHost(token + "A"));
        Assert.False(identity.IsAiHost(string.Empty));
        Assert.False(identity.IsAiHost(null));
    }

    [Fact]
    public void The_key_is_made_once_and_the_same_one_is_loaded_after()
    {
        string first = AiIdentity.LoadOrCreate(_directory.Path).Token;
        string second = AiIdentity.LoadOrCreate(_directory.Path).Token;

        Assert.Equal(first, second);
        Assert.Equal(32, File.ReadAllBytes(Path.Combine(_directory.Path, "ai-host.key")).Length);
    }

    [Fact]
    public void Another_box_has_another_key_that_this_one_refuses()
    {
        using var other = new TempDirectory();

        AiIdentity ours = AiIdentity.LoadOrCreate(_directory.Path);
        AiIdentity theirs = AiIdentity.LoadOrCreate(other.Path);

        Assert.NotEqual(ours.Token, theirs.Token);
        Assert.False(ours.IsAiHost(theirs.Token));
    }

    [Fact]
    public void A_key_file_of_the_wrong_length_is_left_as_it_is_and_refused()
    {
        string path = Path.Combine(_directory.Path, "ai-host.key");
        File.WriteAllBytes(path, new byte[7]);

        Assert.Throws<InvalidDataException>(() => AiIdentity.LoadOrCreate(_directory.Path));
        Assert.Equal(7, File.ReadAllBytes(path).Length);
    }

    [Fact]
    public void The_control_token_is_the_same_for_every_process_that_reads_the_shared_identity_and_differs_between_boxes()
    {
        string path = Path.Combine(_directory.Path, "interprocess.pfx");
        string other = Path.Combine(_directory.Path, "other.pfx");

        string first = SharedIdentity.ControlToken(path, TimeProvider.System);
        string second = SharedIdentity.ControlToken(path, TimeProvider.System);

        Assert.Equal(first, second);
        Assert.Matches("^[0-9a-f]{64}$", first);
        Assert.NotEqual(first, SharedIdentity.ControlToken(other, TimeProvider.System));
    }

    [Fact]
    public void The_ai_host_has_its_own_certificate_made_once_and_its_public_part_beside_it_for_the_control_hosts_pin()
    {
        using var first = AiIdentity.LoadOrCreateCertificate(_directory.Path, TimeProvider.System);
        using var second = AiIdentity.LoadOrCreateCertificate(_directory.Path, TimeProvider.System);
        using var shared = SharedIdentity.LoadOrCreate(Path.Combine(_directory.Path, SharedIdentity.FileName), TimeProvider.System);
        using var pin = AiIdentity.LoadPin(_directory.Path);

        Assert.True(first.HasPrivateKey);
        Assert.True(SharedIdentity.IsSame(first, second));
        Assert.False(SharedIdentity.IsSame(first, shared));
        Assert.NotNull(pin);
        Assert.False(pin.HasPrivateKey);
        Assert.True(SharedIdentity.IsSame(first, pin));
    }

    [Fact]
    public void Without_the_pin_file_there_is_no_ai_host_to_trust()
    {
        Assert.Null(AiIdentity.LoadPin(_directory.Path));
    }
}
