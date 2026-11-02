namespace Bullseye.Media.Retention;

/// <summary>How event footage is kept (<c>retention.event_mode</c>).</summary>
public enum EventFootageMode
{
    /// <summary>Event footage ages like any other footage, under either strategy. The starting value.</summary>
    Off,

    /// <summary>
    /// Event footage of a stream is kept up to that stream's days (<c>retention.event_hq_days</c>, <c>retention.event_lq_days</c>), and
    /// within them goes for space only after the stream's regular footage.
    /// </summary>
    Days,

    /// <summary>
    /// Event footage may hold at most <c>retention.event_space_percent</c> of the space allocated to recordings. Within it, it goes for space
    /// only after regular footage; past it, the oldest counts as regular.
    /// </summary>
    Share,
}

/// <summary>Which streams' event footage the mode keeps (<c>retention.event_quality</c>).</summary>
public enum EventFootageQuality
{
    /// <summary>
    /// Both streams. Under <see cref="EventFootageMode.Share"/> the share is split between them as the camera's own footage is, or by
    /// <c>retention.event_hq_share</c> when <c>retention.event_quality_own</c>. The starting value.
    /// </summary>
    Split,

    /// <summary>The main stream's only: the sub stream's event footage ages as regular footage.</summary>
    High,

    /// <summary>The sub stream's only: the main stream's event footage ages as regular footage.</summary>
    Low,
}
