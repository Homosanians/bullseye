using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>One RTSP request a <see cref="BackchannelResponder"/> was sent: its method, whether it asked for the backchannel, and whether its login was right.</summary>
public sealed record BackchannelRequest(string Method, bool AsksBackchannel, bool LoggedIn);

/// <summary>
/// The RTSP side of the simulator's talk camera (Phase 1e, talk; spike V9: the pinned MediaMTX ignores the backchannel's <c>Require</c>
/// header). A minimal RTSP server: a DESCRIBE that carries <c>Require: www.onvif.org/ver20/backchannel</c> is answered here, with cam1's
/// video track and one <c>sendonly</c> audio track (the backchannel, as the camera writes it) that offers L16/8000 first, then PCMA and
/// PCMU, as a Dahua does; its SETUP and PLAY are taken, and the RTP that then comes on the connection is decoded into <see cref="Speaker"/>
/// by its payload type, as a camera decodes it: a voice sent under another codec's number plays as noise here too. Any other session is passed on, from its DESCRIBE on,
/// byte for byte to the RTSP server behind (<c>upstream</c>), so the talk camera's streams record as cam1's do. Every DESCRIBE, SETUP and
/// PLAY asks for the simulator's digest login. Test-only.
/// </summary>
public sealed class BackchannelResponder(string userName, string password, string upstreamHost, int upstreamPort) : IAsyncDisposable
{
    /// <summary>The <c>Require</c> value of the ONVIF backchannel.</summary>
    public const string BackchannelRequire = "www.onvif.org/ver20/backchannel";

    private const int MaxHeadBytes = 16 * 1024;

    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<BackchannelRequest> _requests = new();
    private readonly ConcurrentDictionary<Task, bool> _connections = new();
    private TcpListener? _listener;
    private Task _accepting = Task.CompletedTask;
    private int _connectionCount;

    /// <summary>What the backchannel sessions sent the speaker.</summary>
    public SimulatedSpeaker Speaker { get; } = new();

    /// <summary>Every request it was sent, in order, over all connections.</summary>
    public IReadOnlyList<BackchannelRequest> Requests => [.. _requests];

    /// <summary>How many connections it took.</summary>
    public int Connections => Volatile.Read(ref _connectionCount);

    /// <summary>The port it listens on (the one asked for, or the one given for 0).</summary>
    public int Port { get; private set; }

    /// <summary>The SDP of the backchannel answer: cam1's H.264 video, and the backchannel the camera takes.</summary>
    public static string BackchannelSdp(string host) =>
        "v=0\r\n"
        + $"o=- 0 0 IN IP4 {host}\r\n"
        + "s=CameraSim talk\r\n"
        + "c=IN IP4 0.0.0.0\r\n"
        + "t=0 0\r\n"
        + "a=control:*\r\n"
        + "m=video 0 RTP/AVP 96\r\n"
        + "a=rtpmap:96 H264/90000\r\n"
        + "a=control:trackID=0\r\n"
        + "a=recvonly\r\n"
        + "m=audio 0 RTP/AVP 97 8 0\r\n"
        + "a=rtpmap:97 L16/8000\r\n"
        + "a=rtpmap:8 PCMA/8000\r\n"
        + "a=rtpmap:0 PCMU/8000\r\n"
        + "a=control:trackID=1\r\n"
        + "a=sendonly\r\n";

