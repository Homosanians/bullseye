namespace Bullseye.Media.Domain;

/// <summary>Why Bullseye was down between two runs, as the journal of the run before tells it.</summary>
public enum OutageReason
{
    /// <summary>The run before stopped cleanly, and the same version started again.</summary>
    Stopped,

    /// <summary>The run before stopped cleanly, and another version started: an update.</summary>
    Updated,

    /// <summary>The run before left no stop mark, and the machine booted again since: the power went.</summary>
    LostPower,

    /// <summary>The run before left no stop mark on the same boot (or the boot cannot be told): killed or crashed.</summary>
    StoppedUnexpectedly,
}

/// <summary>A time Bullseye was down, from the last sign of the run before to the start of this one.</summary>
/// <param name="Id">16 lower-case hex digits, chosen when the outage is worked out; the control plane acknowledges it by this.</param>
/// <param name="FromVersion">The version of the run before.</param>
/// <param name="ToVersion">The version that started after the outage.</param>
public sealed record Outage(string Id, DateTimeOffset StartUtc, DateTimeOffset EndUtc, OutageReason Reason, string? FromVersion, string? ToVersion);

/// <summary>
/// What a run leaves on the disk about itself: when it was last alive, which version and boot it was, when it stopped
/// cleanly (null until then), and the outages the control plane has not acknowledged yet.
/// </summary>
public sealed record RunJournal(DateTimeOffset HeartbeatUtc, string Version, string? BootId, DateTimeOffset? StoppedUtc, IReadOnlyList<Outage> Pending);

/// <summary>Works out from the journal of the run before the outage that ended with this start.</summary>
public static class OutageReckoning
{
    /// <summary>How often a run writes that it is alive. A stop without a mark is placed at the last of these.</summary>
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The most outages a journal holds unacknowledged; past it the oldest is dropped. A newer media core beside an older
    /// control plane is never acknowledged, and its journal must not grow without end.
    /// </summary>
    public const int MaxPending = 50;

    /// <summary>
    /// The outage that ended at <paramref name="startedUtc"/>. It starts at the stop mark, or at the last heartbeat when
    /// there is none. A clean stop is <see cref="OutageReason.Updated"/> when the version (compared whole, ordinal) changed,
    /// else <see cref="OutageReason.Stopped"/>. Without a stop mark, two boot ids both known and unequal are
    /// <see cref="OutageReason.LostPower"/>; anything else is <see cref="OutageReason.StoppedUnexpectedly"/>.
    /// </summary>
    /// <param name="id">The new outage's id, chosen by the caller: 16 lower-case hex digits.</param>
    /// <returns>
    /// Null when there was no journal before, or when <paramref name="startedUtc"/> is earlier than what the journal holds
    /// (the clock is behind: it is worked out again later, once the clock has passed it).
    /// </returns>
    public static Outage? Reckon(RunJournal? previous, string version, string? bootId, DateTimeOffset startedUtc, string id)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(id);
        if (previous is null)
        {
            return null;
        }

        DateTimeOffset start = previous.StoppedUtc ?? previous.HeartbeatUtc;
        if (startedUtc < previous.HeartbeatUtc || startedUtc < start)
        {
            return null;
        }

        OutageReason reason;
        if (previous.StoppedUtc is not null)
        {
            reason = string.Equals(previous.Version, version, StringComparison.Ordinal) ? OutageReason.Stopped : OutageReason.Updated;
        }
        else
        {
            bool anotherBoot = previous.BootId is not null && bootId is not null && !string.Equals(previous.BootId, bootId, StringComparison.Ordinal);
            reason = anotherBoot ? OutageReason.LostPower : OutageReason.StoppedUnexpectedly;
        }

        return new Outage(id, start, startedUtc, reason, previous.Version, version);
    }
}
