using Bullseye.Media.Domain;

namespace Bullseye.Media.Storage;

/// <summary>One segment a store holds, and how many bytes it takes there right now.</summary>
public readonly record struct SegmentEntry(SegmentId Id, long SizeBytes);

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
/// whether or not it was completed; a segment that was deleted is gone for List, OpenRead and Begin
/// alike, and deleting what is not there is not an error.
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

    /// <summary>
    /// Every segment the store holds, open or completed, in no promised order. Whatever lies in
    /// the store and is not a segment is skipped. The start time is as exact as the store's naming: a millisecond.
    /// </summary>
    /// <remarks>
    /// A part of the store that cannot be read does not stop the listing: every segment that can be
    /// read is returned first, and after the last one the enumeration throws a single
    /// <see cref="SegmentStoreException"/> that names every failure, so that a caller who rebuilds an
    /// index from the listing knows that footage may be missing from it.
    /// </remarks>
    /// <exception cref="SegmentStoreException">Part of the store could not be read (thrown after the last readable entry).</exception>
    IEnumerable<SegmentEntry> List();

    /// <summary>
    /// A seekable, read-only stream over the segment as it is at this moment, or null when the
    /// store has no such segment. A segment that is still being written can be read; its length
    /// is the bytes handed over so far. The caller disposes the stream.
    /// </summary>
    /// <exception cref="SegmentStoreException">The segment exists and could not be opened.</exception>
    Stream? OpenRead(SegmentId id);

    /// <summary>
    /// True while the segment has a live writer in this store: begun, and not yet completed or disposed. A reader
    /// that finds such a segment sees only what was appended so far, so whoever records what a segment holds
    /// (the index's reconcile) leaves it to the segment's own recorder. False for a segment that is not there.
    /// </summary>
    bool IsWriting(SegmentId id);

    /// <summary>
    /// Removes a segment. Afterwards it is not there; removing one that is not there does nothing.
    /// A segment that has a live writer in this store (begun, not yet completed or disposed) is not removed.
    /// </summary>
    /// <exception cref="SegmentStoreException">
    /// The segment is still there: it could not be removed, or it is being written
    /// (<see cref="SegmentStoreFailure.InUse"/>), or something that is not a plain segment file is in its way
    /// (<see cref="SegmentStoreFailure.Refused"/>).
    /// </exception>
    void Delete(SegmentId id);

    /// <summary>
    /// Overwrites each audio fragment of a closed segment in place with a <c>free</c> box of the same size (D18), and makes
    /// the file durable. Every other byte, the file's size and every keyframe offset stay. A store that cannot change a
    /// segment in place refuses.
    /// </summary>
    /// <exception cref="SegmentStoreException">
    /// Nothing is marked expired: the store cannot do this, the segment is being written or is not there, a fragment's place
    /// does not hold a whole audio fragment or a free box of its size, or the disk refused.
    /// </exception>
    AudioExpiryOutcome ExpireAudio(SegmentId id, IReadOnlyList<AudioFragmentPlace> fragments) =>
        throw new SegmentStoreException(SegmentStoreFailure.Refused, "This store cannot expire audio in place.");
}

/// <summary>
/// What an audio expiry did (D18): how many fragments it overwrote, and whether their bodies were given back to the
/// filesystem (hole punching). Without that the zeros stay on the disk, and expiry frees no space.
/// </summary>
public readonly record struct AudioExpiryOutcome(int Fragments, bool SpaceFreed);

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
