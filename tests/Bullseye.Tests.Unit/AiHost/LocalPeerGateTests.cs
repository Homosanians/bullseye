using System.Net.Sockets;
using Bullseye.Ai.Host;
using Bullseye.Security;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.AiHost;

public sealed class LocalPeerGateTests : IDisposable
{
    private const uint BoxUid = 1000;
    private const int ControlPid = 4242;

    private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

    public void Dispose() => _socket.Dispose();

    private static LocalPeerGate Gate(Func<Socket, PeerCredentials> read, int? controlPid = ControlPid) =>
        new(read, BoxUid, () => controlPid, NullLogger.Instance);

    [Fact]
    public void The_box_user_in_the_control_plane_process_is_admitted()
    {
        LocalPeerGate gate = Gate(_ => new PeerCredentials(ControlPid, BoxUid, 1000));

        Assert.True(gate.Admit(_socket, out string reason));
        Assert.Empty(reason);
    }

    [Fact]
    public void Another_process_of_the_box_user_is_refused()
    {
        LocalPeerGate gate = Gate(_ => new PeerCredentials(ControlPid + 1, BoxUid, 1000));

        Assert.False(gate.Admit(_socket, out string reason));
        Assert.Contains("not the control plane", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_control_plane_process_id_under_another_user_is_refused()
    {
        LocalPeerGate gate = Gate(_ => new PeerCredentials(ControlPid, 0, 0));

        Assert.False(gate.Admit(_socket, out _));
    }

    [Fact]
    public void While_the_control_plane_has_no_pid_file_nobody_is_admitted()
    {
        LocalPeerGate gate = Gate(_ => new PeerCredentials(ControlPid, BoxUid, 1000), controlPid: null);

        Assert.False(gate.Admit(_socket, out _));
    }

    [Fact]
    public void A_peer_whose_credentials_cannot_be_read_is_refused_and_never_let_through()
    {
        Assert.False(Gate(_ => throw new PlatformNotSupportedException()).Admit(_socket, out string unsupported));
        Assert.False(Gate(_ => throw new SocketException()).Admit(_socket, out _));
        Assert.False(Gate(_ => new PeerCredentials(ControlPid, BoxUid, 1000)).Admit(null, out _));
        Assert.Contains("cannot be read", unsupported, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_connection_is_aborted_and_the_next_stage_never_runs()
    {
        LocalPeerGate gate = Gate(_ => new PeerCredentials(1, 0, 0));
        bool reached = false;
        var context = new Microsoft.AspNetCore.Connections.DefaultConnectionContext("refused");
        context.Features.Set<Microsoft.AspNetCore.Connections.Features.IConnectionSocketFeature>(new SocketFeature(_socket));

        await gate.Wrap(_ =>
        {
            reached = true;
            return Task.CompletedTask;
        })(context);

        Assert.False(reached);

        // The context cancels its token on a pool thread.
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Task.Delay(Timeout.Infinite, context.ConnectionClosed).WaitAsync(wait.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        Assert.True(context.ConnectionClosed.IsCancellationRequested);
    }

    private sealed class SocketFeature(Socket socket) : Microsoft.AspNetCore.Connections.Features.IConnectionSocketFeature
    {
        public Socket Socket { get; } = socket;
    }
}
