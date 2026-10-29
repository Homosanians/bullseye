using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Media.Mp4;

/// <summary>Writes nested ISO base media boxes into a growing buffer; sizes are filled in when a box ends.</summary>
internal sealed class BoxWriter
{
    private readonly Stack<int> _starts = new();
    private byte[] _buffer = new byte[4096];
    private int _length;

    public int Length => _length;

    public void Begin(string type)
    {
        _starts.Push(_length);
        U32(0);
        Ascii(type);
    }

    public void BeginFull(string type, int version, int flags)
    {
        Begin(type);
        U32((uint)((version << 24) | flags));
    }

    public void End()
    {
        int start = _starts.Pop();
        BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(start), _length - start);
    }

    public void U8(byte value)
    {
        Take(1)[0] = value;
    }

    public void U16(ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(Take(2), value);
    }

    public void U32(uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(Take(4), value);
    }

    public void U64(ulong value)
    {
        BinaryPrimitives.WriteUInt64BigEndian(Take(8), value);
    }

    /// <summary>Overwrites four bytes written earlier, for a field whose value is known only later.</summary>
    public void PatchU32(int position, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(_buffer.AsSpan(position), value);
    }

    public void Zeros(int count)
    {
        Take(count).Clear();
    }

    public void Ascii(string text)
    {
        Encoding.ASCII.GetBytes(text, Take(text.Length));
    }

    public void Bytes(ReadOnlySpan<byte> data)
    {
        data.CopyTo(Take(data.Length));
    }

    /// <summary>The 3x3 unity matrix of mvhd and tkhd.</summary>
    public void UnityMatrix()
    {
        foreach (uint value in new uint[] { 0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000 })
        {
            U32(value);
        }
    }

    public byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();

    private Span<byte> Take(int count)
    {
        if (_length + count > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + count));
        }

        Span<byte> span = _buffer.AsSpan(_length, count);
        _length += count;
        return span;
    }
}
