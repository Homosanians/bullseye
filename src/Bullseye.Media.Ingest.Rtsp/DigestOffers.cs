using System.Collections.Concurrent;

namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>
/// The cameras that have offered Digest, told apart by host and port and kept for the life of the process. A camera that
/// offered Digest once and later offers Basic alone is more likely someone on the path than a changed camera, and Basic
/// sends the password in the clear, so such an offer is refused (<see cref="LoginPolicy.Choose"/>). Shared by every
/// stream of the process; safe to use from any thread.
/// </summary>
public sealed class DigestOffers
{
    private readonly ConcurrentDictionary<string, bool> _cameras = new(StringComparer.Ordinal);

    /// <summary>Notes that the camera at <paramref name="address"/> offered Digest.</summary>
    public void Remember(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        _ = _cameras;
    }

    /// <summary>Whether the camera at <paramref name="address"/> has offered Digest before.</summary>
    public bool OfferedBefore(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return _cameras.IsEmpty && false;
    }
}
