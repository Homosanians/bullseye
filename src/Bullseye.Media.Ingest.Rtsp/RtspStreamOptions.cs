using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// What is needed to pull one stream of one camera. Not a record on purpose: a record
/// prints every member, and this holds a password.
/// </summary>
public sealed class RtspStreamOptions
{
    /// <summary>Camera id, as used in segment paths. Goes into the logging scope.</summary>
    public required string CameraId { get; init; }

    public required StreamRole Role { get; init; }

    /// <summary>
    /// The <c>rtsp://</c> address. A user name and password may be given here or in
    /// <see cref="UserName"/> and <see cref="Password"/>; the properties win.
    /// </summary>
    public required Uri Address { get; init; }

    public string? UserName { get; init; }

    public string? Password { get; init; }

    /// <summary>Set to false to leave the audio track alone even when the camera offers one.</summary>
    public bool ReceiveAudio { get; init; } = true;

    /// <summary>
    /// For a backchannel: the codec and rate the voice is encoded in (PCMA, PCMU or L16). Its payload type is the one sent under when
    /// the camera offers it, so the codec and the number the camera reads it by are always a pair; null takes the best one offered.
    /// </summary>
    public (string Codec, int Rate)? BackchannelCodec { get; init; }

    /// <summary>
    /// The silence timeout of a stream that sets none: 20 s. The cameras this was built for
    /// send a keyframe as rarely as every 8 s, and the timeout has to span the wait for the
    /// first one with room to spare.
    /// </summary>
    public static TimeSpan DefaultSilenceTimeout { get; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// No video frame delivered for this long, once the stream plays, ends the session. Audio,
    /// RTCP and answers to keep-alives do not count: a camera whose video has stopped is dead
    /// for this purpose whatever else it still sends. Neither do frames dropped while waiting
    /// for the session's first keyframe, so a stream that never sends a keyframe is ended and
    /// connected to again instead of staying up empty.
    /// Set it per stream, and always longer than the stream's keyframe interval, not only its
    /// frame interval: a session delivers nothing until its first keyframe, and a timeout
    /// shorter than the wait for one would end every session before it began. A stream slower
    /// than one frame in this time (cameras go down to one frame every 16 s) needs it raised too.
    /// </summary>
    public TimeSpan SilenceTimeout { get; init; } = DefaultSilenceTimeout;

    /// <summary>
    /// The silence timeout as it is now, for a stream whose timeout may be changed while it is
    /// received: when set, a session asks it at every check of its watchdog instead of using
    /// <see cref="SilenceTimeout"/>, so a change needs no new connection. It must return at once.
    /// Null for a timeout that never changes.
    /// </summary>
    public Func<TimeSpan>? LiveSilenceTimeout { get; init; }

    /// <summary>
    /// The longest wait for the TCP connection and for each answer up to PLAY. It is separate
    /// from the silence timeout, which only counts once the stream plays, and shorter by
    /// default: a camera answers a request within a second or two even while it starts an
    /// encoder, whereas the first keyframe of a stream can take many seconds to come.
    /// </summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The most bytes one video frame may hold while its packets are collected. A frame that
    /// passes it without ending is thrown away, so a camera that never ends a frame cannot
    /// use up the memory. Far above any real keyframe.
    /// </summary>
    public int MaxFrameBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>
    /// The longest gap between keep-alive requests. A camera that announces a shorter session
    /// timeout is pinged at half that timeout instead.
    /// </summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The first wait before reconnecting; it doubles after every failed attempt.</summary>
    public TimeSpan InitialRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The cap on the wait. Low, because backoff after the camera returns is lost footage.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Which addresses the session may connect to; null for any. When set, the host is resolved at every connect and
    /// only the addresses this allows are dialled, so a name that resolves elsewhere since it was checked reaches
    /// nothing; when none is allowed the session ends as <see cref="RtspEndReason.Refused"/> without a connection,
    /// and is tried again like any refusal. It must return at once and not throw.
    /// </summary>
    public Func<System.Net.IPAddress, bool>? MayConnectTo { get; init; }

    /// <summary>
    /// The cameras that have offered Digest, shared by every stream of the process, so one that offered it once is never
    /// answered with Basic afterwards, by this stream or another, in this session or a later one; null remembers nothing.
    /// </summary>
    public DigestOffers? DigestOffers { get; init; }

    /// <summary>The stream role as it appears in logs and paths.</summary>
    public string RoleName => Role == StreamRole.Main ? "main" : "sub";
}
