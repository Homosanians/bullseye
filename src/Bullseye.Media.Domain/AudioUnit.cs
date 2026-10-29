namespace Bullseye.Media.Domain;

/// <summary>
/// A stream's audio format. <paramref name="Codec"/> is <c>PCMA</c>, <c>PCMU</c>, <c>AAC</c>, <c>OPUS</c> or
/// <c>G726-16</c> to <c>G726-40</c>; <paramref name="SampleRate"/> is in hertz, 48,000 for Opus whatever it was
/// encoded from. Configuration is the AAC AudioSpecificConfig, the Opus head, or empty.
/// </summary>
public sealed record AudioFormat(string Codec, int SampleRate, int Channels, ReadOnlyMemory<byte> Configuration);

/// <summary>
/// One encoded audio frame on the unified timeline. Samples is the frame's length at the format's rate.
/// <paramref name="Data"/> must not be changed after the unit is handed over.
/// </summary>
public sealed record AudioUnit(MediaTime Time, int Samples, ReadOnlyMemory<byte> Data)
{
    /// <summary>
    /// True when the timeline gave this frame its time by setting it from the clock, not by counting on from the frame
    /// before it, as <see cref="AccessUnit.TimelineBroke"/> says of video.
    /// </summary>
    public bool TimelineBroke { get; init; }
}
