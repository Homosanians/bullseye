using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Analysis;

/// <summary>Several track listeners told of each stored object in turn (1g Task 6: the tier-2 enqueuer and smart search's direction).</summary>
public sealed class TrackListeners(IReadOnlyList<ITrackListener> listeners) : ITrackListener
{
    private readonly IReadOnlyList<ITrackListener> _listeners = listeners ?? throw new ArgumentNullException(nameof(listeners));

    public void Stored(ObjectRow stored, string phase)
    {
        foreach (ITrackListener listener in _listeners)
        {
            listener.Stored(stored, phase);
        }
    }
}
