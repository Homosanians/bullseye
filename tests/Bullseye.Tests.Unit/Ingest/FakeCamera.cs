using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Threading.Channels;
using Rtsp;

namespace Bullseye.Tests.Unit.Ingest;

/// <summary>
/// A camera made of memory: the transport a session talks through, answering OPTIONS,
/// DESCRIBE, SETUP, PLAY and TEARDOWN the way a camera with one H.264 track does, and
/// sending whatever interleaved packets the test pushes. No socket is involved. It can
/// lose the connection without closing it, and it can stop reading, which blocks the
/// session's writes the way a full socket does.
/// </summary>
internal sealed class FakeCamera : IRtspTransport, IDisposable
{
    private const string Description =
        "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=Stream\r\nt=0 0\r\n" +
        "m=video 0 RTP/AVP 96\r\na=rtpmap:96 H264/90000\r\n" +
        "a=fmtp:96 packetization-mode=1; sprop-parameter-sets=Z0IACoA=,aM4B\r\na=control:trackID=0\r\n";

    private readonly Channel<byte[]> _toSession = Channel.CreateUnbounded<byte[]>();
    private readonly ManualResetEventSlim _reading = new(initialState: true);
    private readonly TaskCompletionSource _playing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _writeBlocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _receiverReport = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<byte> _received = [];
    private readonly Lock _gate = new();
    private readonly CameraStream _stream;
    private volatile bool _connected = true;
    private volatile bool _closed;
    private volatile bool _failInterleaved;
    private uint _commands;
    private ushort _sequence;
    private bool _sessionGiven;

    public FakeCamera()
    {
        _stream = new CameraStream(this);
    }

    /// <summary>Completes once the camera has answered PLAY.</summary>
    public Task Playing => _playing.Task;

    /// <summary>Completes once a write of the session is stuck because the camera stopped reading.</summary>
    public Task WriteBlocked => _writeBlocked.Task;

    /// <summary>Completes once the session has sent a receiver report.</summary>
    public Task ReceiverReport => _receiverReport.Task;

    public List<string> Requests { get; } = [];

    /// <summary>
    /// Answers 454 Session Not Found to any request that carries a Session header before a SETUP answer gave one, or that names
    /// another session: what a strict camera does, empty header included.
    /// </summary>
    public bool RefusesUnknownSessions { get; set; }

    public int ReceiverReports { get; private set; }

    public bool WasClosed => _closed;

    public IPEndPoint RemoteEndPoint { get; } = new(IPAddress.Loopback, 554);

    public IPEndPoint LocalEndPoint { get; } = new(IPAddress.Loopback, 50000);

    public bool Connected => _connected;

    public Stream GetStream() => _stream;

    public uint NextCommandIndex() => ++_commands;

    public void Reconnect() => throw new NotSupportedException();

    public void Close()
    {
        _connected = false;
        _closed = true;
        _toSession.Writer.TryComplete();
        _reading.Set();
    }

    public void Dispose()
    {
        Close();
        _reading.Dispose();
    }

    /// <summary>The connection is gone but nothing closed it: what a pulled cable looks like to the library.</summary>
    public void LoseConnection() => _connected = false;

    /// <summary>
    /// From now on a write of interleaved data (a receiver report) throws an exception of a type
    /// nothing expects, as the library itself does when it finds the connection gone. The
    /// connection stays up otherwise, so nothing else can end the session first.
    /// </summary>
    public void FailInterleavedWrites() => _failInterleaved = true;

    /// <summary>The camera stops taking bytes: every write of the session blocks from now on.</summary>
    public void StopReading() => _reading.Reset();

