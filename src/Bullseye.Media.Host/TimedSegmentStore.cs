using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Media.Host;

/// <summary>
/// The store the recorders write through: every header and fragment written, and every segment's flush to disk, is timed into
/// <see cref="DiskWriteTiming"/>. Everything else goes to the inner store as it is. Timed here rather than in a store, so any store
/// is measured the same way.
/// </summary>
internal sealed class TimedSegmentStore(ISegmentStore inner, DiskWriteTiming timing) : ISegmentStore
{
    public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
    {
        long started = timing.Start();
        try
        {
            return new TimedWriter(inner.Begin(id, header), timing);
        }
        finally
        {
            timing.Wrote(started);
        }
    }

    public IEnumerable<SegmentEntry> List() => inner.List();

    public Stream? OpenRead(SegmentId id) => inner.OpenRead(id);

    public bool IsWriting(SegmentId id) => inner.IsWriting(id);

    public void Delete(SegmentId id) => inner.Delete(id);

    public AudioExpiryOutcome ExpireAudio(SegmentId id, IReadOnlyList<AudioFragmentPlace> fragments) => inner.ExpireAudio(id, fragments);

    private sealed class TimedWriter(ISegmentWriter inner, DiskWriteTiming timing) : ISegmentWriter
    {
        public void Append(ReadOnlyMemory<byte> fragment)
        {
            long started = timing.Start();
            try
            {
                inner.Append(fragment);
            }
            finally
            {
                timing.Wrote(started);
            }
        }

        public void Complete()
        {
            long started = timing.Start();
            try
            {
                inner.Complete();
            }
            finally
            {
                timing.Flushed(started);
            }
        }

        public void Dispose() => inner.Dispose();
    }
}
