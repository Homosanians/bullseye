using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>One segment as a fake store holds it.</summary>
internal sealed class StoredSegment(SegmentId id)
{
    private readonly List<byte> _data = [];

    public SegmentId Id { get; } = id;

    public bool Completed { get; set; }

    public bool Disposed { get; set; }

    /// <summary>How many fragments were appended after the header.</summary>
    public int Fragments { get; private set; }

    public byte[] Bytes => [.. _data];

    public void Write(ReadOnlySpan<byte> bytes, bool fragment)
    {
        _data.AddRange(bytes);
        if (fragment)
        {
            Fragments++;
        }
    }

    /// <summary>A seekable copy, for <c>FragmentReader</c>.</summary>
    public MemoryStream Open() => new(Bytes);
}

/// <summary>A store that keeps segments in memory, in the order they were begun.</summary>
internal sealed class InMemorySegmentStore : ISegmentStore
{
    private readonly Dictionary<string, StoredSegment> _byPath = new(StringComparer.Ordinal);
    private readonly List<StoredSegment> _segments = [];

    public IReadOnlyList<StoredSegment> Segments => _segments;

    public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
    {
        // The same naming as on disk, so two starts within one millisecond are one segment here too.
        string path = SegmentPath.For(id);
        if (_byPath.ContainsKey(path))
        {
            throw new SegmentStoreException(SegmentStoreFailure.Io, $"Segment {path} exists already.");
        }

        var segment = new StoredSegment(id);
        segment.Write(header.Span, fragment: false);
        _byPath.Add(path, segment);
        _segments.Add(segment);
        return new Writer(segment);
    }

    public byte[]? Read(SegmentId id) => _byPath.TryGetValue(SegmentPath.For(id), out StoredSegment? segment) ? segment.Bytes : null;

    public IEnumerable<SegmentEntry> List() =>
        [.. _segments.Select(segment => new SegmentEntry(Truncated(segment.Id), segment.Bytes.Length))];

    public Stream? OpenRead(SegmentId id) =>
        _byPath.TryGetValue(SegmentPath.For(id), out StoredSegment? segment) ? new MemoryStream(segment.Bytes, writable: false) : null;

    public bool IsWriting(SegmentId id) =>
        _byPath.TryGetValue(SegmentPath.For(id), out StoredSegment? segment) && !segment.Completed && !segment.Disposed;

    public void Delete(SegmentId id)
    {
        string path = SegmentPath.For(id);
        if (_byPath.TryGetValue(path, out StoredSegment? open) && !open.Completed && !open.Disposed)
        {
            throw new SegmentStoreException(SegmentStoreFailure.InUse, $"Segment {path} is being written.");
        }

        if (_byPath.Remove(path, out StoredSegment? segment))
        {
            _segments.Remove(segment);
        }
    }

    /// <summary>The id as a path keeps it: to the millisecond, like the store on disk.</summary>
    private static SegmentId Truncated(SegmentId id) =>
        SegmentPath.TryParse(SegmentPath.For(id), out SegmentId parsed) ? parsed : id;

    private sealed class Writer(StoredSegment segment) : ISegmentWriter
    {
        public void Append(ReadOnlyMemory<byte> fragment)
        {
            ThrowIfClosed();
            segment.Write(fragment.Span, fragment: true);
        }

        public void Complete()
        {
            ThrowIfClosed();
            segment.Completed = true;
        }

        public void Dispose() => segment.Disposed = true;

        private void ThrowIfClosed()
        {
            if (segment.Disposed || segment.Completed)
            {
                throw new SegmentStoreException(SegmentStoreFailure.Io, "The segment is closed.");
            }
        }
    }
}

/// <summary>
/// A store that fails on demand. <see cref="FailWhen"/> is asked before every operation
/// ("begin", "append", "complete", "list", "read" or "delete"); when it says yes, the operation throws as a full disk would
/// and nothing is stored.
/// </summary>
internal sealed class FaultInjectingSegmentStore : ISegmentStore
{
    public InMemorySegmentStore Inner { get; } = new();

    public Func<string, bool> FailWhen { get; set; } = static _ => false;

    public SegmentStoreFailure Failure { get; set; } = SegmentStoreFailure.DiskFull;

    /// <summary>Every operation asked for, failed or not, in order.</summary>
    public List<string> Operations { get; } = [];

    public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header)
    {
        Check("begin");
        return new Writer(this, Inner.Begin(id, header));
    }

    public IEnumerable<SegmentEntry> List()
    {
        Check("list");
        return Inner.List();
    }

    public Stream? OpenRead(SegmentId id)
    {
        Check("read");
        return Inner.OpenRead(id);
    }

    public bool IsWriting(SegmentId id) => Inner.IsWriting(id);

    public void Delete(SegmentId id)
    {
        Check("delete");
        Inner.Delete(id);
    }

    private void Check(string operation)
    {
        Operations.Add(operation);
        if (FailWhen(operation))
        {
            throw new SegmentStoreException(Failure, $"Injected failure on {operation}.");
        }
    }

    private sealed class Writer(FaultInjectingSegmentStore owner, ISegmentWriter inner) : ISegmentWriter
    {
        public void Append(ReadOnlyMemory<byte> fragment)
        {
            owner.Check("append");
            inner.Append(fragment);
        }

        public void Complete()
        {
            owner.Check("complete");
            inner.Complete();
        }

        public void Dispose() => inner.Dispose();
    }
}
