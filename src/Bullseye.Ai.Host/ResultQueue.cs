using Bullseye.Contracts.Ai;
using Google.Protobuf;

namespace Bullseye.Ai.Host;

/// <summary>
/// The results waiting for the control host: bounded, oldest dropped and counted (D6). Past the byte bound the queued
/// best-frame bytes go first, oldest first, because a later change of the same track sends a newer one; past the count
/// or, with nothing left to strip, the bytes, the oldest results go. A track's <c>ended</c> change carries the whole track
/// again, so a lost update loses nothing that is stored.
/// <para>
/// <see cref="Offer"/> belongs to the producer's stages and never blocks. The queue owns an offered result from then on:
/// it may remove the result's best-frame bytes, so the producer does not touch it again.
/// </para>
/// </summary>
#pragma warning disable CA1711 // It is not a System.Collections.Queue: the plan and the contract call it the result queue.
public sealed class ResultQueue : IDisposable
#pragma warning restore CA1711
{
    public const int Capacity = 10_000;

    /// <summary>Best-frame bytes are dropped first past this (D6).</summary>
    public const long MaxBytes = 64L * 1024 * 1024;

    private readonly int _capacity;
    private readonly long _maxBytes;
    private readonly Lock _gate = new();
    private readonly LinkedList<Entry> _queue = new();
    private readonly Queue<Entry> _withFrames = new();
    private readonly SemaphoreSlim _arrived = new(0);
    private long _bytes;
    private long _dropped;
    private long _offered;

    public ResultQueue()
        : this(Capacity, MaxBytes)
    {
    }

    /// <summary>A queue with smaller bounds, so that a test need not fill 64 MiB.</summary>
    internal ResultQueue(int capacity, long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxBytes, 1);
        _capacity = capacity;
        _maxBytes = maxBytes;
    }

    public void Dispose() => _arrived.Dispose();

    /// <summary>Results dropped since the start, by either bound.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Results offered since the start, kept or not.</summary>
    internal long Offered => Interlocked.Read(ref _offered);

    /// <summary>Results waiting now.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _queue.Count;
            }
        }
    }

    /// <summary>Bytes the waiting results take, as the wire would carry them.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>Queues <paramref name="result"/>. Never blocks and never fails: what does not fit pushes out the oldest.</summary>
    public void Offer(AnalysisResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        lock (_gate)
        {
            Interlocked.Increment(ref _offered);
            var entry = new Entry(result, result.CalculateSize(), result.Track is { BestFrameJpeg.Length: > 0 });
            _queue.AddLast(entry.Node);
            _bytes += entry.Size;
            if (entry.HasFrame)
            {
                _withFrames.Enqueue(entry);
            }

            // Results leave the queue from the front, so the ones already read or dropped are at the front of this list too.
            while (_withFrames.TryPeek(out Entry? stale) && (stale.Node.List is null || !stale.HasFrame))
            {
                _withFrames.Dequeue();
            }

            // The frames first: a newer one follows on a later change of the same track.
            while (_bytes > _maxBytes && _withFrames.TryDequeue(out Entry? older))
            {
                StripFrame(older);
            }

            while (_queue.Count > _capacity || (_bytes > _maxBytes && _queue.Count > 1))
            {
                RemoveFirst();
                Interlocked.Increment(ref _dropped);
            }

            // A dropped result's signal is left over: the reader finds the queue shorter and waits again.
            _arrived.Release();
        }
    }

    /// <summary>
    /// The results in order, until <paramref name="cancellation"/> is cancelled; each is removed as it is read. One reader
    /// at a time is meant (the control host's watch); a second one would share the results with the first.
    /// </summary>
    public async IAsyncEnumerable<AnalysisResult> ReadAllAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellation)
    {
        while (true)
        {
            await _arrived.WaitAsync(cancellation).ConfigureAwait(false);
            if (cancellation.IsCancellationRequested)
            {
                // Give the signal back: the next reader, a newer watcher, finds this result waiting and is woken for it.
                _arrived.Release();
                cancellation.ThrowIfCancellationRequested();
            }

            AnalysisResult? next = null;
            lock (_gate)
            {
                if (_queue.First is not null)
                {
                    next = RemoveFirst().Result;
                }
            }

            if (next is not null)
            {
                yield return next;
            }
        }
    }

    private Entry RemoveFirst()
    {
        Entry first = _queue.First!.Value;
        _queue.RemoveFirst();
        _bytes -= first.Size;
        return first;
    }

    private void StripFrame(Entry entry)
    {
        long before = entry.Size;
        entry.Result.Track.BestFrameJpeg = ByteString.Empty;
        entry.Size = entry.Result.CalculateSize();
        entry.HasFrame = false;
        _bytes -= before - entry.Size;
    }

    private sealed class Entry
    {
        public Entry(AnalysisResult result, long size, bool hasFrame)
        {
            Result = result;
            Size = size;
            HasFrame = hasFrame;
            Node = new LinkedListNode<Entry>(this);
        }

        public AnalysisResult Result { get; }

        public long Size { get; set; }

        public bool HasFrame { get; set; }

        public LinkedListNode<Entry> Node { get; }
    }
}
