using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Analysis;

/// <summary>
/// Told of every object of our detector the results ingest has stored, with the phase of the change that stored it (1f Task 12: the
/// tier-2 queue's enqueuer). Called under the ingest's lock, so it must be quick and must not throw.
/// </summary>
public interface ITrackListener
{
    /// <param name="stored">The object as stored.</param>
    /// <param name="phase"><c>confirmed</c>, <c>updated</c> or <c>ended</c>.</param>
    void Stored(ObjectRow stored, string phase);
}
