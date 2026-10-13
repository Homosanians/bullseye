using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Control.Onvif;
using Bullseye.Tools.CameraSim.Onvif;

namespace Bullseye.Tests.Unit.CameraSim;

/// <summary>
/// The simulator's discovery responder over UDP on the loopback address. No multicast group is
/// joined and nothing leaves the machine: the probe is sent straight to the responder's port.
/// </summary>
public class DiscoveryResponderTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static Dictionary<int, OnvifResponder> TwoCameras => new()
    {
        [8581] = new OnvifResponder(SimulatedCamera.Cam1, TimeProvider.System),
        [8582] = new OnvifResponder(SimulatedCamera.NoName, TimeProvider.System),
    };

    [Fact]
    public async Task A_probe_gets_one_match_per_camera_at_the_address_the_prober_reaches()
    {
        using var responder = new DiscoveryResponder(new IPEndPoint(IPAddress.Loopback, 0), group: null, TwoCameras);
        using var stop = new CancellationTokenSource(Patience);
        Task running = responder.RunAsync(stop.Token);
        using var prober = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));

        await prober.SendAsync(Encoding.UTF8.GetBytes(OnvifMessages.DiscoveryProbe(Guid.NewGuid())), responder.LocalEndPoint, stop.Token);
        var found = new List<DiscoveredDevice>();
        while (found.Count < 2)
        {
            UdpReceiveResult answer = await prober.ReceiveAsync(stop.Token);
            found.AddRange(OnvifMessages.ParseProbeMatches(Encoding.UTF8.GetString(answer.Buffer)));
        }

        await stop.CancelAsync();
        await running;
        Assert.Equal(
            [
                new DiscoveredDevice(new Uri("http://127.0.0.1:8581/onvif/device_service"), "Sim cam1", "H264 Dual"),
                new DiscoveredDevice(new Uri("http://127.0.0.1:8582/onvif/device_service"), "NVT IPC-model", "IPC_SIM98566_S38"),
            ],
            found.OrderBy(device => device.DeviceService.Port));
    }

    [Fact]
    public async Task Only_a_probe_is_answered()
    {
        using var responder = new DiscoveryResponder(new IPEndPoint(IPAddress.Loopback, 0), group: null, TwoCameras);
        using var stop = new CancellationTokenSource(Patience);
        Task running = responder.RunAsync(stop.Token);
        using var prober = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        string probe = OnvifMessages.DiscoveryProbe(Guid.NewGuid());
        string match = TwoCameras[8581].ProbeMatch(probe, [new Uri("http://192.0.2.10/onvif/device_service")]);

        // Neither of these may be answered: the first answer to arrive must belong to the probe sent after them.
        await prober.SendAsync(Encoding.UTF8.GetBytes("not a probe"), responder.LocalEndPoint, stop.Token);
        await prober.SendAsync(Encoding.UTF8.GetBytes(match), responder.LocalEndPoint, stop.Token);
        await prober.SendAsync(Encoding.UTF8.GetBytes(probe), responder.LocalEndPoint, stop.Token);
        var answers = new List<string>();
        while (answers.Count < 2)
        {
            answers.Add(Encoding.UTF8.GetString((await prober.ReceiveAsync(stop.Token)).Buffer));
        }

        await stop.CancelAsync();
        await running;
        string messageId = probe[(probe.IndexOf("uuid:", StringComparison.Ordinal))..];
        messageId = messageId[..messageId.IndexOf('<', StringComparison.Ordinal)];
        Assert.All(answers, answer => Assert.Contains($"<a:RelatesTo>{messageId}</a:RelatesTo>", answer, StringComparison.Ordinal));
    }
}
