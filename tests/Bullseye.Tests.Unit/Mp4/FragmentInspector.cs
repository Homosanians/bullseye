using System.Buffers.Binary;
using System.Text;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>Reads back the parts of a moof+mdat buffer that the production reader does not expose.</summary>
internal sealed class FragmentInspector
{
    private FragmentInspector(uint sequence, ulong baseDecodeTime, int dataOffset, uint flags, List<(uint Duration, uint Size, uint Flags)> samples, byte[] mdat, int moofSize)
    {
        Sequence = sequence;
        BaseDecodeTime = baseDecodeTime;
        DataOffset = dataOffset;
        TrunFlags = flags;
        Samples = samples;
        Mdat = mdat;
        MoofSize = moofSize;
    }

    public uint Sequence { get; }

    public ulong BaseDecodeTime { get; }

    public int DataOffset { get; }

    public uint TrunFlags { get; }

    public IReadOnlyList<(uint Duration, uint Size, uint Flags)> Samples { get; }

    public byte[] Mdat { get; }

    public int MoofSize { get; }

    public static FragmentInspector Read(ReadOnlyMemory<byte> fragment)
    {
        byte[] data = fragment.ToArray();
        int moofSize = (int)BinaryPrimitives.ReadUInt32BigEndian(data);
        Assert.Equal("moof", Encoding.ASCII.GetString(data, 4, 4));
        byte[] moof = data[8..moofSize];

        uint sequence = BinaryPrimitives.ReadUInt32BigEndian(Payload(moof, "mfhd").AsSpan(4));
        byte[] traf = Payload(moof, "traf");
        Assert.Equal(1, Payload(traf, "tfdt")[0]);
        ulong baseTime = BinaryPrimitives.ReadUInt64BigEndian(Payload(traf, "tfdt").AsSpan(4));
        byte[] trun = Payload(traf, "trun");
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(trun) & 0xFFFFFF;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(trun.AsSpan(4));
        int dataOffset = BinaryPrimitives.ReadInt32BigEndian(trun.AsSpan(8));
        var samples = new List<(uint, uint, uint)>();
        for (int i = 0; i < count; i++)
        {
            int at = 12 + (i * 12);
            samples.Add((
                BinaryPrimitives.ReadUInt32BigEndian(trun.AsSpan(at)),
                BinaryPrimitives.ReadUInt32BigEndian(trun.AsSpan(at + 4)),
                BinaryPrimitives.ReadUInt32BigEndian(trun.AsSpan(at + 8))));
        }

        Assert.Equal("mdat", Encoding.ASCII.GetString(data, moofSize + 4, 4));
        Assert.Equal(data.Length - moofSize, (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(moofSize)));
        return new FragmentInspector(sequence, baseTime, dataOffset, flags, samples, data[(moofSize + 8)..], moofSize);
    }

    /// <summary>The bytes of one sample inside the mdat payload.</summary>
    public byte[] SampleBytes(int index)
    {
        int start = Samples.Take(index).Sum(sample => (int)sample.Size);
        return Mdat[start..(start + (int)Samples[index].Size)];
    }

    private static byte[] Payload(byte[] boxes, string type)
    {
        int at = 0;
        while (at + 8 <= boxes.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(boxes.AsSpan(at));
            if (Encoding.ASCII.GetString(boxes, at + 4, 4) == type)
            {
                return boxes[(at + 8)..(at + size)];
            }

            at += size;
        }

        throw new InvalidOperationException($"No {type} box.");
    }
}
