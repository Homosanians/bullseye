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

    /// <summary>Stores a done job's answer.</summary>
    /// <exception cref="Microsoft.Data.Sqlite.SqliteException">The log could not be written: the job is tried again, its attempt counted.</exception>
    /// <exception cref="IOException">A crop could not be written: the same.</exception>
    void Accept(Tier2QueuedJob job, Wire.Tier2Reply reply);
}
