using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>Which track of the stream something belongs to.</summary>
public enum RtspTrackKind
{
    Video,
    Audio,
}

/// <summary>
/// One encoded audio frame, exactly as the camera sent it. <paramref name="Codec"/> is
/// <c>PCMA</c>, <c>PCMU</c>, <c>AAC</c>, <c>OPUS</c> or <c>G726-16</c> to <c>G726-40</c>;
/// <paramref name="ClockRate"/> is the RTP clock rate of the track. Nothing is decoded: an
/// Opus frame is one Opus packet, a G.726 frame the code words of one RTP packet as packed there.
/// </summary>
public sealed record AudioFrame(MediaTime Time, string Codec, int ClockRate, ReadOnlyMemory<byte> Data)
{
    /// <summary>True when the timeline set this frame's time from the clock, as <see cref="AccessUnit.TimelineBroke"/>.</summary>
    public bool TimelineBroke { get; init; }
}

/// <summary>
/// The audio track a session set up. <paramref name="Configuration"/> is the AAC
/// AudioSpecificConfig from the description, or the Opus head the driver made for an Opus
/// track (<see cref="OpusDepacketizer.Head"/>); it is empty for G.711 and G.726.
/// </summary>
public sealed record RtspAudioTrack(string Codec, int ClockRate, ReadOnlyMemory<byte> Configuration)
{
    /// <summary>How many channels the track carries.</summary>
    public int Channels { get; init; } = 1;
}

/// <summary>What a session is about to deliver, known once the camera has described the stream.</summary>
public sealed record RtspStreamTracks(VideoCodec Video, RtspAudioTrack? Audio)
{
    /// <summary>
    /// <c>unsupported:</c> and the encoding's name when the camera described an audio track the driver
    /// cannot read, which is then not received; null otherwise.
    /// </summary>
    public string? UnsupportedAudio { get; init; }
}

/// <summary>
/// An RTCP sender report: the camera's own wall clock (<paramref name="NtpTime"/>) for one
/// RTP timestamp of one track, and where that timestamp lies on the track's timeline
/// (<paramref name="Time"/>), null while the track has no timeline yet. The timeline does not
/// follow the camera's clock; the difference of the two is what lines up two streams of one
/// camera, whose timelines are anchored apart (each at the arrival of its own first packet).
/// </summary>
public sealed record RtcpSenderReport(RtspTrackKind Track, DateTimeOffset NtpTime, uint RtpTimestamp, MediaTime? Time = null);

/// <summary>
/// Where a stream delivers what it receives. Every callback runs on the session's receive
/// thread, one at a time, so a slow callback delays the stream: hand the work on and return.
/// The order within a session is fixed: <see cref="Tracks"/> first, then video beginning
/// with a keyframe. <see cref="Tracks"/> is therefore the mark of a new session, the first
/// and every one after a reconnect: a consumer that writes files or fragments must start a
/// new one there, because the codec or its parameters may have changed and the frames
/// before and after do not join up. A callback that throws ends the stream for good with
/// <see cref="RtspEndReason.SinkFailed"/>.
/// </summary>
public sealed class RtspStreamCallbacks
{
    /// <summary>Called once per session, before its first frame: at the start and after every reconnect.</summary>
    public Action<RtspStreamTracks> Tracks { get; init; } = static _ => { };

    /// <summary>
    /// One call per video frame, in the order received. The first frame of every session is
    /// a keyframe with its parameter sets; frames the camera sent before it are dropped.
    /// </summary>
    public Action<AccessUnit> Video { get; init; } = static _ => { };

    public Action<AudioFrame> Audio { get; init; } = static _ => { };

    public Action<RtcpSenderReport> SenderReport { get; init; } = static _ => { };

    /// <summary>
    /// Called each time a session ends by itself, before any wait to reconnect. Not called when
    /// the caller cancels: the result of <see cref="RtspStreamReceiver.RunAsync"/> says that.
    /// </summary>
    public Action<RtspSessionEnd> SessionEnded { get; init; } = static _ => { };
}
