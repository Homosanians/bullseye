using System.Net;
using System.Net.Sockets;
using System.Text;
using Bullseye.Media.Host;
using Bullseye.Media.Host.Talk;
using Bullseye.Tests.Unit.Recording;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// What a vendor HTTP talk puts on the wire, read off a plain socket: a Dahua plays its body as it comes, byte for byte, so a chunked
/// body's size lines and line ends would reach the speaker as loud clicks fifty times a second, over the voice.
/// </summary>
public sealed class HttpTalkWireTests
{
    [Fact]
    public async Task The_voice_is_sent_as_raw_g711_under_a_declared_length_with_no_chunk_framing()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var talk = new CoreTalk(CoreTalkMethod.HttpPost, new Uri($"http://127.0.0.1:{port}/cgi-bin/audio.cgi?action=postAudio"), "PCMA", 8000, "Audio/G.711A", null, null);
        byte[][] frames = [.. Enumerable.Range(0, 5).Select(i => Enumerable.Repeat((byte)(0xD0 + i), 160).ToArray())];

        Task<(string Head, byte[] Body)> camera = ReadTalkAsync(listener, frames.Sum(frame => frame.Length));
        HttpTalkSender sender = await HttpTalkSender.OpenAsync(talk, HttpTalkSender.Handler(talk, mayConnectTo: null), TimeProvider.System, new RecordedLog(), "dahua", CancellationToken.None);
        await using (sender)
        {
            foreach (byte[] frame in frames)
            {
                await sender.SendAsync(frame, CancellationToken.None);
            }

            (string head, byte[] body) = await camera.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.DoesNotContain("chunked", head, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"Content-Length: {HttpTalkSender.DeclaredLength}", head, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(frames.SelectMany(frame => frame), body);
        }
    }

    /// <summary>The request's head, then exactly <paramref name="bodyBytes"/> of its body, after a 100 Continue.</summary>
    private static async Task<(string Head, byte[] Body)> ReadTalkAsync(TcpListener listener, int bodyBytes)
    {
        using TcpClient client = await listener.AcceptTcpClientAsync();
        NetworkStream stream = client.GetStream();
        var received = new List<byte>();
        byte[] buffer = new byte[4096];
        int end;
        while ((end = IndexOfBlankLine(received)) < 0)
        {
            int count = await stream.ReadAsync(buffer);
            Assert.True(count > 0, "the connection closed before the request's head ended");
            received.AddRange(buffer.AsSpan(0, count));
        }

        string head = Encoding.ASCII.GetString([.. received.Take(end)]);
        await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray());
        var body = new List<byte>(received.Skip(end + 4));
        while (body.Count < bodyBytes)
        {
            int count = await stream.ReadAsync(buffer);
            Assert.True(count > 0, "the connection closed before the voice came");
            body.AddRange(buffer.AsSpan(0, count));
        }

        return (head, [.. body.Take(bodyBytes)]);
    }

    private static int IndexOfBlankLine(List<byte> bytes)
    {
        for (int i = 0; i + 3 < bytes.Count; i++)
        {
            if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }
}
