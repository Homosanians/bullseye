using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The timelines of one stream. They outlive its sessions: a session that replaces a dead
/// one restarts and then maps onto the same instances, so time never goes backward across
/// a reconnect.
/// Video and audio have separate RTP clocks and so separate timelines.
/// </summary>
public sealed class RtspStreamTimelines
{
    private readonly UnifiedClock _clock;
    private readonly Lock _gate = new();
    private StreamTimeline? _audio;
    private int _audioClockRate;
    private TimestampPolicy _policy;

    /// <param name="clock">The process-wide clock.</param>
    /// <param name="video">The video timeline to continue, or null to start a new one.</param>
    public RtspStreamTimelines(UnifiedClock clock, StreamTimeline? video = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        Video = video ?? new StreamTimeline(clock);
        _policy = Video.Policy;
    }

    public StreamTimeline Video { get; }

    private long _videoDriftTicks;
    private int _videoDriftSeen;

    /// <summary>Says how far the video timeline is from the clock at the newest video frame (the stats overlay shows it). One write per frame.</summary>
    public void NoteVideoDrift(TimeSpan drift)
    {
        Volatile.Write(ref _videoDriftTicks, drift.Ticks);
        Volatile.Write(ref _videoDriftSeen, 1);
    }

    /// <summary>The drift last noted; null before the first video frame. May be read from any thread.</summary>
    public TimeSpan? VideoDrift => Volatile.Read(ref _videoDriftSeen) == 0 ? null : TimeSpan.FromTicks(Volatile.Read(ref _videoDriftTicks));

    /// <summary>
    /// <c>cameras.timestamps</c> for both tracks. May be set from any thread; it takes effect at the next keyframe of the
    /// stream, and for audio at its next frame.
    /// </summary>
    public TimestampPolicy Policy
    {
        get => Video.Policy;
        set
        {
            Video.Policy = value;
            lock (_gate)
            {
                _policy = value;
                if (_audio is not null)
                {
                    _audio.Policy = value;
                }
            }
        }
    }

    /// <summary>
    /// What is done about the camera's clock: the video's when that is corrected, else the audio's. May be read from any
    /// thread. The media rate is that of the track that is named.
    /// </summary>
    public ClockCorrection Correction
    {
        get
        {
            ClockCorrection video = Video.Correction;
            if (video.IsActive)
            {
                return video;
            }

            lock (_gate)
            {
                return _audio?.Correction ?? ClockCorrection.None;
            }
        }
    }

    /// <summary>When the clock of a track was last told of in the log, so that it is told of again every hour and not at every session.</summary>
    internal LineLimit VideoCorrectionLine;

    internal LineLimit AudioCorrectionLine;

    /// <summary>
    /// Called when a new session begins. A camera's RTP timestamps start anywhere in each
    /// session, so the first one of every track is anchored to the clock again instead of
    /// being compared with the old session's.
    /// </summary>
    public void Restart()
    {
        Video.Restart();
        lock (_gate)
        {
            _audio?.Restart();
        }
    }

    /// <summary>
    /// The audio timeline for a clock rate: 8,000 for G.711, the sample rate for AAC. Only the
    /// current one is kept: when the camera's audio changes to another rate, the timeline for
    /// the old rate is dropped and a later return to that rate starts a new one.
    /// </summary>
    public StreamTimeline Audio(int clockRate)
    {
        lock (_gate)
        {
            if (_audio is null || _audioClockRate != clockRate)
            {
                // Never before a time the old timeline handed out: the new one starts at the clock,
                // which the old one followed.
                // The audio follows the video's decision (one camera, one clock): it measures nothing itself, so a change of
                // its clock rate loses nothing of what was learnt, and the two tracks are never treated differently.
                _audio = new StreamTimeline(_clock, clockRate, policy: _policy, leader: Video);
                _audioClockRate = clockRate;
            }

            return _audio;
        }
    }
}
