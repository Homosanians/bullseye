using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Bullseye.Control.Host.Time;

/// <summary>What an NTP server said: the box's clock against it, and when the box heard it.</summary>
/// <param name="Offset">The server's clock minus the box's (RFC 4330, section 5).</param>
/// <param name="At">When the answer came, by the box's clock.</param>
public sealed record NtpAnswer(TimeSpan Offset, DateTimeOffset At);

/// <summary>
/// One SNTP exchange (RFC 4330): a 48-byte UDP packet out, one back, and the offset worked out from the four timestamps. It only
/// reads the time; the box's clock is never set from it. The server is named by the admin (<c>clock.ntp_server</c>), so the
/// exchange is bounded: one packet, a timeout, and nothing but the offset is kept.
/// <para>
/// The request carries a random transmit timestamp, and the answer is believed only if its origin timestamp repeats it and it
/// comes from the address that was asked, so a packet sent by someone else is not taken for the answer.
/// </para>
/// </summary>
public sealed class SntpClient(TimeProvider time, int port = SntpClient.NtpPort)
{
    /// <summary>The port NTP uses.</summary>
    public const int NtpPort = 123;

    private const int PacketLength = 48;
    private const int OriginOffset = 24;
    private const int ReceiveOffset = 32;
    private const int TransmitOffset = 40;
    private const long EraSeconds = 1L << 32;
    private static readonly DateTimeOffset NtpEpoch = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Asks <paramref name="server"/> (a name or an address) for the time. Null when it does not answer in time, answers with a
    /// packet that is not an answer to this one, says it is not synchronised, or sends a kiss-of-death (stratum 0).
    /// </summary>
    public async Task<NtpAnswer?> QueryAsync(string server, TimeSpan timeout, CancellationToken cancellation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(server);
        using var limit = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellation);
        try
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(server.Trim(), linked.Token).ConfigureAwait(false);
            IPAddress? address = addresses.FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
            if (address is null)
            {
                return null;
            }

            return await ExchangeAsync(address, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is SocketException or IOException)
        {
            return null;
        }
    }

    private async Task<NtpAnswer?> ExchangeAsync(IPAddress address, CancellationToken cancellation)
    {
        using var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        var target = new IPEndPoint(address, port);
        byte[] request = new byte[PacketLength];
        request[0] = (4 << 3) | 3; // No warning, version 4, client mode.
        byte[] nonce = RandomNumberGenerator.GetBytes(8);
        nonce.CopyTo(request, TransmitOffset);

        DateTimeOffset sent = time.GetUtcNow();
        await socket.SendToAsync(request, SocketFlags.None, target, cancellation).ConfigureAwait(false);

        byte[] reply = new byte[PacketLength * 2];
        EndPoint any = new IPEndPoint(address.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (true)
        {
            SocketReceiveFromResult result = await socket.ReceiveFromAsync(reply, SocketFlags.None, any, cancellation).ConfigureAwait(false);
            DateTimeOffset received = time.GetUtcNow();
            if (result.RemoteEndPoint is not IPEndPoint from || !from.Address.Equals(address) || from.Port != port)
            {
                continue;
            }

            return Read(reply.AsSpan(0, result.ReceivedBytes), nonce, sent, received);
        }
    }

    /// <summary>The offset in an answer, or null when it is not a good one. Internal for the tests.</summary>
    internal static NtpAnswer? Read(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> nonce, DateTimeOffset sent, DateTimeOffset received)
    {
        if (packet.Length < PacketLength)
        {
            return null;
        }

        int leap = packet[0] >> 6;
        int mode = packet[0] & 7;
        int stratum = packet[1];

        // Server mode, synchronised, and not a kiss-of-death (stratum 0): a server that says go away is not asked again by this call.
        if (mode != 4 || leap == 3 || stratum is 0 or > 15)
        {
            return null;
        }

        if (!packet.Slice(OriginOffset, 8).SequenceEqual(nonce))
        {
            return null;
        }

        ulong receiveRaw = BinaryPrimitives.ReadUInt64BigEndian(packet[ReceiveOffset..]);
        ulong transmitRaw = BinaryPrimitives.ReadUInt64BigEndian(packet[TransmitOffset..]);
        if (receiveRaw == 0 || transmitRaw == 0)
        {
            return null;
        }

        DateTimeOffset serverReceived = ToTime(receiveRaw);
        DateTimeOffset serverTransmitted = ToTime(transmitRaw);

        // RFC 4330: offset = ((T2 - T1) + (T3 - T4)) / 2.
        TimeSpan offset = ((serverReceived - sent) + (serverTransmitted - received)) / 2;
        return new NtpAnswer(offset, received);
    }

    /// <summary>An NTP timestamp (seconds since 1900 and a 32-bit fraction) as a time. A timestamp from before 1968 is taken to be of the second era, which starts in 2036.</summary>
    private static DateTimeOffset ToTime(ulong raw)
    {
        long seconds = (long)(raw >> 32);
        if ((seconds & 0x8000_0000L) == 0)
        {
            seconds += EraSeconds;
        }

        double fraction = (raw & 0xFFFF_FFFFUL) / (double)EraSeconds;
        return NtpEpoch.AddSeconds(seconds).AddTicks((long)(fraction * TimeSpan.TicksPerSecond));
    }
}
