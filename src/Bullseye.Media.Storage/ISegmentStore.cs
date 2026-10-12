using Bullseye.Media.Domain;

namespace Bullseye.Media.Storage;

/// <summary>
/// Where recorded segments go. A segment is named by camera, stream and start time, and is
/// written as one header followed by whole fragments; where and how the bytes are kept is the
/// store's business. Nothing here is a file path, so a store may keep one file per segment
/// (<see cref="FileSegmentStore"/>) or pack the fragments of many segments into a ring of
/// preallocated chunks that repeats the header at the start of each chunk.
/// <para>
/// Contract, checked by one test suite against every implementation and every fake:
/// a failure to store is reported as <see cref="SegmentStoreException"/> and as nothing else;
/// two segments of one stream that start in the same millisecond are the same segment, and
/// beginning a segment that already exists fails instead of replacing it; a segment that was
/// begun is readable up to the last fragment whose <see cref="ISegmentWriter.Append"/> returned,
/// whether or not it was completed.
/// </para>
/// <para>Threading: calls for one segment come from one thread at a time. A store may be shared by many streams.</para>
/// </summary>
public interface ISegmentStore
{
    /// <summary>
    /// Begins a segment. Either the segment exists afterwards with the whole header in it, or
    /// the call throws and nothing that looks like a segment is left behind.
    /// </summary>
    /// <param name="id">Camera, stream and the timeline time of the segment's first frame.</param>
    /// <param name="header">
    /// What a reader needs before the first fragment: the MP4 init segment (ftyp + moov). It is
    /// passed apart from the fragments because a store that splits a stream over several
    /// containers has to write it again at the start of each one.
    /// </param>
    /// <exception cref="SegmentStoreException">The segment could not be created, or it exists already.</exception>
    ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header);
}

/// <summary>
/// One segment being written. Disposing without <see cref="Complete"/> abandons the segment:
/// what was appended stays readable, but nothing more is promised about it.
/// </summary>
public interface ISegmentWriter : IDisposable
{
    /// <summary>
    /// Appends one whole fragment (moof + mdat). When the call returns the fragment has been
    /// handed to the operating system, so killing the process loses at most the fragment in
    /// flight. A store never splits a fragment.
    /// </summary>
    /// <exception cref="SegmentStoreException">The fragment could not be stored. The segment must be disposed.</exception>
    void Append(ReadOnlyMemory<byte> fragment);

    /// <summary>Ends the segment and makes it durable (fsync). No call but Dispose may follow.</summary>
    /// <exception cref="SegmentStoreException">The segment could not be made durable.</exception>
    void Complete();
}
