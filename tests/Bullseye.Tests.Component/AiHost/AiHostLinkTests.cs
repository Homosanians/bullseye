using Bullseye.Contracts.Ai;
using Bullseye.Security;
using Bullseye.Tests.Unit.AiHost;
using Grpc.Core;

namespace Bullseye.Tests.Component.AiHost;

/// <summary>
/// The AI host's control link with the kernel's own word about the peer (<c>SO_PEERCRED</c>): a real Kestrel on a Unix socket in a
/// temporary directory made for its owner only, and the control host's side in this very process, so that the peer's user and process id
/// are the test's. Linux only: elsewhere the kernel cannot be asked, and the host would refuse every peer.
/// </summary>
public sealed class AiHostLinkTests
{
    [LinuxFact]
    public async Task The_control_host_with_its_identity_is_accepted()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(controlPid: () => Environment.ProcessId);

        AiStatusReply reply = await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity());

        Assert.Equal(32, reply.StartId.Length);
    }

    [LinuxFact]
    public async Task A_peer_with_another_pid_is_refused_before_http_starts()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(controlPid: () => Environment.ProcessId + 1);

        Assert.True(await rig.IsClosedBeforeHttpAsync());
        await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity()));
    }

    [LinuxFact]
    public async Task A_peer_when_the_control_plane_has_no_pid_file_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(controlPid: () => null);

        Assert.True(await rig.IsClosedBeforeHttpAsync());
    }

    [LinuxFact]
    public async Task A_peer_of_another_user_is_refused_before_http_starts()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(uid: PeerCredentials.CurrentUid() + 1);

        Assert.True(await rig.IsClosedBeforeHttpAsync());
    }

    [LinuxFact]
    public async Task A_call_without_the_control_host_identity_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync();

        RpcException none = await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest()));
        RpcException ai = await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity(AiIdentity.LoadOrCreate(rig.Keys).Token)));

        Assert.Equal(StatusCode.Unauthenticated, none.StatusCode);
        Assert.Equal(StatusCode.Unauthenticated, ai.StatusCode);
    }

    [LinuxFact]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public async Task The_socket_directory_is_reachable_by_its_owner_only()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync();

        string directory = Path.GetDirectoryName(rig.SocketPath)!;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
        Assert.True(File.Exists(rig.SocketPath));
    }

    [LinuxFact]
    public void The_kernel_reports_this_process_as_the_peer_of_a_connection_it_made()
    {
        string directory = Path.Combine(Path.GetTempPath(), "bl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "p.sock");
            using var server = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            server.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
            server.Listen(1);
            using var client = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            client.Connect(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
            using System.Net.Sockets.Socket accepted = server.Accept();

            PeerCredentials peer = PeerCredentials.Read(accepted);

            Assert.Equal(Environment.ProcessId, peer.Pid);
            Assert.Equal(PeerCredentials.CurrentUid(), peer.Uid);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>A test that needs the Linux kernel's <c>SO_PEERCRED</c>; skipped elsewhere with the reason.</summary>
internal sealed class LinuxFactAttribute : FactAttribute
{
    public LinuxFactAttribute()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip = "SO_PEERCRED exists on Linux only; the host refuses every peer where the kernel cannot be asked.";
        }
    }
}