    /// <summary>One video frame in one RTP packet on the video channel.</summary>
    public void SendFrame(uint timestamp, params byte[] nal)
    {
        byte[] packet = new byte[12 + nal.Length];
        packet[0] = 0x80;
        packet[1] = 96 | 0x80;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), _sequence++);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), timestamp);
        nal.CopyTo(packet, 12);
        SendInterleaved(0, packet);
    }

    /// <summary>A sender report on the video control channel, which the session answers with a receiver report.</summary>
    public void SendSenderReport()
    {
        byte[] packet = new byte[28];
        packet[0] = 0x80;
        packet[1] = 200;
        packet[3] = 6;
        SendInterleaved(1, packet);
    }

    private void SendInterleaved(int channel, byte[] packet)
    {
        byte[] framed = new byte[4 + packet.Length];
        framed[0] = (byte)'$';
        framed[1] = (byte)channel;
        BinaryPrimitives.WriteUInt16BigEndian(framed.AsSpan(2), (ushort)packet.Length);
        packet.CopyTo(framed, 4);
        _toSession.Writer.TryWrite(framed);
    }

    private void Receive(ReadOnlySpan<byte> written)
    {
        if (!_reading.IsSet)
        {
            _writeBlocked.TrySetResult();
        }

        _reading.Wait();
        if (_closed)
        {
            throw new IOException("The connection was closed.");
        }

        if (_failInterleaved && written.Length > 0 && written[0] == (byte)'$')
        {
            throw new CameraGoneException();
        }

        lock (_gate)
        {
            _received.AddRange(written);
            while (TakeOne())
            {
            }
        }
    }

    private bool TakeOne()
    {
        if (_received.Count == 0)
        {
            return false;
        }

        if (_received[0] == (byte)'$')
        {
            if (_received.Count < 4 || _received.Count < 4 + ((_received[2] << 8) | _received[3]))
            {
                return false;
            }

            _received.RemoveRange(0, 4 + ((_received[2] << 8) | _received[3]));
            ReceiverReports++;
            _receiverReport.TrySetResult();
            return true;
        }

        string text = Encoding.ASCII.GetString([.. _received]);
        int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (end < 0)
        {
            return false;
        }

        _received.RemoveRange(0, end + 4);
        Answer(text[..end]);
        return true;
    }

    private void Answer(string request)
    {
        Requests.Add(request);
        string method = request.Split(' ', 2)[0];
        string sequence = request.Split("\r\n").First(line => line.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase))[5..].Trim();
        string? session = request.Split("\r\n").FirstOrDefault(line => line.StartsWith("Session:", StringComparison.OrdinalIgnoreCase));
        if (RefusesUnknownSessions && session is not null && (!_sessionGiven || session[8..].Trim() != "12345678"))
        {
            _toSession.Writer.TryWrite(Encoding.ASCII.GetBytes($"RTSP/1.0 454 Session Not Found\r\nCSeq: {sequence}\r\n\r\n"));
            return;
        }

        _sessionGiven |= method == "SETUP";
        string head = $"RTSP/1.0 200 OK\r\nCSeq: {sequence}\r\n";
        string answer = method switch
        {
            "OPTIONS" => head + "Public: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN, GET_PARAMETER\r\n\r\n",
            "DESCRIBE" => head + $"Content-Type: application/sdp\r\nContent-Length: {Description.Length}\r\n\r\n{Description}",
            "SETUP" => head + "Session: 12345678;timeout=60\r\nTransport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n\r\n",
            _ => head + "Session: 12345678\r\n\r\n",
        };
        _toSession.Writer.TryWrite(Encoding.ASCII.GetBytes(answer));
        if (method == "PLAY")
        {
            _playing.TrySetResult();
        }
    }

    /// <summary>Derives from nothing but Exception on purpose: no filter written for I/O errors matches it.</summary>
    internal sealed class CameraGoneException() : Exception("The camera is gone.");

    private sealed class CameraStream(FakeCamera camera) : Stream
    {
        private byte[] _current = [];
        private int _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_position == _current.Length)
            {
                if (!await camera._toSession.Reader.WaitToReadAsync(cancellationToken) || !camera._toSession.Reader.TryRead(out byte[]? next))
                {
                    return 0;
                }

                _current = next;
                _position = 0;
            }

            int count = Math.Min(buffer.Length, _current.Length - _position);
            _current.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Write(ReadOnlySpan<byte> buffer) => camera.Receive(buffer);

        public override void Write(byte[] buffer, int offset, int count) => camera.Receive(buffer.AsSpan(offset, count));

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            camera.Receive(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            camera.Receive(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
