using System.Net.Sockets;
using Bullseye.Security;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Host;

/// <summary>
/// The check on every connection to the control link's Unix socket: the peer's user must be the box's and its
/// process the control plane's, as the kernel reports them (<c>SO_PEERCRED</c>) and as the supervisor's pid file names the
/// control plane. It runs as connection middleware, so a peer that fails is closed before HTTP/2 starts and sends no byte
/// that anything reads. A connection whose credentials cannot be read is refused, never let through.
/// </summary>
internal sealed class LocalPeerGate(Func<Socket, PeerCredentials> read, uint expectedUid, Func<int?> expectedPid, ILogger logger)
{
    /// <summary>True when the peer behind <paramref name="socket"/> may talk to the link. <paramref name="reason"/> says why not.</summary>
    public bool Admit(Socket? socket, out string reason)
    {
        if (socket is null)
        {
            reason = "the connection has no socket to ask";
            return false;
        }

        PeerCredentials peer;
        try
        {
            peer = read(socket);
        }
        catch (Exception error) when (error is SocketException or PlatformNotSupportedException or InvalidDataException or ObjectDisposedException)
        {
            reason = $"the peer's credentials cannot be read ({error.GetType().Name})";
            return false;
        }

        if (!PeerCredentials.IsAllowed(peer, expectedUid, expectedPid()))
        {
            reason = "the peer is not the control plane's process";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Puts the check in front of <paramref name="next"/>.</summary>
    public ConnectionDelegate Wrap(ConnectionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        return context =>
        {
            if (Admit(context.Features.Get<IConnectionSocketFeature>()?.Socket, out string reason))
            {
                return next(context);
            }

            AiLog.PeerRefused(logger, reason);
            context.Abort();
            return Task.CompletedTask;
        };
    }
}
