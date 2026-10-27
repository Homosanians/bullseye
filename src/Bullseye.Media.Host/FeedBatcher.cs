using Bullseye.Media.Delivery;
using Bullseye.Media.Domain;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Media.Host;

/// <summary>
/// One thing a camera of the analysis feed has for the next batch, in the camera's own order: a packet, the codec its
/// packets from now on decode with, or the end of its feed. A packet made from a frame the hub offered carries the
/// subscription it came from (<see cref="From"/>), so that the frame is taken (<see cref="LiveSubscription.Taken"/>) once
/// the batch holding it has been written, and not before: until then the hub counts it against the camera.
/// </summary>
internal sealed record FeedItem
{
    public Wire.FeedPacket? Packet { get; init; }

    public Wire.FeedCodec? Codec { get; init; }

    public Wire.FeedEnded? Ended { get; init; }

    /// <summary>The frame the packet was made from; null for a codec or an end.</summary>
    public AccessUnit? Unit { get; init; }

    /// <summary>The subscription that offered <see cref="Unit"/> through its frames; null for a backlog frame, which was never charged.</summary>
    public LiveSubscription? From { get; init; }

    /// <summary>The last frame of a subscription's backlog: once it is written, the subscription lets go of its backlog.</summary>
    public LiveSubscription? LastOfBacklog { get; init; }

    /// <summary>The bytes the item adds to a batch: a packet's data, a codec's record and sets.</summary>
    public int Bytes => Packet?.Data.Length ?? (Codec is { } codec ? codec.ConfigurationRecord.Length + codec.AnnexbParameterSets.Sum(set => set.Length) : FeedBatcher.EndedBytes);
}

/// <summary>One camera's place in the batches: what it has next, looked at without taking it, and taken.</summary>
internal abstract class FeedLane
{
    public abstract string CameraId { get; }

    /// <summary>The camera's next item, without taking it; false when it has none now. Asked again, it is the same item until <see cref="Advance"/>.</summary>
    public abstract bool TryPeek(out FeedItem item);

    /// <summary>Takes the item <see cref="TryPeek"/> said.</summary>
    public abstract void Advance();
}

/// <summary>
/// Turns the cameras' lanes into batches for the one multiplexed call of the analysis feed (Phase 1d, D3). A batch holds
/// packets of many cameras, in order per camera; it is due <see cref="FlushInterval"/> after its first item went in, or
/// full at <see cref="MaxBytes"/> of packets. The lanes are taken from in turn, a few items at a time and from another
/// first at each fill, so that a camera with much to send does not keep the others out of a full batch. A codec goes in
/// before the first packet of its configuration; a camera whose codec changes while the batch holds packets of its old
/// configuration waits for the next batch, so a batch never holds one camera's packets under two configurations.
/// Pure but for the clock; one thread.
/// </summary>
internal sealed class FeedBatcher(TimeProvider time)
{
    /// <summary>A batch is full at this many bytes, and is then sent at once.</summary>
    public const int MaxBytes = 256 * 1024;

    /// <summary>What an end counts for in a batch's size, about what it takes on the wire, so a batch of refusals is bounded too.</summary>
    public const int EndedBytes = 64;

    /// <summary>How many items a lane gives at its turn before the next lane's turn.</summary>
    public const int ItemsPerTurn = 4;

    /// <summary>How long after its first item a batch is sent at the latest (D3: between 10 and 20 ms).</summary>
    public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(15);

    private readonly List<(FeedLane Lane, FeedItem Item)> _taken = [];
    private readonly HashSet<string> _withPackets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);
    private Wire.FeedBatch _batch = new();
    private long _bytes;
    private long _startedAt;
    private int _first;

    /// <summary>Whether the batch holds nothing yet.</summary>
    public bool IsEmpty => _batch.Packets.Count == 0 && _batch.Codecs.Count == 0 && _batch.Ended.Count == 0;

    /// <summary>Whether the batch holds <see cref="MaxBytes"/> or more.</summary>
    public bool IsFull => _bytes >= MaxBytes;

    /// <summary>Whether the batch is to be sent now: full, or <see cref="FlushInterval"/> after its first item.</summary>
    public bool IsDue => !IsEmpty && (IsFull || time.GetElapsedTime(_startedAt) >= FlushInterval);

    /// <summary>The bytes the batch holds.</summary>
    public long Bytes => _bytes;

    /// <summary>The end of a camera's feed that comes from no lane: a camera refused, or removed.</summary>
    public void Add(Wire.FeedEnded ended)
    {
        ArgumentNullException.ThrowIfNull(ended);
        Started();
        _batch.Ended.Add(ended);
        _bytes += EndedBytes;
    }

    /// <summary>Takes from the lanes in turn until none has more or the batch is full.</summary>
    public void Fill(IReadOnlyList<FeedLane> lanes)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        int count = lanes.Count;
        if (count == 0)
        {
            return;
        }

        int first = _first % count;
        _first = first + 1;
        bool more = true;
        while (more && !IsFull)
        {
            more = false;
            for (int turn = 0; turn < count && !IsFull; turn++)
            {
                FeedLane lane = lanes[(first + turn) % count];
                if (_waiting.Contains(lane.CameraId))
                {
                    continue;
                }

                for (int taken = 0; taken < ItemsPerTurn && !IsFull; taken++)
                {
                    if (!lane.TryPeek(out FeedItem item))
                    {
                        break;
                    }

                    if (item.Codec is not null && _withPackets.Contains(lane.CameraId))
                    {
                        // Its packets of the old configuration go first; the codec opens the next batch.
                        _waiting.Add(lane.CameraId);
                        break;
                    }

                    lane.Advance();
                    Put(lane, item);
                    more = true;
                }
            }
        }
    }

    /// <summary>
    /// The batch, stamped with the time it is sent, and what went into it, for the caller to settle once it is written; a
    /// new batch begins. Null when the batch is empty.
    /// </summary>
    public Wire.FeedBatch? Take(out IReadOnlyList<(FeedLane Lane, FeedItem Item)> taken)
    {
        if (IsEmpty)
        {
            taken = [];
            return null;
        }

        Wire.FeedBatch batch = _batch;
        batch.SentUnixUs = (time.GetUtcNow() - DateTimeOffset.UnixEpoch).Ticks / TimeSpan.TicksPerMicrosecond;
        taken = [.. _taken];
        _batch = new Wire.FeedBatch();
        _taken.Clear();
        _withPackets.Clear();
        _waiting.Clear();
        _bytes = 0;
        return batch;
    }

    private void Put(FeedLane lane, FeedItem item)
    {
        Started();
        if (item.Packet is { } packet)
        {
            _batch.Packets.Add(packet);
            _withPackets.Add(lane.CameraId);
        }
        else if (item.Codec is { } codec)
        {
            _batch.Codecs.Add(codec);
        }
        else if (item.Ended is { } ended)
        {
            _batch.Ended.Add(ended);
        }

        _bytes += item.Bytes;
        _taken.Add((lane, item));
    }

    private void Started()
    {
        if (IsEmpty)
        {
            _startedAt = time.GetTimestamp();
        }
    }
}
