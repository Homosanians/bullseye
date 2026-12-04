using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Control.Host.Hosting;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The health probe's five seconds (<see cref="HealthProbe.Timeout"/>) are counted on the clock it is given: the wall clock in the
/// container, a clock of its own in a test, which then decides when the probe gives up however busy the machine is.
/// </summary>
public sealed class HealthProbeTests
{
    private static readonly ControlOptions Plain = new() { ProxyMode = true, HttpPort = 0 };

    [Fact]
    public async Task An_answer_that_comes_after_five_seconds_of_wall_time_is_waited_for_while_the_probes_clock_stands()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        ControlOptions options = Plain with { HttpPort = ((IPEndPoint)listener.LocalEndpoint).Port };
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));

        Task<int> probe = HealthProbe.RunAsync(options, clock);
        using TcpClient accepted = await listener.AcceptTcpClientAsync();
        await ReadRequestAsync(accepted.GetStream());
        await Task.Delay(HealthProbe.Timeout + TimeSpan.FromSeconds(1));
        await accepted.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));

        Assert.Equal(0, await probe);
    }

    [Fact]
    public async Task An_answer_that_never_comes_is_given_up_once_the_probes_clock_passes_five_seconds()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        ControlOptions options = Plain with { HttpPort = ((IPEndPoint)listener.LocalEndpoint).Port };
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero));

        Task<int> probe = HealthProbe.RunAsync(options, clock);
        using TcpClient accepted = await listener.AcceptTcpClientAsync();
        await ReadRequestAsync(accepted.GetStream());
        clock.Advance(HealthProbe.Timeout);

        // Ended by the clock: well before the client's own backstop of wall time could end it.
        Assert.Equal(1, await probe.WaitAsync(HealthProbe.Backstop / 2));
    }

    /// <summary>Reads the probe's request up to the blank line after its headers.</summary>
    private static async Task ReadRequestAsync(NetworkStream stream)
    {
        var read = new StringBuilder();
        byte[] buffer = new byte[1024];
        while (!read.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            int count = await stream.ReadAsync(buffer);
            Assert.True(count > 0, "the probe closed the connection before its request was read");
            read.Append(Encoding.ASCII.GetString(buffer, 0, count));
        }
    }
}
