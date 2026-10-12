using Bullseye.Media.Domain;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The timelines of one stream. They outlive its sessions: a session that replaces a dead
/// one maps onto the same instances, so time never goes backward across a reconnect.
/// Video and audio have separate RTP clocks and so separate timelines.
/// </summary>
public sealed class RtspStreamTimelines
{
    private readonly UnifiedClock _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, StreamTimeline> _audio = [];

    /// <param name="clock">The process-wide clock.</param>
    /// <param name="video">The video timeline to continue, or null to start a new one.</param>
    public RtspStreamTimelines(UnifiedClock clock, StreamTimeline? video = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        Video = video ?? new StreamTimeline(clock);
    }

    public StreamTimeline Video { get; }

    /// <summary>The audio timeline for a clock rate: 8,000 for G.711, the sample rate for AAC.</summary>
    public StreamTimeline Audio(int clockRate)
    {
        lock (_gate)
        {
            if (!_audio.TryGetValue(clockRate, out StreamTimeline? timeline))
            {
                timeline = new StreamTimeline(_clock, clockRate);
                _audio.Add(clockRate, timeline);
            }

            return timeline;
        }
    }
}
