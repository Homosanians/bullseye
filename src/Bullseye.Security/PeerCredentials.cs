using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;

namespace Bullseye.Security;

/// <summary>
/// Who is at the other end of a connected Unix socket, as the kernel says: the process id, the user id and the
/// group id, from <c>SO_PEERCRED</c>. A peer cannot choose what it reports. This works on Linux only; elsewhere
/// <see cref="Read"/> throws, and a caller refuses the connection: there is no way round the check.
/// </summary>
public readonly record struct PeerCredentials(int Pid, uint Uid, uint Gid)
{
    /// <summary>The size of the kernel's <c>struct ucred</c>: three 32-bit integers.</summary>
    public const int Size = 12;

    private const int SolSocket = 1;
    private const int SoPeerCred = 17;

    /// <summary>The credentials of the process that connected <paramref name="socket"/>.</summary>
    /// <exception cref="PlatformNotSupportedException">Not Linux.</exception>
    /// <exception cref="SocketException">The socket is not a connected Unix socket.</exception>
    public static PeerCredentials Read(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("SO_PEERCRED is read on Linux only.");
        }

        Span<byte> buffer = stackalloc byte[Size];

        // The raw call takes the operating system's own numbers for the level and the option, not .NET's enumerations.
        int length = socket.GetRawSocketOption(SolSocket, SoPeerCred, buffer);
        if (length != Size)
        {
            throw new InvalidDataException($"The kernel answered SO_PEERCRED with {length} bytes, not {Size}.");
        }

        return Parse(buffer);
    }

    /// <summary>Reads the kernel's <c>struct ucred</c>: pid, uid and gid, each 32 bits in the machine's own byte order.</summary>
    public static PeerCredentials Parse(ReadOnlySpan<byte> ucred)
    {
        if (ucred.Length < Size)
        {
            throw new ArgumentException($"A struct ucred is {Size} bytes.", nameof(ucred));
        }

        // Every platform that has SO_PEERCRED and runs .NET here is little-endian; read as the machine does anyway.
        bool little = BitConverter.IsLittleEndian;
        int pid = little ? BinaryPrimitives.ReadInt32LittleEndian(ucred) : BinaryPrimitives.ReadInt32BigEndian(ucred);
        uint uid = little ? BinaryPrimitives.ReadUInt32LittleEndian(ucred[4..]) : BinaryPrimitives.ReadUInt32BigEndian(ucred[4..]);
        uint gid = little ? BinaryPrimitives.ReadUInt32LittleEndian(ucred[8..]) : BinaryPrimitives.ReadUInt32BigEndian(ucred[8..]);
        return new PeerCredentials(pid, uid, gid);
    }

    /// <summary>
    /// True when the peer is the user <paramref name="expectedUid"/> and the process <paramref name="expectedPid"/>. When the
    /// expected process is not known (null: its pid file is not there), nobody is allowed: a missing file never lets a peer in.
    /// </summary>
    public static bool IsAllowed(PeerCredentials peer, uint expectedUid, int? expectedPid) =>
        expectedPid is { } pid && pid > 0 && peer.Uid == expectedUid && peer.Pid == pid;

    /// <summary>The effective user id of this process, from <c>/proc/self/status</c>.</summary>
    /// <exception cref="PlatformNotSupportedException">Not Linux.</exception>
    /// <exception cref="InvalidDataException">The status file has no readable <c>Uid:</c> line.</exception>
    public static uint CurrentUid()
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The user id is read from /proc on Linux only.");
        }

        return ParseEffectiveUid(File.ReadLines("/proc/self/status"));
    }

    /// <summary>The effective user id from the lines of a <c>/proc/&lt;pid&gt;/status</c> file: the second number of <c>Uid:</c>.</summary>
    public static uint ParseEffectiveUid(IEnumerable<string> statusLines)
    {
        ArgumentNullException.ThrowIfNull(statusLines);
        foreach (string line in statusLines)
        {
            if (!line.StartsWith("Uid:", StringComparison.Ordinal))
            {
                continue;
            }

            string[] fields = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length >= 3 && uint.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out uint effective))
            {
                return effective;
            }
        }

        throw new InvalidDataException("The process status has no Uid line with an effective user id.");
    }

    /// <summary>The process id in a pid file such as the supervisor's, or null when there is no such file or it holds no id.</summary>
    public static int? ReadPidFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            string text = File.ReadAllText(path).Trim();
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 0 ? pid : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
