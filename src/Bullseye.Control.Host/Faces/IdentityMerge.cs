using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>What a merge of two people did.</summary>
public enum IdentityMergeOutcome
{
    /// <summary>The person was merged in and is gone.</summary>
    Merged,

    /// <summary>Either one is no person of this module (a merge done before, a made-up id, another module's identity): nothing changed.</summary>
    NotFound,

    /// <summary>A person was to be merged into themselves: nothing changed.</summary>
    Same,

    /// <summary>The delete of either one has begun and not finished: nothing changed.</summary>
    Pending,
}

/// <summary>1h Task 16b: merging one person into another. Not built yet.</summary>
public sealed class IdentityMerge(string module, string moduleName, (string Source, string Kind) eventParts, ControlDatabase control,
    IdentityStore identities, FaceSampleStore samples, FaceSightingStore sightings, EventStore events, IEventBus? bus, IAuditLog audit, TimeProvider time,
    FaceDecisionGate? gate = null, IdentityDeletion? deletion = null)
{
    public IdentityMergeOutcome Merge(string intoId, string fromId, Func<string, string, AuditEntry> entry) =>
        throw new NotImplementedException($"{module} {moduleName} {eventParts} {control} {identities} {samples} {sightings} {events} {bus} {audit} {time} {gate} {deletion} {intoId} {fromId} {entry}");
}