    /// <summary>Starts listening on <paramref name="bind"/>:<paramref name="port"/> (0 for any free port).</summary>
    public void Start(IPAddress bind, int port)
    {
        _listener = new TcpListener(bind, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _accepting = AcceptAsync(_listener, _stop.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener?.Stop();
        try
        {
            await _accepting;
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // Stopping is how it ends.
        }

        await Task.WhenAll(_connections.Keys);
        _stop.Dispose();
    }

    private async Task AcceptAsync(TcpListener listener, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client = await listener.AcceptTcpClientAsync(stop);
            Interlocked.Increment(ref _connectionCount);
            Task serving = ServeAsync(client, stop);
            _connections[serving] = true;
            _ = serving.ContinueWith(done => _connections.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            try
            {
                NetworkStream stream = client.GetStream();
                var reader = new RtspReader(stream);
                string host = ((IPEndPoint)client.Client.LocalEndPoint!).Address.ToString();
                while (await reader.ReadAsync(stop) is { } message)
                {
                    if (message.Channel is not null)
                    {
                        PlayRtp(message.Body);
                        continue;
                    }

                    if (!await AnswerAsync(stream, reader, message, host, stop))
                    {
                        return;
                    }
                }
            }
            catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException or FormatException)
            {
                // The client went, or sent what no RTSP client sends: the connection ends.
            }
        }
    }

    /// <summary>Answers one request. False when the connection was handed to the RTSP server behind, and is over here.</summary>
    private async Task<bool> AnswerAsync(NetworkStream stream, RtspReader reader, RtspMessage request, string host, CancellationToken stop)
    {
        string cseq = request.Header("CSeq") ?? "0";
        bool asks = request.Header("Require") is { } require && require.Contains(BackchannelRequire, StringComparison.OrdinalIgnoreCase);
        bool loggedIn = SimulatedDigest.Check(request.Header("Authorization"), request.Method, userName, password);
        _requests.Enqueue(new BackchannelRequest(request.Method, asks, loggedIn));
        if (request.Method == "OPTIONS")
        {
            await WriteAsync(stream, 200, "OK", cseq, "Public: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN\r\n", null, stop);
            return true;
        }

        if (request.Method is "DESCRIBE" or "SETUP" or "PLAY" && !loggedIn)
        {
            await WriteAsync(stream, 401, "Unauthorized", cseq, $"WWW-Authenticate: {SimulatedDigest.Challenge(qop: false)}\r\n", null, stop);
            return true;
        }

        switch (request.Method)
        {
            case "DESCRIBE" when asks:
                await WriteAsync(stream, 200, "OK", cseq, $"Content-Base: {request.Target.TrimEnd('/')}/\r\nContent-Type: application/sdp\r\n", BackchannelSdp(host), stop);
                return true;
            case "DESCRIBE":
                await PassOnAsync(stream, reader, request, stop);
                return false;
            case "SETUP":
                string transport = request.Header("Transport") ?? "RTP/AVP/TCP;unicast;interleaved=0-1";
                await WriteAsync(stream, 200, "OK", cseq, $"Session: backchannel;timeout=60\r\nTransport: {transport}\r\n", null, stop);
                return true;
            case "PLAY":
                await WriteAsync(stream, 200, "OK", cseq, "Session: backchannel\r\n", null, stop);
                return true;
            case "TEARDOWN":
                await WriteAsync(stream, 200, "OK", cseq, string.Empty, null, stop);
                return false;
            default:
                await WriteAsync(stream, 200, "OK", cseq, string.Empty, null, stop);
                return true;
        }
    }

    /// <summary>Hands the connection to the RTSP server behind: this request and whatever follows go there, and its answers come back.</summary>
    private async Task PassOnAsync(NetworkStream stream, RtspReader reader, RtspMessage request, CancellationToken stop)
    {
        using var upstream = new TcpClient();
        await upstream.ConnectAsync(upstreamHost, upstreamPort, stop);
        NetworkStream behind = upstream.GetStream();
        await behind.WriteAsync(request.Raw, stop);
        await behind.WriteAsync(reader.TakeBuffered(), stop);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stop);
        Task up = stream.CopyToAsync(behind, both.Token);
        Task down = behind.CopyToAsync(stream, both.Token);
        await Task.WhenAny(up, down);
        await both.CancelAsync();
        try
        {
            await Task.WhenAll(up, down);
        }
        catch (Exception error) when (error is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // One side closed; so does the other.
        }
    }

    /// <summary>Takes one RTP packet of the backchannel, decoded by its payload type: 8 PCMA, 0 PCMU, 97 L16 (network order); others dropped.</summary>
    private void PlayRtp(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 12 || (packet[0] >> 6) != 2)
        {
            return;
        }

        int offset = 12 + (4 * (packet[0] & 0x0F));
        if ((packet[0] & 0x10) != 0 && packet.Length >= offset + 4)
        {
            offset += 4 + (4 * ((packet[offset + 2] << 8) | packet[offset + 3]));
        }

        int end = packet.Length - ((packet[0] & 0x20) != 0 ? packet[^1] : 0);
        if (end <= offset)
        {
            return;
        }

