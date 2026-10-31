using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Bullseye.Media.Recording;

namespace Bullseye.Media.Host;

/// <summary>
/// What one stream is doing right now. <paramref name="Codec"/> is the MediaSource codec string
/// (<c>avc1.64001F</c>), null with zero width and height until a keyframe was seen.
/// <paramref name="StoppedReason"/> is set when the stream stopped for good, as after a refused login.
/// <paramref name="FramesDropped"/> counts every frame received and not recorded, whatever the reason;
/// <see cref="SlowDisk"/> says how many of them a slow disk cost and whether it does now.
/// </summary>
public sealed record StreamStatus(
    string CameraId,
    StreamRole Role,
    StreamState State,
    string? Codec,
    int Width,
    int Height,
    StreamMeasurement Measured,
    long Reconnects,
    long FramesDropped,
    long StorageFailures,
    string? StoppedReason)
{
    /// <summary>What the shared write-queue budget cost this stream (the "disk too slow" of the timeline and the health indicator).</summary>
    public SlowDiskState SlowDisk { get; init; }

    /// <summary>What is done about the camera's media clock: none, its timestamps scaled by a measured rate, or frames stamped by arrival.</summary>
    public ClockCorrection ClockCorrection { get; init; } = ClockCorrection.None;

    /// <summary>How many frames the camera sent since the stream was started (task 88, stats overlay).</summary>
    public long FramesReceived { get; init; }

    /// <summary>How many frames reached a segment file since the stream was started.</summary>
    public long FramesWritten { get; init; }

    /// <summary>The camera's timeline minus the box's clock at the newest video frame, in milliseconds; null before the first frame.</summary>
    public double? ClockDriftMilliseconds { get; init; }

    /// <summary>The last stall the recorder marked as a gap; null when there has been none.</summary>
    public StallMark? LastStall { get; init; }

    /// <summary>How many live viewers are given this stream's frames now.</summary>
    public int LiveViewers { get; init; }

    /// <summary>The most bytes waiting for one live viewer: the slowest viewer's send queue.</summary>
    public long LiveWaitingBytes { get; init; }

    /// <summary>How many live viewers were ended as too slow since the stream was started.</summary>
    public long LiveViewersTooSlow { get; init; }

    /// <summary>
    /// The audio the session receives (<c>PCMA</c>, <c>PCMU</c>, <c>AAC</c>, <c>OPUS</c>, <c>G726-16</c> to <c>G726-40</c>),
    /// <c>unsupported:</c> and the encoding for a track the camera described and the driver cannot read, or empty for none.
    /// </summary>
    public string AudioCodec { get; init; } = string.Empty;

    /// <summary>The audio's sample rate in hertz; 0 when no audio is received.</summary>
    public int AudioSampleRate { get; init; }

    /// <summary>The audio's channels; 0 when no audio is received.</summary>
    public int AudioChannels { get; init; }

    /// <summary>Audio frames dropped before the disk; 0 until audio is recorded.</summary>
    public long AudioFramesDropped { get; init; }

    /// <summary>Audio frames received from the camera since the stream was started.</summary>
    public long AudioFramesReceived { get; init; }

    /// <summary>The audio's bits per second over the last seconds; null until two audio frames of the session were received.</summary>
    public double? AudioBitsPerSecond { get; init; }

    /// <summary>Silent frames the recorder wrote where the camera sent no audio (D9).</summary>
    public long AudioFramesFilled { get; init; }

    /// <summary>The segment being written has an audio track.</summary>
    public bool AudioRecorded { get; init; }

    /// <summary>Live audio listeners given the camera's audio as it came, not through a transcode.</summary>
    public int AudioListeners { get; init; }

    /// <summary>The live audio transcodes of this stream that run now.</summary>
    public IReadOnlyList<AudioTranscodeStats> AudioTranscodes { get; init; } = [];
}

/// <summary>
/// What the shared write-queue budget cost one stream since its pipeline was made. Times are of the
/// stream's timeline, in UTC.
/// </summary>
/// <param name="Dropping">A drop is in progress: frames are dropped now, until a keyframe fits.</param>
/// <param name="DroppingSince">When the drop in progress began; null when there is none.</param>
/// <param name="LastDropEnded">When the last drop that ended did: at the keyframe that fit, or at the stream's last dropped frame when its session or recording ended first. Null when none has.</param>
/// <param name="Drops">How many drops have ended.</param>
/// <param name="FramesDroppedSlowDisk">Frames dropped because the queues were full (the disk is too slow).</param>
/// <param name="FramesDroppedTooLarge">Frames dropped because the budget can never hold this stream's frame: a configuration problem, not the disk.</param>
/// <param name="FramesDroppedWriterStopped">Frames offered after the writing thread had stopped taking work.</param>
/// <param name="DropsBegun">How many drops have begun, the one in progress included; it only ever grows.</param>
/// <param name="SlowSince">When the newest episode of a slow disk began: its first drop, an episode being drops less than <see cref="RecordingFeed.SlowEpisodeGap"/> (5 minutes of stream time) apart. Null before any drop. It stays when the episode is over: whether it still is is for the reader to judge, by <paramref name="Dropping"/> and <paramref name="LastDropEnded"/>.</param>
public readonly record struct SlowDiskState(
    bool Dropping,
    DateTimeOffset? DroppingSince,
    DateTimeOffset? LastDropEnded,
    long Drops,
    long FramesDroppedSlowDisk,
    long FramesDroppedTooLarge,
    long FramesDroppedWriterStopped,
    long DropsBegun,
    DateTimeOffset? SlowSince);

/// <summary>
/// The shared write-queue budget as the media core has it: <see cref="Usage"/> is the budget's own snapshot,
/// whose priority is the one in effect (<see cref="WriteQueueBudget.PriorityFor"/>); <paramref name="Configured"/>
/// is the setting. <paramref name="QueuedBytes"/> adds up what every stream's feed says it has queued, the running
/// streams' and those still draining: once the queues are idle it equals <c>Usage.UsedBytes</c>, and a difference
/// that stays is a leak. <c>Usage.DoubleReleases</c> other than zero is a bug.
/// </summary>
public sealed record WriteQueueStatus(WriteQueueUsage Usage, WriteQueuePriority Configured, long QueuedBytes, int StreamsDropping);
