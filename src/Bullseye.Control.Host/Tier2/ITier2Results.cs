using Wire = Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Tier2;

/// <summary>
/// What a tier-2 module does with the answer to one of its jobs that is done (1f Task 12): the plate reads become enrichments, crops and
/// an event. The dispatcher calls it before it removes the job, one job of a module at a time.
/// </summary>
public interface ITier2Results
{
    /// <summary>The module whose answers these are, by its manifest id.</summary>
    string ModuleId { get; }

    /// <summary>
    /// The enrichment kind the module's reads are stored as, when it is not its manifest's tier-2 kind (1g Task 12): a re-index reads
    /// its targets' moments, the newest model and the hours on an older one from the rows of this kind. Null for the tier-2 kind.
    /// </summary>
    string? ReadKind => null;

    /// <summary>
    /// Whether a done re-index job's answer, once <see cref="Accept"/> took it, replaced what the job's object or moment held, so it is
    /// counted read again; false when it was left as it was, counted unchanged (1g Task 12). By default, whether the answer read anything.
    /// </summary>
    bool ReadAgain(Tier2QueuedJob job, Wire.Tier2Reply reply) => reply?.Enrichments.Count > 0;

    /// <summary>
    /// Whether what the module made of a track so far settles it, so its second pass is not queued: the module's own rule. Null: the module
    /// has none, and a read at or above its confidence setting settles the track (<see cref="Domain.Tier2.Tier2Tracks.Settles"/>).
    /// </summary>
    bool? Settles(string objectId) => null;

    /// <summary>Stores a done job's answer.</summary>
    /// <exception cref="Microsoft.Data.Sqlite.SqliteException">The log could not be written: the job is tried again, its attempt counted.</exception>
    /// <exception cref="IOException">A crop could not be written: the same.</exception>
    void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply);
}