        switch (packet[1] & 0x7F)
        {
            case 8:
                Speaker.PlayALaw(packet[offset..end]);
                break;
            case 0:
                Speaker.PlayMuLaw(packet[offset..end]);
                break;
            case 97:
                Speaker.PlayL16(packet[offset..end]);
                break;
        }
    }

    private static async Task WriteAsync(NetworkStream stream, int code, string reason, string cseq, string headers, string? body, CancellationToken stop)
    {
        byte[] content = body is null ? [] : Encoding.ASCII.GetBytes(body);
        string head = string.Create(CultureInfo.InvariantCulture, $"RTSP/1.0 {code} {reason}\r\nCSeq: {cseq}\r\n{headers}")
            + (content.Length > 0 ? string.Create(CultureInfo.InvariantCulture, $"Content-Length: {content.Length}\r\n") : string.Empty)
            + "\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), stop);
        if (content.Length > 0)
        {
            await stream.WriteAsync(content, stop);
        }
    }

    /// <summary>One RTSP request (<paramref name="Method"/>, <paramref name="Target"/>, its headers), or one interleaved packet (<paramref name="Channel"/>).</summary>
    private sealed record RtspMessage(string Method, string Target, IReadOnlyDictionary<string, string> Headers, byte[] Body, byte[] Raw, int? Channel)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out string? value) ? value : null;
    }

    /// <summary>Reads RTSP requests and interleaved packets from one connection.</summary>
    private sealed class RtspReader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _start;
        private int _end;

        /// <summary>The bytes read and not taken yet; the reader is done after this.</summary>
        public ReadOnlyMemory<byte> TakeBuffered()
        {
            ReadOnlyMemory<byte> rest = _buffer.AsMemory(_start, _end - _start);
            _start = _end;
            return rest.ToArray();
        }

        public async Task<RtspMessage?> ReadAsync(CancellationToken stop)
        {
            if (!await FillAsync(1, stop))
            {
                return null;
            }

            if (_buffer[_start] == (byte)'$')
            {
                if (!await FillAsync(4, stop))
                {
                    return null;
                }

                int channel = _buffer[_start + 1];
                int length = (_buffer[_start + 2] << 8) | _buffer[_start + 3];
                if (!await FillAsync(4 + length, stop))
                {
                    return null;
                }

                byte[] packet = _buffer.AsSpan(_start + 4, length).ToArray();
                _start += 4 + length;
                return new RtspMessage(string.Empty, string.Empty, new Dictionary<string, string>(), packet, [], channel);
            }

            int headEnd;
            while ((headEnd = _buffer.AsSpan(_start, _end - _start).IndexOf("\r\n\r\n"u8)) < 0)
            {
                if (_end - _start >= MaxHeadBytes || !await FillAsync(_end - _start + 1, stop))
                {
                    return null;
                }
            }

            string head = Encoding.ASCII.GetString(_buffer, _start, headEnd);
            string[] lines = head.Split("\r\n");
            string[] first = lines[0].Split(' ');
            if (first.Length < 3)
            {
                throw new FormatException("Not an RTSP request line.");
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
            }

            int bodyLength = headers.TryGetValue("Content-Length", out string? text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
            int total = headEnd + 4 + bodyLength;
            if (bodyLength > MaxHeadBytes || !await FillAsync(total, stop))
            {
                return null;
            }

            byte[] raw = _buffer.AsSpan(_start, total).ToArray();
            byte[] body = raw.AsSpan(headEnd + 4).ToArray();
            _start += total;
            return new RtspMessage(first[0], first[1], headers, body, raw, null);
        }

        /// <summary>Reads until at least <paramref name="count"/> bytes are buffered. False when the connection ended first.</summary>
        private async Task<bool> FillAsync(int count, CancellationToken stop)
        {
            if (count > _buffer.Length)
            {
                return false;
            }

            if (_start + count > _buffer.Length)
            {
                Array.Copy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }

            while (_end - _start < count)
            {
                int read = await stream.ReadAsync(_buffer.AsMemory(_end), stop);
                if (read == 0)
                {
                    return false;
                }

                _end += read;
            }

            return true;
        }
    }
}
