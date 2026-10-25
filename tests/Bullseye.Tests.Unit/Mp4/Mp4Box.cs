using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// One ISO base media box read back from bytes: its four-character type and what follows its
/// eight-byte header. A reader for tests that is not the production one, and that refuses a
/// buffer its boxes do not fill exactly.
/// </summary>
internal sealed record Mp4Box(string Type, byte[] Body)
{
    /// <summary>The size the box states in its header.</summary>
    public int Size => 8 + Body.Length;

    /// <summary>The version of a full box.</summary>
    public byte Version => Body[0];

    /// <summary>The 24 bits of flags of a full box.</summary>
    public uint Flags => U32(0) & 0xFFFFFF;

    /// <summary>The boxes that fill <paramref name="data"/> from its first byte to its last.</summary>
    public static IReadOnlyList<Mp4Box> Parse(ReadOnlySpan<byte> data)
    {
        var boxes = new List<Mp4Box>();
        int at = 0;
        while (at < data.Length)
        {
            Assert.True(at + 8 <= data.Length, $"A box header at {at} runs past the end.");
            uint size = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            Assert.True(size >= 8 && size <= data.Length - at, $"The server at {at} states {size} bytes of {data.Length - at} left.");
            boxes.Add(new Mp4Box(Encoding.ASCII.GetString(data.Slice(at + 4, 4)), data.Slice(at + 8, (int)size - 8).ToArray()));
            at += (int)size;
        }

        return boxes;
    }

    /// <summary>The boxes inside this one, which start <paramref name="skip"/> bytes into its body.</summary>
    public IReadOnlyList<Mp4Box> Children(int skip = 0) => Parse(Body.AsSpan(skip));

    /// <summary>The only box of <paramref name="type"/> inside this one.</summary>
    public Mp4Box Child(string type, int skip = 0) => Assert.Single(Children(skip), box => box.Type == type);

    /// <summary>The box at the end of a path of types, each the only one of its type in its parent.</summary>
    public Mp4Box Descendant(params string[] path) => path.Aggregate(this, (box, type) => box.Child(type));

    public uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(Body.AsSpan(at));

    public ulong U64(int at) => BinaryPrimitives.ReadUInt64BigEndian(Body.AsSpan(at));
}
