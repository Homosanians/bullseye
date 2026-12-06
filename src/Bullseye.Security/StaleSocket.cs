using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Bullseye.Security;

/// <summary>
/// The socket file an earlier process left at the path a host listens on. A socket file outlives its process: a host that ended
/// uncleanly (killed, out of memory, stopped past its timeout) leaves it on the data volume, and listening on the path again
/// fails with "address already in use" at every start after. Only a socket node that nobody listens on is removed, and only at
/// the one path; a live socket, a regular file, a directory or a link there is left as it is and the caller is told why.
/// </summary>
public static class StaleSocket
{
    /// <summary>How long a connection to the old socket is waited for; a listener that does not take one by then is not called stale.</summary>
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Makes <paramref name="socketPath"/> free to listen on: removes a socket file nobody listens on, and does nothing when
    /// the path is free. Linux only, where the hosts listen on Unix sockets; elsewhere nothing is done.
    /// </summary>
    /// <param name="socketPath">The path the socket is to be listened on.</param>
    /// <param name="pathVariable">The variable that names another path, for the reason given when the path cannot be used.</param>
    /// <exception cref="IOException">The path holds a socket another process listens on, or something that is not a socket.</exception>
    public static void Clear(string socketPath, string pathVariable)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string path = Path.GetFullPath(socketPath);
        switch (Kind(path))
        {
            case NodeKind.None:
                return;
            case NodeKind.Other:
                throw new IOException($"{path} is there and is not a socket, so nothing can listen on it. It is not removed: move it away or name another path with {pathVariable}.");
        }

        SocketError answer = Probe(path);
        switch (answer)
        {
            case SocketError.Success:
                throw new IOException($"Another process already listens on {path}, most likely an earlier start of the same host that still runs. It is left as it is: stop that process or name another path with {pathVariable}.");
            case SocketError.ConnectionRefused:
                // A socket file outlives its process; listening on its path again needs it gone.
                File.Delete(path);
                return;
            case var _ when Kind(path) == NodeKind.None:
                // Gone since it was looked at.
                return;
            default:
                throw new IOException($"The socket at {path} could not be checked for a listener ({answer}), so it is not removed. Remove it once nothing listens on it, or name another path with {pathVariable}.");
        }
    }

    /// <summary>Connects to the socket at <paramref name="path"/>: success when a process listens on it, refused when none does.</summary>
    private static SocketError Probe(string path)
    {
        using var probe = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            // A listener whose queue is full can hold a connect; the wait is bounded, and an answer that does not come is not "stale".
            using var timeout = new CancellationTokenSource(ProbeTimeout);
            probe.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token).AsTask().GetAwaiter().GetResult();
            return SocketError.Success;
        }
        catch (SocketException error)
        {
            return error.SocketErrorCode;
        }
        catch (OperationCanceledException)
        {
            return SocketError.TimedOut;
        }
    }

    private enum NodeKind
    {
        None,
        Socket,
        Other,
    }

    /// <summary>What is at <paramref name="path"/>, the path itself and not where a link at it points.</summary>
    private static NodeKind Kind(string path)
    {
        // struct statx has one layout on every architecture; stx_mode is the 16 bits at byte 28, in the machine's own byte order.
        byte[] buffer = new byte[256];
        byte[] name = Encoding.UTF8.GetBytes(path + "\0");
        if (Native.Statx(Native.AtFdCwd, name, Native.AtSymlinkNoFollow, Native.StatxType, buffer) != 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            if (errno == Native.ENoEnt)
            {
                return NodeKind.None;
            }

            throw new IOException($"{path} cannot be looked at (errno {errno}), so an old socket there is not removed.");
        }

        int mode = MemoryMarshal.Read<ushort>(buffer.AsSpan(28)) & Native.SIfMt;
        return mode == Native.SIfSock ? NodeKind.Socket : NodeKind.Other;
    }

    private static class Native
    {
        internal const int AtFdCwd = -100;
        internal const int AtSymlinkNoFollow = 0x100;
        internal const uint StatxType = 0x1;
        internal const int SIfMt = 0xF000;
        internal const int SIfSock = 0xC000;
        internal const int ENoEnt = 2;

        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static extern int Statx(int directory, byte[] path, int flags, uint mask, [Out] byte[] buffer);
    }
}
