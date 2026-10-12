using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>Which track of the stream something belongs to.</summary>
public enum RtspTrackKind
{
    Video,
    Audio,
}

/// <summary>
/// One encoded audio frame, exactly as the camera sent it. <paramref name="Codec"/> is
/// <c>PCMA</c>, <c>PCMU</c> or <c>AAC</c>; <paramref name="ClockRate"/> is the RTP clock
/// rate of the track. Nothing is decoded.
/// </summary>
public sealed record AudioFrame(MediaTime Time, string Codec, int ClockRate, ReadOnlyMemory<byte> Data);

/// <summary>
/// The audio track a session set up. <paramref name="Configuration"/> is the AAC
/// AudioSpecificConfig from the description; it is empty for G.711.
/// </summary>
public sealed record RtspAudioTrack(string Codec, int ClockRate, ReadOnlyMemory<byte> Configuration);

/// <summary>What a session is about to deliver, known once the camera has described the stream.</summary>
public sealed record RtspStreamTracks(VideoCodec Video, RtspAudioTrack? Audio);

/// <summary>
/// An RTCP sender report: the camera's own wall clock (<paramref name="NtpTime"/>) for one
/// RTP timestamp of one track. Reported as received; the timeline does not use it yet.
/// </summary>
public sealed record RtcpSenderReport(RtspTrackKind Track, DateTimeOffset NtpTime, uint RtpTimestamp);

/// <summary>
/// Where a stream delivers what it receives. Every callback runs on the session's receive
/// thread, one at a time, so a slow callback delays the stream: hand the work on and return.
/// </summary>
public sealed class RtspStreamCallbacks
{
    /// <summary>Called once per session, before its first frame. Also after every reconnect.</summary>
    public Action<RtspStreamTracks> Tracks { get; init; } = static _ => { };

    /// <summary>One call per video frame, in the order received.</summary>
    public Action<AccessUnit> Video { get; init; } = static _ => { };

    public Action<AudioFrame> Audio { get; init; } = static _ => { };

    public Action<RtcpSenderReport> SenderReport { get; init; } = static _ => { };

    /// <summary>Called each time a session ends, before any wait to reconnect.</summary>
    public Action<RtspSessionEnd> SessionEnded { get; init; } = static _ => { };
}
