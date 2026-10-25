using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Bullseye.Control.Host.Time;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SntpClientTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 10, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NtpEpoch = new(1900, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly UdpClient _server = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly CancellationTokenSource _stop = new();

    private int Port => ((IPEndPoint)_server.Client.LocalEndPoint!).Port;

    public void Dispose()
    {
        _stop.Cancel();
        _server.Dispose();
        _stop.Dispose();
    }

    private static void Write(byte[] packet, int at, DateTimeOffset moment)
    {
        double seconds = (moment - NtpEpoch).TotalSeconds;
        uint whole = (uint)Math.Floor(seconds);
        uint fraction = (uint)((seconds - whole) * 4294967296.0);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(at), whole);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(at + 4), fraction);
    }

    /// <summary>An answer to <paramref name="request"/> that a good server would send; the test changes what it wants wrong.</summary>
    private static byte[] Answer(byte[] request, DateTimeOffset received, DateTimeOffset transmitted, byte stratum = 2, int leap = 0, int mode = 4)
    {
        byte[] packet = new byte[48];
        packet[0] = (byte)((leap << 6) | (4 << 3) | mode);
        packet[1] = stratum;
        Array.Copy(request, 40, packet, 24, 8);
        Write(packet, 32, received);
        Write(packet, 40, transmitted);
        return packet;
    }

    /// <summary>Answers the first datagram with what <paramref name="reply"/> makes of it (nothing: no answer).</summary>
    private Task ServeOnce(Func<byte[], byte[]?> reply) => Task.Run(
        async () =>
        {
            UdpReceiveResult request = await _server.ReceiveAsync(_stop.Token);
            if (reply(request.Buffer) is { } packet)
            {
                await _server.SendAsync(packet, request.RemoteEndPoint, _stop.Token);
            }
        },
        _stop.Token);

    [Fact]
    public async Task The_offset_is_computed_from_the_four_timestamps_of_RFC_4330()
    {
        var time = new ManualTimeProvider(Start);
        var client = new SntpClient(time, Port);

        // The box sends at T1 = 12:00:00. The server's clock is 10 s ahead and the packet takes 1 s each way: the server hears it
        // at 12:00:11 by its clock and answers at once, and the box hears the answer at T4 = 12:00:02.
        Task serving = ServeOnce(request =>
        {
            time.Advance(TimeSpan.FromSeconds(2));
            return Answer(request, Start.AddSeconds(11), Start.AddSeconds(11));
        });

        NtpAnswer? answer = await client.QueryAsync("127.0.0.1", TimeSpan.FromSeconds(30), CancellationToken.None);
        await serving;

        Assert.NotNull(answer);
        Assert.Equal(TimeSpan.FromSeconds(10), answer.Offset);
        Assert.Equal(Start.AddSeconds(2), answer.At);
    }

    [Fact]
    public async Task A_server_that_does_not_answer_within_the_timeout_gives_null()
    {
        var client = new SntpClient(TimeProvider.System, Port);
        Task serving = ServeOnce(_ => null);

        NtpAnswer? answer = await client.QueryAsync("127.0.0.1", TimeSpan.FromMilliseconds(300), CancellationToken.None);
        await serving;

        Assert.Null(answer);
    }

    [Fact]
    public async Task A_kiss_of_death_answer_gives_null()
    {
        var client = new SntpClient(TimeProvider.System, Port);
        Task serving = ServeOnce(request => Answer(request, Start, Start, stratum: 0));

        NtpAnswer? answer = await client.QueryAsync("127.0.0.1", TimeSpan.FromSeconds(5), CancellationToken.None);
        await serving;

        Assert.Null(answer);
    }

    [Fact]
    public async Task A_server_that_says_it_is_not_synchronised_gives_null()
    {
        var client = new SntpClient(TimeProvider.System, Port);
        Task serving = ServeOnce(request => Answer(request, Start, Start, leap: 3));

        NtpAnswer? answer = await client.QueryAsync("127.0.0.1", TimeSpan.FromSeconds(5), CancellationToken.None);
        await serving;

        Assert.Null(answer);
    }

    [Fact]
    public async Task The_request_leaves_the_origin_timestamp_unguessable_and_checks_it_in_the_answer()
    {
        var client = new SntpClient(TimeProvider.System, Port);
        var seen = new List<byte[]>();
        Task serving = ServeOnce(request =>
        {
            seen.Add(request);

            // An answer that does not repeat the transmit timestamp of the request is not an answer to it.
            byte[] wrong = Answer(request, Start, Start);
            wrong[24] ^= 0xFF;
            return wrong;
        });

        NtpAnswer? answer = await client.QueryAsync("127.0.0.1", TimeSpan.FromSeconds(5), CancellationToken.None);
        await serving;

        Assert.Null(answer);
        byte[] first = Assert.Single(seen);
        Assert.Equal(48, first.Length);
        Assert.Equal((4 << 3) | 3, first[0]);
        Assert.NotEqual(0UL, BinaryPrimitives.ReadUInt64BigEndian(first.AsSpan(40)));

        // A second request carries another one.
        using var second = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Task again = ServeOnce(request =>
        {
            seen.Add(request);
            return null;
        });
        await client.QueryAsync("127.0.0.1", TimeSpan.FromMilliseconds(200), CancellationToken.None);
        await again;
        Assert.NotEqual(BinaryPrimitives.ReadUInt64BigEndian(seen[0].AsSpan(40)), BinaryPrimitives.ReadUInt64BigEndian(seen[1].AsSpan(40)));
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_gives_null()
    {
        var client = new SntpClient(TimeProvider.System, Port);

        NtpAnswer? answer = await client.QueryAsync("no-such-host.invalid", TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Null(answer);
    }
}
