using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The enrolled people's gallery vectors in memory (1h D4): read from <c>faces_samples</c> only, so no one is ever matched that no admin
/// enrolled (a sighting's vector is never a gallery member), and read again after every change to a gallery. Brute force over a small set;
/// an approximate index would replace <see cref="Gallery"/> once Task 17 measures the need. May be used from several threads at once.
/// </summary>
public sealed class FaceIndex
{
    private readonly FaceSampleStore _samples;
    private readonly Lock _gate = new();
    private IReadOnlyList<GalleryFace>? _gallery;
    private long _version;

    public FaceIndex(FaceSampleStore samples)
    {
        _samples = samples ?? throw new ArgumentNullException(nameof(samples));
        _samples.Changed += Invalidate;
    }

    /// <summary>Every enrolled person's gallery vectors, as last read.</summary>
    public IReadOnlyList<GalleryFace> Gallery()
    {
        long version;
        lock (_gate)
        {
            if (_gallery is { } held)
            {
                return held;
            }

            version = _version;
        }

        IReadOnlyList<GalleryFace> read = [.. _samples.All().Select(sample => new GalleryFace(sample.IdentityId, sample.Model, sample.ModelVersion, sample.Vector) { SampleId = sample.Id })];
        lock (_gate)
        {
            // A change while reading: this read may predate it, so it is used once and not kept.
            if (version == _version)
            {
                _gallery = read;
            }
        }

        return read;
    }

    /// <summary>Drops what was read: the next <see cref="Gallery"/> reads the galleries again.</summary>
    public void Invalidate()
    {
        lock (_gate)
        {
            _gallery = null;
            _version++;
        }
    }
}
