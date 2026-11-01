using Bullseye.Contracts.Ai;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.SystemHealth;

/// <summary>What the last sample saw, whole: one reading replaced at once, so a reader never mixes two samples.</summary>
public sealed record SystemFactsReading(HostSnapshot? Host, Wire.StatusReply? Media, AiStatusReply? Ai, string? Processor, long? LinkBitsPerSecond, long UnixMs);

/// <summary>
/// The latest facts of the box for the system page: the host figures, the media core's and the AI host's status as last
/// answered (null when away, or detection off), the processor's name and the link speed. Written by <see cref="SystemSampler"/>
/// every sample. Read <see cref="Latest"/> once to get figures of the same sample. Thread-safe.
/// </summary>
public sealed class SystemFacts
{
    private SystemFactsReading _latest = new(null, null, null, null, null, 0);

    /// <summary>The last sample's facts; all null with time 0 before the first sample.</summary>
    public SystemFactsReading Latest => Volatile.Read(ref _latest);

    public HostSnapshot? Host => Latest.Host;

    public Wire.StatusReply? Media => Latest.Media;

    public AiStatusReply? Ai => Latest.Ai;

    public string? Processor => Latest.Processor;

    public long? LinkBitsPerSecond => Latest.LinkBitsPerSecond;

    public long UnixMs => Latest.UnixMs;

    internal void Set(SystemFactsReading reading) => Volatile.Write(ref _latest, reading);
}
