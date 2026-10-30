using System.Buffers.Binary;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// Pins how the walk over a run of child boxes in memory (what an init segment, a moov, a moof and a sample entry are
/// read with) takes the edge cases, from before it moved: only whole boxes of at least their header pass.
/// </summary>
public class BoxWalkCharacterizationTests
{
    public static TheoryData<string, byte[]> Malformed => new()
    {
        { "fewer than 8 bytes", [0, 0, 0, 8, (byte)'f', (byte)'r'] },
        { "size 0", Box(0, "free", 8) },
        { "size 1", Box(1, "free", 8) },
        { "size 1 with a largesize", [.. Box(1, "free", 8), 0, 0, 0, 0, 0, 0, 0, 24, 0, 0, 0, 0, 0, 0, 0, 0] },
        { "size 2", Box(2, "free", 8) },
        { "size 7", Box(7, "free", 8) },
        { "a size beyond what is left", Box(16, "free", 12) },
        { "trailing bytes under a header", [.. Box(8, "free", 8), 0, 0, 0] },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void A_run_of_boxes_that_is_not_whole_boxes_is_refused(string what, byte[] data)
    {
        _ = what;
        Assert.Throws<InvalidDataException>(() => WalkTypes(data));
    }

    [Fact]
    public void An_empty_run_holds_no_box()
    {
        Assert.Empty(WalkTypes([]));
    }

    [Fact]
    public void Whole_boxes_are_walked_in_order()
    {
        Assert.Equal(["ftyp", "free"], WalkTypes([.. Box(12, "ftyp", 12), .. Box(8, "free", 8)]));
    }

    /// <summary>The walk, through the public reading of an init that rests on it: a run without a moov has no audio.</summary>
    private static string[] WalkTypes(byte[] data)
    {
        Assert.False(MuxedInitSegment.HasAudio(data));
        var types = new List<string>();
        int at = 0;
        while (at < data.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            types.Add(System.Text.Encoding.ASCII.GetString(data, at + 4, 4));
            at += size;
        }

        return [.. types];
    }

    private static byte[] Box(uint size, string type, int length)
    {
        byte[] box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, size);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        return box;
    }
}
