using System.Buffers.Binary;
using System.Security.Cryptography;
using Bullseye.Media.Domain;
using Microsoft.Extensions.Logging;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>The backchannel could not be opened: the camera was not reached, refused the login or the session, or offers none.</summary>
public sealed class BackchannelUnavailableException : Exception
{
    public BackchannelUnavailableException()
    {
    }

    public BackchannelUnavailableException(string message)
        : base(message)
    {
    }

    public BackchannelUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Why the session ended before it played.</summary>
    public RtspEndReason Reason { get; init; } = RtspEndReason.Unusable;
}

/// <summary>
/// The ONVIF audio backchannel of one camera (Phase 1e, talk; D14): an RTSP session of its own to the stream address that offered it,
/// with <c>Require: www.onvif.org/ver20/backchannel</c> on every request. It sets up the camera's <c>sendonly</c> audio track alone,
/// plays, and sends what it is given as RTP over the RTSP connection, one packet per call. The recording session never sees the header:
/// this is another connection, opened only while someone talks. The login is the recording session's code (digest, the login policy).
/// </summary>
public sealed class BackchannelSession : IBackchannelSender
{
    private const int RtpHeaderBytes = 12;

    private readonly RtspStreamSession _session;
    private readonly Task<RtspSessionEnd> _running;
    private readonly CancellationTokenSource _stop;
    private readonly ILogger _logger;
    private readonly string _camera;
    private readonly uint _ssrc;
    private ushort _sequence;
    private uint _timestamp;
    private long _packets;
    private bool _talkspurtStarted;
    private int _disposed;

    private BackchannelSession(RtspStreamSession session, Task<RtspSessionEnd> running, CancellationTokenSource stop, AudioTrackDescription track, ILogger logger, string camera)
    {
        _session = session;
        _running = running;
        _stop = stop;
        _logger = logger;
        _camera = camera;
        Track = track;
        Span<byte> random = stackalloc byte[10];
        RandomNumberGenerator.Fill(random);
        _ssrc = BinaryPrimitives.ReadUInt32BigEndian(random);
        _sequence = BinaryPrimitives.ReadUInt16BigEndian(random[4..]);
        _timestamp = BinaryPrimitives.ReadUInt32BigEndian(random[6..]);
    }

    /// <summary>The backchannel the camera described: its codec, payload type and clock rate.</summary>
    public AudioTrackDescription Track { get; }

    /// <summary>Completes when the session has ended, whoever ended it.</summary>
    public Task<RtspSessionEnd> Ended => _session.Ended;

    /// <summary>
    /// Opens the backchannel of <paramref name="options"/>' address: the address, the login, <see cref="RtspStreamOptions.HandshakeTimeout"/>
    /// (for the handshake and for each send), <see cref="RtspStreamOptions.SilenceTimeout"/> (how long it lives with nothing sent and
    /// nothing answered), <see cref="RtspStreamOptions.KeepAliveInterval"/> and <see cref="RtspStreamOptions.MayConnectTo"/> are read.
    /// </summary>
    /// <exception cref="BackchannelUnavailableException">It could not be opened; nothing stays open.</exception>
    public static Task<BackchannelSession> OpenAsync(RtspStreamOptions options, TimeProvider time, ILogger logger, CancellationToken cancellation) =>
        OpenAsync(options, time, logger, connect: null, cancellation);

    /// <summary>As above, through <paramref name="connect"/> instead of a TCP connection when it is given (tests).</summary>
    internal static async Task<BackchannelSession> OpenAsync(
        RtspStreamOptions options,
        TimeProvider time,
        ILogger logger,
        Func<ChallengeSniffer, global::Rtsp.IRtspTransport>? connect,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        var session = new RtspStreamSession(options, new RtspStreamTimelines(new UnifiedClock(time)), new RtspStreamCallbacks(), time, logger)
        {
            Backchannel = true,
            ConnectOverride = connect,
        };
        var stop = new CancellationTokenSource();
        Task<RtspSessionEnd> running = session.RunAsync(stop.Token);
        try
        {
            Task first = await Task.WhenAny(session.Playing, session.Ended).WaitAsync(cancellation).ConfigureAwait(false);
            if (first == session.Playing && session.BackchannelTrack is { } track && !session.Ended.IsCompleted)
            {
                IngestLog.BackchannelPlaying(logger, options.CameraId, track.Codec, track.ClockRate);
                return new BackchannelSession(session, running, stop, track, logger, options.CameraId);
            }
        }
        catch (OperationCanceledException)
        {
            await StopAsync(session, running, stop).ConfigureAwait(false);
            throw;
        }

        RtspSessionEnd end = await StopAsync(session, running, stop).ConfigureAwait(false);
        IngestLog.BackchannelRefused(logger, options.CameraId, end.Reason, end.Detail);
        throw new BackchannelUnavailableException("The camera's backchannel could not be opened.") { Reason = end.Reason };
    }

    /// <summary>
    /// Sends <paramref name="encoded"/> as one RTP packet, its timestamp advanced by the samples before it (one per byte of G.711, one per
    /// two bytes of 16-bit PCM). The first packet carries the marker bit.
    /// </summary>
    /// <exception cref="IOException">The session is over.</exception>
    public ValueTask SendAsync(ReadOnlyMemory<byte> encoded, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new IOException("The backchannel is closed.");
        }

        byte[] packet = Packet(encoded.Span);
        if (!_session.SendBackchannel(packet))
        {
            throw new IOException("The backchannel's session is over.");
        }

        _packets++;
        return ValueTask.CompletedTask;
    }

    /// <summary>Says goodbye to the camera (TEARDOWN) and closes the connection.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        RtspSessionEnd end = await StopAsync(_session, _running, _stop).ConfigureAwait(false);
        IngestLog.BackchannelEnded(_logger, _camera, end.Reason, _packets);
    }

    /// <summary>One RTP packet of <paramref name="payload"/>; the counters move on.</summary>
    internal byte[] Packet(ReadOnlySpan<byte> payload)
    {
        byte[] packet = new byte[RtpHeaderBytes + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)((_talkspurtStarted ? 0 : 0x80) | (Track.PayloadType & 0x7F));
        _talkspurtStarted = true;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), _sequence);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), _timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), _ssrc);
        payload.CopyTo(packet.AsSpan(RtpHeaderBytes));
        _sequence++;
        _timestamp += (uint)(IsSixteenBit(Track.Codec) ? payload.Length / 2 : payload.Length);
        return packet;
    }

    private static bool IsSixteenBit(string codec) => codec.StartsWith("L16", StringComparison.OrdinalIgnoreCase);

    private static async Task<RtspSessionEnd> StopAsync(RtspStreamSession session, Task<RtspSessionEnd> running, CancellationTokenSource stop)
    {
        await stop.CancelAsync().ConfigureAwait(false);
        RtspSessionEnd end = await running.ConfigureAwait(false);
        session.Dispose();
        stop.Dispose();
        return end;
    }
}
