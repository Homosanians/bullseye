using Bullseye.Ai.Domain.Plates;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Inference.Plates;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>The <c>plate-ocr-ctc</c> family's input and output conventions (the plate scripts spike's EasyOCR reader, 2026-11-14).</summary>
public sealed class PlateCtcFamilyTests
{
    [Fact]
    public void The_input_keeps_the_plate_s_shape_at_the_entry_s_height_within_its_widths()
    {
        // Height 64: a plate five times as wide as high is 320 wide; a narrow one at least half the height; a very wide one at most the entry's width.
        Assert.Equal(320, PlateCtcFamily.WidthFor(new PixelRect(0, 0, 100, 20), 64, 512));
        Assert.Equal(32, PlateCtcFamily.WidthFor(new PixelRect(0, 0, 10, 40), 64, 512));
        Assert.Equal(512, PlateCtcFamily.WidthFor(new PixelRect(0, 0, 1000, 20), 64, 512));
        Assert.Equal(98, PlateCtcFamily.WidthFor(new PixelRect(0, 0, 91, 60), 64, 512));

        // Padded up to a multiple of 32, so a device that compiles per shape compiles at most 16 of them.
        Assert.Equal(128, PlateCtcFamily.PaddedWidth(98, 512));
        Assert.Equal(320, PlateCtcFamily.PaddedWidth(320, 512));
        Assert.Equal(512, PlateCtcFamily.PaddedWidth(500, 512));
        Assert.Equal(500, PlateCtcFamily.PaddedWidth(500, 490));
    }

    [Fact]
    public void The_input_is_grey_scaled_and_normalised_as_the_entry_says()
    {
        // A 4 x 2 frame: white on the left half, pure red on the right (grey 76, OpenCV's weights rounded), read into 4 x 2 at (x/255 - 0.5) / 0.5.
        const int Width = 4, Height = 2;
        byte[] bgr = new byte[Width * Height * 3];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                int at = ((y * Width) + x) * 3;
                (bgr[at], bgr[at + 1], bgr[at + 2]) = x < 2 ? ((byte)255, (byte)255, (byte)255) : ((byte)0, (byte)0, (byte)255);
            }
        }

        // Rows of 6: the two columns after the plate repeat its last column.
        const int Padded = 6;
        float[] image = new float[Padded * Height];
        PlateCtcFamily.Fill(bgr, Width, new PixelRect(0, 0, Width, Height), image, Width, Padded, Height, 1 / 255f, 0.5f, 0.5f);

        Assert.Equal(1f, image[0], 5);
        Assert.Equal(((76 / 255f) - 0.5f) / 0.5f, image[3], 5);
        Assert.Equal(image[3], image[5], 5);
        Assert.Equal(image[3], image[Padded + 3], 5);
        Assert.Equal(1f, image[Padded], 5);
    }

    [Fact]
    public void The_output_is_the_log_of_each_frame_s_probabilities_in_reading_order()
    {
        // Three frames over a blank and "AB": A, blank, B.
        float[] probabilities = [0.1f, 0.8f, 0.1f, 0.9f, 0.05f, 0.05f, 0.1f, 0.1f, 0.8f];

        PlateSequence forward = PlateCtcFamily.Decode(probabilities, 3, "AB", PlateCtcFamily.LeftToRight);
        PlateSequence mirrored = PlateCtcFamily.Decode(probabilities, 3, "AB", PlateCtcFamily.RightToLeft);

        Assert.Equal(Math.Log(0.8), forward.LogProbability(0, 1), 5);
        Assert.Equal(Math.Log(0.8), forward.LogProbability(2, 2), 5);
        Assert.Equal(Math.Log(0.8), mirrored.LogProbability(0, 2), 5);
        Assert.Equal(Math.Log(1e-9), PlateCtcFamily.Decode([0f, 1f, 0f], 1, "AB", PlateCtcFamily.LeftToRight).LogProbability(0, 0), 5);
        Assert.Throws<ArgumentException>(() => PlateCtcFamily.Decode(probabilities, 3, "ABC", PlateCtcFamily.LeftToRight));
    }
}
