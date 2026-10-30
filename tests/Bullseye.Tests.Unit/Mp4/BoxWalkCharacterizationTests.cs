using System.Buffers.Binary;
using Bullseye.Media.Mp4;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// Pins how the walk over a run of child boxes in memory (what an init segment, a moov, a moof and a sample entry are
/// read with) takes the edge cases, from before it moved: only whole boxes of at least their header pass. It is reached
/// through <see cref="MuxedInitSegment.HasAudio"/>, which walks an init with it.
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
        Assert.Throws<InvalidDataException>(() => MuxedInitSegment.HasAudio(data));
    }

    [Fact]
    public void An_empty_run_is_taken()
    {
        Assert.False(MuxedInitSegment.HasAudio([]));
    }

    [Fact]
    public void A_run_of_whole_boxes_is_taken()
    {
        // The walk reads an init through it; a run without a moov has no audio. The order of the boxes walked is pinned
        // byte for byte by MuxedInitSegmentTests' WithoutAudio and WithAudio.
        Assert.False(MuxedInitSegment.HasAudio([.. Box(12, "ftyp", 12), .. Box(8, "free", 8)]));
    }

    private static byte[] Box(uint size, string type, int length)
    {
        byte[] box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, size);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
        return box;
    }
}
