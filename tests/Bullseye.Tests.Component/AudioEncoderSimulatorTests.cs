using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Bullseye.Control.Onvif;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Component;

/// <summary>
/// The real ONVIF client against the simulator's cam1 (Phase 1e, Task 9): its main stream's audio encoder is switched from G.711 to AAC
/// and read back, and the stream address it then hands out carries AAC (the simulator's cam1/main-aac, the same video with its tone in
/// AAC). The encoder is put back as it was, whatever happens, so that the other tests find cam1 as they expect it.
/// </summary>
[Collection(SimulatorTestGroup.Name)]
public sealed class AudioEncoderSimulatorTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly HttpClient _http = new() { Timeout = Patience };

    public void Dispose() => _http.Dispose();

    [OnvifSimulatorFact]
    public async Task The_simulator_switches_cam1_to_aac_and_the_stream_then_carries_aac()
    {
        using var patience = new CancellationTokenSource(Patience);
        Uri deviceService = OnvifSim.DeviceService(0);
        var client = new OnvifClient(_http, deviceService, TimeProvider.System, NullLogger<OnvifClient>.Instance);
        await client.SyncClockAsync(patience.Token);
        client.SetCredentials(CameraSim.User, CameraSim.Password);
        Uri media = await client.GetMediaServiceAsync(patience.Token);
        Uri? second = await client.GetMedia2ServiceAsync(patience.Token);
        var config = new AudioConfig(client, await client.FindMediaServiceAsync(patience.Token) ?? second ?? deviceService, second);
        AudioEncoderSettings before = (await config.GetCurrentAsync("main", patience.Token))!;
        try
        {
            AudioEncoderOptions offered = await config.GetOptionsAsync("main", patience.Token);
            (AudioEncoderSettings? whole, _) = AudioXml.Complete(new AudioEncoderSettings("AAC", null, null), before, offered);

            AudioEncoderSettings? after = await config.ApplyAsync("main", whole!, patience.Token);
            Uri stream = await client.GetStreamUriAsCameraWroteItAsync(media, "main", patience.Token);
            string sdp = await DescribeAsync(stream, patience.Token);

            Assert.Equal(new AudioEncoderSettings("G711", 8, 64), before);
            Assert.Equal(new AudioEncoderSettings("AAC", 16, 32), after);
            Assert.EndsWith("/cam1/main-aac", stream.AbsolutePath, StringComparison.Ordinal);
            Assert.Contains("mpeg4-generic/16000", sdp, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("H264/90000", sdp, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await config.ApplyAsync("main", before, CancellationToken.None);
        }

        Uri back = await client.GetStreamUriAsCameraWroteItAsync(media, "main", CancellationToken.None);
        Assert.EndsWith("/cam1/main", back.AbsolutePath, StringComparison.Ordinal);
        Assert.Contains("PCMA/8000", await DescribeAsync(back, patience.Token), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The SDP of an RTSP DESCRIBE, asked again for a while: the AAC path is started when it is first read, and answers 404 until its
    /// publisher is up.
    /// </summary>
    private static async Task<string> DescribeAsync(Uri address, CancellationToken cancellation)
    {
        string last = "no answer";
        for (int attempt = 0; attempt < 20; attempt++)
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(address.Host, address.Port, cancellation);
            NetworkStream stream = tcp.GetStream();
            byte[] request = Encoding.ASCII.GetBytes($"DESCRIBE {address} RTSP/1.0\r\nCSeq: 1\r\nAccept: application/sdp\r\n\r\n");
            await stream.WriteAsync(request, cancellation);
            string head = await ReadHeadAsync(stream, cancellation);
            int length = head.Split("\r\n").Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                .Select(line => int.Parse(line["Content-Length:".Length..].Trim(), CultureInfo.InvariantCulture)).FirstOrDefault();
            if (head.StartsWith("RTSP/1.0 200", StringComparison.Ordinal) && length > 0)
            {
                byte[] body = new byte[length];
                await stream.ReadExactlyAsync(body, cancellation);
                return Encoding.ASCII.GetString(body);
            }

            last = head.Split("\r\n")[0];
            await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
        }

        throw new InvalidOperationException($"DESCRIBE of {address.AbsolutePath} did not answer 200 with an SDP: {last}");
    }

    private static async Task<string> ReadHeadAsync(NetworkStream stream, CancellationToken cancellation)
    {
        var head = new StringBuilder();
        byte[] one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && head.Length < 16 * 1024)
        {
            if (await stream.ReadAsync(one, cancellation) == 0)
            {
                break;
            }

            head.Append((char)one[0]);
        }

        return head.ToString();
    }
}
