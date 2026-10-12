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

    /// <param name="clock">The process-wide clock.</param>
    /// <param name="video">The video timeline to continue, or null to start a new one.</param>
    public RtspStreamTimelines(UnifiedClock clock, StreamTimeline? video = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        Video = video ?? new StreamTimeline(clock);
    }

    public StreamTimeline Video { get; }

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
                _audio = new StreamTimeline(_clock, clockRate);
                _audioClockRate = clockRate;
            }

            return _audio;
        }
    }
}
