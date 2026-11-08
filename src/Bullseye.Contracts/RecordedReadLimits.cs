namespace Bullseye.Contracts.Media;

/// <summary>
/// The sizes both ends of <c>ReadRecorded</c> (Phase 1f D4) agree on. The media core sends no access unit larger than
/// <see cref="MaxUnitBytes"/> (the fragment that holds one is passed over and counted in <c>fragments_skipped</c>), so a
/// batch is never larger than <see cref="MaxMessageBytes"/>, which the AI host's channel takes as its receive limit.
/// </summary>
public static class RecordedReadLimits
{
    /// <summary>The largest access unit sent: far above any keyframe of an 8 MP camera.</summary>
    public const int MaxUnitBytes = 15 * 1024 * 1024;

    /// <summary>The largest batch: one unit of <see cref="MaxUnitBytes"/> with the parameter sets and the framing.</summary>
    public const int MaxMessageBytes = 16 * 1024 * 1024;
}
