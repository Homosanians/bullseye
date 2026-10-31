using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Bullseye.Security;
using Grpc.Core;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// The link's wiring on a real Kestrel. Over TCP with mutual TLS (the remote AI box), anywhere. Over a Unix socket with the
/// kernel's answer about the peer replaced by a test's, where the machine can connect a Unix socket (the CI's Linux). The same
/// behaviour with the kernel's own answer is <c>AiHostLinkTests</c> in the component tests (Linux only).
/// </summary>
public sealed class AiHostLinkWiringTests
{
    private static readonly PeerCredentials Control = new(Environment.ProcessId, 1000, 1000);

    [Fact]
    public async Task A_remote_call_with_the_control_host_identity_is_answered()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();

        AiStatusReply reply = await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity());

        Assert.Equal(32, reply.StartId.Length);
    }

    [Fact]
    public async Task A_remote_ai_host_presents_its_own_certificate_and_not_the_shared_one()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();
        using var shared = SharedIdentity.LoadOrCreate(Path.Combine(rig.Keys, SharedIdentity.FileName), TimeProvider.System);

        await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity());

        Assert.NotNull(rig.PresentedCertificate);
        Assert.True(SharedIdentity.IsSame(rig.Pin!, rig.PresentedCertificate));
        Assert.False(SharedIdentity.IsSame(shared, rig.PresentedCertificate));
    }

    [Fact]
    public async Task A_remote_call_without_the_control_host_identity_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();

        RpcException none = await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest()));
        RpcException wrong = await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity("not-the-token")));

        Assert.Equal(StatusCode.Unauthenticated, none.StatusCode);
        Assert.Equal(StatusCode.Unauthenticated, wrong.StatusCode);
    }

    [Fact]
    public async Task The_ai_hosts_own_token_is_not_the_control_hosts_identity()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();
        string aiToken = AiIdentity.LoadOrCreate(rig.Keys).Token;

        RpcException refused = await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity(aiToken)));

        Assert.Equal(StatusCode.Unauthenticated, refused.StatusCode);
    }

    [Fact]
    public async Task A_configuration_applied_over_the_link_is_the_one_a_restarted_host_loads()
    {
        await using AiLinkRig rig = await AiLinkRig.StartTcpAsync();

        ApplyAnalysisReply reply = await rig.Client().ApplyAsync(new AnalysisConfiguration { Version = 5, Model = "yolox-s" }, rig.Identity());

        Assert.Equal(5, reply.AppliedVersion);
        Assert.Equal(5, AnalysisConfigurationFile.Load(rig.Data)!.Version);
    }

    [UnixSocketFact]
    public async Task A_call_with_the_control_host_identity_from_the_control_plane_is_answered_on_the_socket()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(_ => Control, uid: 1000);

        AiStatusReply reply = await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity());

        Assert.Equal(32, reply.StartId.Length);
    }

    [UnixSocketFact]
    public async Task A_call_on_the_socket_without_the_control_host_identity_is_refused()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(_ => Control, uid: 1000);

        RpcException none = await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest()));

        Assert.Equal(StatusCode.Unauthenticated, none.StatusCode);
    }

    [UnixSocketFact]
    public async Task A_peer_with_another_pid_is_closed_before_http_starts()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(_ => new PeerCredentials(Environment.ProcessId + 1, 1000, 1000), uid: 1000);

        Assert.True(await rig.IsClosedBeforeHttpAsync());
        await Assert.ThrowsAsync<RpcException>(async () => await rig.Client().GetStatusAsync(new AiStatusRequest(), rig.Identity()));
    }

    [UnixSocketFact]
    public async Task A_peer_of_another_user_is_closed_before_http_starts()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(_ => new PeerCredentials(Environment.ProcessId, 0, 0), uid: 1000);

        Assert.True(await rig.IsClosedBeforeHttpAsync());
    }

    [UnixSocketFact]
    public async Task A_peer_that_is_admitted_gets_an_answer_to_the_first_bytes_of_http()
    {
        await using AiLinkRig rig = await AiLinkRig.StartAsync(_ => Control, uid: 1000);

        Assert.False(await rig.IsClosedBeforeHttpAsync());
    }

    [Fact]
    public void A_socket_directory_that_others_can_reach_is_refused_and_not_changed()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        string root = Path.Combine(Path.GetTempPath(), "bl-" + Guid.NewGuid().ToString("N")[..8]);
        string run = Path.Combine(root, "run");
        Directory.CreateDirectory(run);
        File.SetUnixFileMode(run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        try
        {
            var options = new AiHostOptions { DataDirectory = Path.Combine(root, "data"), SocketPath = Path.Combine(run, "ai.sock"), ReadPeer = _ => Control, ExpectedUid = 1000 };

            Assert.Throws<IOException>(() => AiComposition.Build(options, console: TextWriter.Null));
            Assert.True(KeyFile.IsOpenToOthers(run));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
