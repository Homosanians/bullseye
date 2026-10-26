using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Ai.Domain.Feed;

/// <summary>
/// D3: one camera's recent packets, in the AI host's own memory. It keeps the packets from the second-newest keyframe on, at
/// most <see cref="MaxBytes"/>, and answers "from the newest keyframe at or before T" for a trigger seek (Q5).
/// </summary>
/// <remarks>
/// <para>
/// Every packet is copied once, into a block the buffer owns. The blocks are reused, never handed to a shared pool, so no
/// other code can be given an array that a unit still points at.
/// </para>
/// <para>
/// A packet can also be <em>handed on</em> to a reader (<see cref="Hold"/>). A handed-on packet's bytes stay put until the
/// reader releases it (<see cref="Release"/>), even after the buffer has dropped it from its own index. The units that
/// <see cref="From"/> returns are held the same way. The feed's channel to the reader is short (256 packets), which bounds
/// what the reader holds.
/// </para>
/// <para>
/// One writer (the feed's read loop) and one reader (the camera's thread) may call it at once. The lock covers the
/// bookkeeping and the copy only.
/// </para>
/// </remarks>
public sealed class PacketBuffer
{
    public const long MaxBytes = 4 * 1024 * 1024;

    /// <summary>Under the large-object threshold. A packet larger than this gets a block of its own, rounded up to whole block sizes.</summary>
    internal const int BlockSize = 64 * 1024;

    /// <summary>
    /// Free blocks are kept for reuse up to the buffer's own cap. A keyframe frees about one group's worth, and the next group
    /// needs as much again, so a steady stream reuses its blocks whatever its group length. Blocks in use and spare together
    /// stay near the most the buffer ever held.
    /// </summary>
    private const long MaxSpareBytes = MaxBytes;

    private readonly object _gate = new();
    private readonly List<Block> _blocks = [];
    private readonly List<Block> _spare = [];
    private long _spareBytes;

    // The index: the packets from the second-newest keyframe on, a suffix of everything stored, in a ring.
    private Entry[] _entries = new Entry[256];
    private int _head;
    private int _count;
    private long _bytes;
    private ulong _next = 1;

    // What the reader may still touch: [_pin, _handedUpTo], once anything was handed on.
    private bool _handedAny;
    private ulong _pin;
    private ulong _handedUpTo;

    /// <summary>The bytes of the packets in the index.</summary>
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

