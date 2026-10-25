using Bullseye.Security;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Security;

public sealed class PeerCredentialsTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void A_struct_ucred_is_read_as_pid_uid_gid()
    {
        byte[] ucred = new byte[PeerCredentials.Size];
        BitConverter.TryWriteBytes(ucred.AsSpan(0, 4), 4242);
        BitConverter.TryWriteBytes(ucred.AsSpan(4, 4), 1000u);
        BitConverter.TryWriteBytes(ucred.AsSpan(8, 4), 1001u);

        Assert.Equal(new PeerCredentials(4242, 1000, 1001), PeerCredentials.Parse(ucred));
    }

    [Fact]
    public void A_short_answer_from_the_kernel_is_refused()
    {
        Assert.Throws<ArgumentException>(() => PeerCredentials.Parse(new byte[8]));
        Assert.Equal(12, PeerCredentials.Size);
    }

    [Fact]
    public void Only_the_expected_user_in_the_expected_process_is_allowed()
    {
        var peer = new PeerCredentials(4242, 1000, 1000);

        Assert.True(PeerCredentials.IsAllowed(peer, 1000, 4242));
        Assert.False(PeerCredentials.IsAllowed(peer, 1000, 4243));
        Assert.False(PeerCredentials.IsAllowed(peer, 0, 4242));
    }

    [Fact]
    public void With_no_expected_process_nobody_is_allowed()
    {
        var peer = new PeerCredentials(0, 0, 0);

        Assert.False(PeerCredentials.IsAllowed(peer, 0, null));
        Assert.False(PeerCredentials.IsAllowed(peer, 0, 0));
        Assert.False(PeerCredentials.IsAllowed(peer, 0, -1));
    }

    [Fact]
    public void The_effective_user_is_the_second_number_of_the_uid_line()
    {
        string[] status = ["Name:\tdotnet", "Uid:\t1000\t1001\t1000\t1000", "Gid:\t1000\t1000\t1000\t1000"];

        Assert.Equal(1001u, PeerCredentials.ParseEffectiveUid(status));
        Assert.Throws<InvalidDataException>(() => PeerCredentials.ParseEffectiveUid(["Name:\tdotnet"]));
    }

    [Fact]
    public void A_pid_file_gives_its_number_and_a_missing_or_bad_one_gives_none()
    {
        string path = Path.Combine(_directory.Path, "control.pid");
        File.WriteAllText(path, "4242\n");

        Assert.Equal(4242, PeerCredentials.ReadPidFile(path));
        File.WriteAllText(path, "not a number");
        Assert.Null(PeerCredentials.ReadPidFile(path));
        File.WriteAllText(path, string.Empty);
        Assert.Null(PeerCredentials.ReadPidFile(path));
        Assert.Null(PeerCredentials.ReadPidFile(Path.Combine(_directory.Path, "none.pid")));
    }

    [Fact]
    public void Off_linux_the_kernel_cannot_be_asked_and_the_call_throws_rather_than_allow()
    {
        if (OperatingSystem.IsLinux())
        {
            return;
        }

        using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);

        Assert.Throws<PlatformNotSupportedException>(() => PeerCredentials.Read(socket));
        Assert.Throws<PlatformNotSupportedException>(() => PeerCredentials.CurrentUid());
    }
}
