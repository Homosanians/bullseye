namespace Bullseye.Media.Delivery;

/// <summary>
/// A read-only, seekable stream made of a head held in memory and then ranges of another stream, in order: a view of a
/// file without some of its boxes (<see cref="SegmentViews.VideoOnly"/>). Positions are the view's own. The inner stream
/// is read, never owned: it is not disposed with this one.
/// </summary>
internal sealed class SplicedStream : Stream
{
    private readonly Stream _inner;
    private readonly byte[] _head;
    private readonly (long Offset, long Length)[] _pieces;

    // The view position each piece starts at.
    private readonly long[] _starts;
    private readonly long _length;
    private long _position;

    public SplicedStream(Stream inner, byte[] head, IReadOnlyList<(long Offset, long Length)> pieces)
    {
        _inner = inner;
        _head = head;
        _pieces = [.. pieces];
        _starts = new long[_pieces.Length];
        long at = head.Length;
        for (int i = 0; i < _pieces.Length; i++)
        {
            _starts[i] = at;
            at += _pieces[i].Length;
        }

        _length = at;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = Math.Clamp(value, 0, _length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (!Locate(buffer.Length, out int piece, out long innerAt, out int count))
        {
            return 0;
        }

        if (piece < 0)
        {
            _head.AsSpan((int)_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        _inner.Position = innerAt;
        int read = _inner.Read(buffer[..count]);
        _position += read;
        return read;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (!Locate(buffer.Length, out int piece, out long innerAt, out int count))
        {
            return 0;
        }

        if (piece < 0)
        {
            _head.AsMemory((int)_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        _inner.Position = innerAt;
        int read = await _inner.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
        _position += read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Where the next read comes from: the head (piece -1) or a piece and the inner position; false at the end.</summary>
    private bool Locate(int wanted, out int piece, out long innerAt, out int count)
    {
        piece = -1;
        innerAt = 0;
        count = 0;
        if (wanted == 0 || _position >= _length)
        {
            return false;
        }

        if (_position < _head.Length)
        {
            count = (int)Math.Min(wanted, _head.Length - _position);
            return true;
        }

        int found = Array.BinarySearch(_starts, _position);
        piece = found >= 0 ? found : ~found - 1;

        // A piece of no length shares its start with the next one: the last piece that starts here is the one read.
        while (piece + 1 < _starts.Length && _starts[piece + 1] <= _position)
        {
            piece++;
        }

        long within = _position - _starts[piece];
        innerAt = _pieces[piece].Offset + within;
        count = (int)Math.Min(wanted, _pieces[piece].Length - within);
        return true;
    }
}