    /// <summary>The packets in the index.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _count;
            }
        }
    }

    /// <summary>The bytes of the blocks in use, the index's and the reader's together.</summary>
    internal long BlockBytes
    {
        get
        {
            lock (_gate)
            {
                long sum = 0;
                foreach (Block block in _blocks)
                {
                    sum += block.Data.Length;
                }

                return sum;
            }
        }
    }

    /// <summary>Copies the packet into a block. Past the cap the oldest group of pictures goes; before a first keyframe the packet is not indexed.</summary>
    public void Add(in EncodedUnit unit) => Hold(unit, handOn: false);

    /// <summary>
    /// Copies the packet into a block, indexes it as <see cref="Add"/> does, and returns the copy. With
    /// <paramref name="handOn"/> the copy's bytes stay valid for the reader until it releases this packet or a later one,
    /// whether the index keeps it or not.
    /// </summary>
    public Held Hold(in EncodedUnit unit, bool handOn)
    {
        lock (_gate)
        {
            ulong index = _next++;
            ReadOnlyMemory<byte> bytes = Copy(unit.AnnexB.Span, index);
            EncodedUnit stored = unit with { AnnexB = bytes };
            if (handOn)
            {
                if (!_handedAny)
                {
                    _handedAny = true;
                    _pin = index;
                }

                _handedUpTo = index;
            }

            Index(stored, index);
            Sweep();
            return new Held(stored, index);
        }
    }

    /// <summary>The reader is done with <paramref name="held"/> and everything before it.</summary>
    public void Release(in Held held)
    {
        lock (_gate)
        {
            _pin = held.Index + 1;
            Sweep();
        }
    }

    /// <summary>The units from the newest keyframe at or before <paramref name="at"/>, in order; empty when none is held. They stay valid until the reader's next <see cref="Release"/>.</summary>
    public IReadOnlyList<EncodedUnit> From(DateTimeOffset at)
    {
        lock (_gate)
        {
            int start = -1;
            for (int i = 0; i < _count; i++)
            {
                ref Entry entry = ref At(i);
                if (entry.Unit.At > at)
                {
                    break;
                }

                if (entry.Unit.Keyframe)
                {
                    start = i;
                }
            }

            return start < 0 ? [] : Take(start);
        }
    }

    /// <summary>The units from the newest keyframe held, in order; empty when none is held. They stay valid until the reader's next <see cref="Release"/>.</summary>
    public IReadOnlyList<EncodedUnit> FromNewestKeyframe()
    {
        lock (_gate)
        {
            for (int i = _count - 1; i >= 0; i--)
            {
                if (At(i).Unit.Keyframe)
                {
                    return Take(i);
                }
            }

            return [];
        }
    }

    /// <summary>Forgets every packet; the next one indexed is a keyframe. Bytes the reader still holds stay valid.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            DropFront(_count);
            Sweep();
        }
    }

    private void Index(in EncodedUnit unit, ulong index)
    {
        if (unit.Keyframe)
        {
            if (unit.TimelineBroke)
            {
                // A new timeline: what came before is not this stream's past.
                DropFront(_count);
            }
            else
            {
                // Keep from the keyframe that is now the second-newest.
                int newest = -1;
                for (int i = _count - 1; i >= 0; i--)
                {
                    if (At(i).Unit.Keyframe)
                    {
                        newest = i;
                        break;
                    }
                }

                if (newest > 0)
                {
                    DropFront(newest);
                }
            }
        }
        else if (_count == 0 || unit.TimelineBroke)
        {
            // Before a first keyframe, or after a loss inside a group: nothing decodes until the next keyframe.
            DropFront(_count);
            return;
        }

        Append(unit, index);
        while (_bytes > MaxBytes)
        {
            int second = -1;
            for (int i = 1; i < _count; i++)
            {
                if (At(i).Unit.Keyframe)
                {
                    second = i;
                    break;
                }
            }

            // One group alone past the cap: it goes whole, and the index waits for the next keyframe.
            DropFront(second > 0 ? second : _count);
        }
    }

    private void Append(in EncodedUnit unit, ulong index)
    {
        if (_count == _entries.Length)
        {
            var grown = new Entry[_entries.Length * 2];
            for (int i = 0; i < _count; i++)
            {
                grown[i] = At(i);
            }

            _entries = grown;
            _head = 0;
        }

        _entries[(_head + _count) % _entries.Length] = new Entry(index, unit);
        _count++;
        _bytes += unit.AnnexB.Length;
    }

    private void DropFront(int n)
    {
        for (int i = 0; i < n; i++)
        {
            ref Entry entry = ref _entries[_head];
            _bytes -= entry.Unit.AnnexB.Length;
            entry = default;
            _head = (_head + 1) % _entries.Length;
            _count--;
        }
    }

    private ref Entry At(int i) => ref _entries[(_head + i) % _entries.Length];

    private List<EncodedUnit> Take(int start)
    {
        var units = new List<EncodedUnit>(_count - start);
        for (int i = start; i < _count; i++)
        {
            units.Add(At(i).Unit);
        }

        // The reader holds these until its next release.
        ulong first = At(start).Index;
        ulong last = At(_count - 1).Index;
        if (!_handedAny || first < _pin)
        {
            _pin = first;
        }

        _handedUpTo = _handedAny ? Math.Max(_handedUpTo, last) : last;
        _handedAny = true;
        return units;
    }

    private ReadOnlyMemory<byte> Copy(ReadOnlySpan<byte> bytes, ulong index)
    {
        Block block = _blocks.Count > 0 ? _blocks[^1] : Rent(bytes.Length, index);
        if (block.Data.Length - block.Used < bytes.Length)
        {
            block = Rent(bytes.Length, index);
        }

        if (block.Used == 0)
        {
            block.First = index;
        }

        int offset = block.Used;
        bytes.CopyTo(block.Data.AsSpan(offset));
        block.Used += bytes.Length;
        block.Last = index;
        return new ReadOnlyMemory<byte>(block.Data, offset, bytes.Length);
    }

    private Block Rent(int length, ulong index)
    {
        // The smallest spare that fits, so that a large one stays for a large keyframe.
        int best = -1;
        for (int i = 0; i < _spare.Count; i++)
        {
            if (_spare[i].Data.Length >= length && (best < 0 || _spare[i].Data.Length < _spare[best].Data.Length))
            {
                best = i;
            }
        }

        Block block;
        if (best >= 0)
        {
            block = _spare[best];
            _spare.RemoveAt(best);
            _spareBytes -= block.Data.Length;
        }
        else
        {
            // Whole multiples of the block size, so that keyframes of slightly different sizes reuse each other's blocks.
            int size = (int)Math.Min(int.MaxValue, ((Math.Max(BlockSize, (long)length) + BlockSize - 1) / BlockSize) * BlockSize);
            block = new Block(new byte[size]);
        }

        block.Used = 0;
        block.First = index;
        block.Last = index;
        _blocks.Add(block);
        return block;
    }

    /// <summary>Frees every block, except the one being written, that holds no indexed packet and nothing the reader holds.</summary>
    private void Sweep()
    {
        ulong indexedFrom = _count > 0 ? At(0).Index : _next;
        for (int i = _blocks.Count - 2; i >= 0; i--)
        {
            Block block = _blocks[i];
            bool indexed = block.Last >= indexedFrom;
            bool reading = _handedAny && block.First <= _handedUpTo && block.Last >= _pin;
            if (indexed || reading)
            {
                continue;
            }

            _blocks.RemoveAt(i);
            block.Used = 0;
            if (_spareBytes + block.Data.Length <= MaxSpareBytes)
            {
                _spare.Add(block);
                _spareBytes += block.Data.Length;
            }
        }
    }

    /// <summary>A packet's copy and its place in the buffer, which the reader releases.</summary>
    public readonly record struct Held(EncodedUnit Unit, ulong Index);

    private readonly record struct Entry(ulong Index, EncodedUnit Unit);

    private sealed class Block(byte[] data)
    {
        public byte[] Data { get; } = data;

        public int Used { get; set; }

        public ulong First { get; set; }

        public ulong Last { get; set; }
    }
}
