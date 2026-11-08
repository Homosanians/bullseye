namespace Bullseye.Contracts.Media;

/// <summary>
/// Which revision of <c>media_core.proto</c> a process was built with. Each side says its own
/// (<see cref="DesiredConfiguration.ContractRevision"/>, <see cref="StatusReply.ContractRevision"/>)
/// and relies on nothing newer than the other's. Most changes to the file need no new revision:
/// an added field that an older peer may ignore is simply added. The number grows only with a
/// change the other side must know about before it is relied on; the file's header has the rules.
/// </summary>
public static class ContractRevision
{
    /// <summary>
    /// The revision of this build. Revision 1 is the contract of Phase 1; revision 2 adds locked ranges, which a media core of
    /// revision 1 ignores; revision 3 adds the footage of counted events (<c>SetEventFootage</c>), which an older one answers UNIMPLEMENTED;
    /// revision 4 adds recorded reads (<c>ReadRecorded</c>, Phase 1f D4), which an older one answers UNIMPLEMENTED.
    /// </summary>
    public const int Current = 4;

    /// <summary>The first revision whose media core keeps locked ranges (<c>locked_ranges</c>); an older one ignores the field.</summary>
    public const int LockedRanges = 2;

    /// <summary>The first revision whose media core keeps the footage of counted events (<c>SetEventFootage</c>); nothing is sent to an older one.</summary>
    public const int EventFootage = 3;

    /// <summary>The first revision whose media core answers <c>ReadRecorded</c>; an older one answers UNIMPLEMENTED.</summary>
    public const int RecordedReads = 4;

    /// <summary>
    /// Whether the media core that sent <paramref name="status"/> keeps locked footage. An older one silently ignores
    /// the ranges and deletes by its limits, so a clip is locked only when this is true.
    /// </summary>
    public static bool KeepsLockedFootage(StatusReply? status) => status is not null && Of(status) >= LockedRanges;

    /// <summary>
    /// Whether the media core that sent <paramref name="status"/> keeps the footage of counted events. An older one has no
    /// <c>SetEventFootage</c> and deletes event footage by its regular days, so the set is sent only when this is true.
    /// </summary>
    public static bool KeepsEventFootage(StatusReply? status) => status is not null && Of(status) >= EventFootage;

    /// <summary>The revision the media core that sent <paramref name="status"/> was built with.</summary>
    public static int Of(StatusReply status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return Sent(status.ContractRevision);
    }

    /// <summary>The revision the control plane that sent <paramref name="desired"/> was built with.</summary>
    public static int Of(DesiredConfiguration desired)
    {
        ArgumentNullException.ThrowIfNull(desired);
        return Sent(desired.ContractRevision);
    }

    /// <summary>A peer that says nothing, or nothing usable, is taken for the first revision: it had no field to say it in.</summary>
    private static int Sent(int revision) => Math.Max(revision, 1);
}
