using System.Buffers.Binary;
using System.IO.Compression;
using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Tests.Unit.Control;

public class PrivacyMaskPictureTests
{
    private static readonly IReadOnlyList<ZonePoint> LeftHalf = [new(0, 0), new(0.5, 0), new(0.5, 1), new(0, 1)];

    [Fact]
    public void Inside_a_mask_is_black_and_outside_is_clear()
    {
        PrivacyMaskPicture picture = PrivacyMaskPicture.Draw([LeftHalf], 20, 10);

        Assert.True(picture.IsBlack(0, 0));
        Assert.True(picture.IsBlack(9, 9));
        Assert.False(picture.IsBlack(11, 5));
        Assert.False(picture.IsBlack(19, 0));
        Assert.True(picture.Any());
        Assert.False(PrivacyMaskPicture.Draw([], 20, 10).Any());
    }

    [Fact]
    public void A_pixel_the_rim_only_touches_is_black_too()
    {
        // A thin sliver between pixel centres: no centre is inside it, yet every pixel it crosses is black.
        IReadOnlyList<ZonePoint> sliver = [new(0.1, 0.42), new(0.9, 0.42), new(0.9, 0.44), new(0.1, 0.44)];

        PrivacyMaskPicture picture = PrivacyMaskPicture.Draw([sliver], 10, 10);

        Assert.All(Enumerable.Range(1, 8), x => Assert.True(picture.IsBlack(x, 4)));
        Assert.False(picture.IsBlack(5, 2));
        Assert.False(picture.IsBlack(5, 6));
    }

    [Fact]
    public void A_window_draws_the_part_of_the_picture_a_crop_shows()
    {
        // The crop is the right half: the left-half mask reaches only its first column, at its edge.
        PrivacyMaskPicture right = PrivacyMaskPicture.Draw([LeftHalf], 10, 10, new PictureWindow(0.5, 0, 0.5, 1));
        PrivacyMaskPicture left = PrivacyMaskPicture.Draw([LeftHalf], 10, 10, new PictureWindow(0, 0, 0.5, 1));

        Assert.All(Enumerable.Range(0, 10), y => Assert.True(left.IsBlack(9, y)));
        Assert.False(right.IsBlack(5, 5));
    }

    [Fact]
    public void The_png_is_one_bit_with_black_and_clear_and_holds_the_pixels()
    {
        PrivacyMaskPicture picture = PrivacyMaskPicture.Draw([LeftHalf], 20, 3);
        byte[] png = picture.ToPng();

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
        Assert.Equal(20, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal((byte)1, png[24]);
        Assert.Equal((byte)3, png[25]);

        int idat = IndexOf(png, "IDAT"u8.ToArray());
        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(idat - 4));
        using var zlib = new ZLibStream(new MemoryStream(png, idat + 4, length), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        byte[] rows = raw.ToArray();

        // Three rows of a filter byte and three bytes; the first ten pixels black (with the rim's column), the rest clear.
        Assert.Equal(3 * 4, rows.Length);
        Assert.Equal(new byte[] { 0, 0xFF, 0xE0, 0x00 }, rows[..4]);
        Assert.StartsWith("data:image/png;base64,", picture.ToDataAddress(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_large_frame_takes_a_picture_of_at_most_1280_wide()
    {
        Assert.Equal((640, 360), PrivacyMaskPicture.SizeFor(640, 360));
        Assert.Equal((1280, 720), PrivacyMaskPicture.SizeFor(3840, 2160));
        Assert.Equal((1280, 724), PrivacyMaskPicture.SizeFor(2688, 1520));
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }

        return -1;
    }
}
