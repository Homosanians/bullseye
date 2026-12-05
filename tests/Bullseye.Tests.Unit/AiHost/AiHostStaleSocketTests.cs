using System.Net.Sockets;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Security;
using Microsoft.AspNetCore.Builder;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// What the AI host finds at its socket's path before it listens. A socket node an earlier host left when it ended uncleanly
/// (killed, out of memory, stopped past its timeout) is removed, or the host could never listen again. Nothing else is: not a
/// socket another host still listens on, not a regular file, not a directory, and nothing but the one path. Linux behaviour,
/// run where the machine can connect a Unix socket (the CI's Linux).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class AiHostStaleSocketTests : IDisposable
{
    private static readonly PeerCredentials Control = new(Environment.ProcessId, 1000, 1000);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bl-" + Guid.NewGuid().ToString("N")[..8]);

    private string Run => Path.Combine(_root, "run");

    private string SocketPath => Path.Combine(Run, "ai.sock");

    [LinuxSocketFact]
    public async Task A_socket_nobody_listens_on_is_removed_and_the_host_listens()
    {
        AiLinkRig.LeaveStaleSocket(SocketPath);
        Assert.Equal(SocketError.ConnectionRefused, ConnectError(SocketPath));

        WebApplication app = AiComposition.Build(Options(), console: TextWriter.Null);
        await using (app)
        {
            Assert.False(File.Exists(SocketPath));

            await app.StartAsync();
            Assert.Equal(SocketError.Success, ConnectError(SocketPath));
            await app.StopAsync();
        }
    }

    [LinuxSocketFact]
    public async Task A_stale_socket_beside_the_hosts_own_is_not_touched()
    {
        string other = Path.Combine(Run, "other.sock");
        AiLinkRig.LeaveStaleSocket(other);
        AiLinkRig.LeaveStaleSocket(SocketPath);

        await using (AiComposition.Build(Options(), console: TextWriter.Null))
        {
            Assert.True(File.Exists(other));
            Assert.False(File.Exists(SocketPath));
        }
    }

    [LinuxSocketFact]
    public async Task A_second_start_on_a_path_already_cleared_is_harmless()
    {
        AiLinkRig.LeaveStaleSocket(SocketPath);

        await using (AiComposition.Build(Options(), console: TextWriter.Null))
        {
        }

        await using (AiComposition.Build(Options(), console: TextWriter.Null))
        {
            Assert.False(File.Exists(SocketPath));
        }
    }

    [LinuxSocketFact]
    public void A_socket_another_process_listens_on_is_kept_and_the_host_refuses_to_start()
    {
        Directory.CreateDirectory(Run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
        listener.Listen(4);

        IOException refused = Assert.Throws<IOException>(() => AiComposition.Build(Options(), console: TextWriter.Null));

        Assert.Contains("already listens", refused.Message, StringComparison.Ordinal);
        Assert.Contains(SocketPath, refused.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(SocketPath));
        Assert.Equal(SocketError.Success, ConnectError(SocketPath));
    }

    [LinuxSocketFact]
    public void A_regular_file_at_the_path_is_never_deleted_and_the_host_refuses_to_start()
    {
        Directory.CreateDirectory(Run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(SocketPath, "not a socket");

        IOException refused = Assert.Throws<IOException>(() => AiComposition.Build(Options(), console: TextWriter.Null));

        Assert.Contains("not a socket", refused.Message, StringComparison.Ordinal);
        Assert.Contains(SocketPath, refused.Message, StringComparison.Ordinal);
        Assert.Equal("not a socket", File.ReadAllText(SocketPath));
    }

    [LinuxSocketFact]
    public void A_directory_at_the_path_is_never_deleted_and_the_host_refuses_to_start()
    {
        Directory.CreateDirectory(Run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(SocketPath);
        string inside = Path.Combine(SocketPath, "kept.txt");
        File.WriteAllText(inside, "kept");

        IOException refused = Assert.Throws<IOException>(() => AiComposition.Build(Options(), console: TextWriter.Null));

        Assert.Contains("not a socket", refused.Message, StringComparison.Ordinal);
        Assert.Equal("kept", File.ReadAllText(inside));
    }

    [LinuxSocketFact]
    public async Task A_host_started_over_a_stale_socket_answers_the_control_host()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(_ => Control, uid: 1000, prepareSocket: AiLinkRig.LeaveStaleSocket);

        AiStatusReply reply = await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity());

        Assert.Equal(32, reply.StartId.Length);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A temporary folder that stays is cleaned later.
        }
    }

    private AiHostOptions Options() => new()
    {
        DataDirectory = Path.Combine(_root, "data"),
        KeyDirectory = Path.Combine(_root, "keys"),
        SocketPath = SocketPath,
        ReadPeer = _ => Control,
        ExpectedUid = 1000,
        ControlPid = () => Environment.ProcessId,
        LogLevel = Microsoft.Extensions.Logging.LogLevel.Warning,
    };

    private static SocketError ConnectError(string path)
    {
        using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            client.Connect(new UnixDomainSocketEndPoint(path));
            return SocketError.Success;
        }
        catch (SocketException error)
        {
            return error.SocketErrorCode;
        }
    }
}

/// <summary>A test of the Linux host's socket path, run where the machine can also connect a Unix socket; skipped with the reason elsewhere.</summary>
internal sealed class LinuxSocketFactAttribute : FactAttribute
{
    public LinuxSocketFactAttribute()
    {
        Skip = OperatingSystem.IsLinux() ? AiLinkRig.UnixSocketSkipReason : "The AI host clears a stale socket on Linux only, where it listens on one; the CI's Linux runs this test.";
    }
}
