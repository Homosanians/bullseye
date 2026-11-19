using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Tests.Unit.Ai;

public class LetterboxTests
{
    [Fact]
    public void A_sixteen_by_nine_frame_is_padded_top_and_bottom_and_boxes_map_back()
    {
        var letterbox = Letterbox.For(640, 360, 640, 640, ModelEntry.LetterboxResize);

        Assert.Equal(1f, letterbox.ScaleX);
        Assert.Equal(0f, letterbox.PadX);
        Assert.Equal(140f, letterbox.PadY);

        // A box from (64, 36) to (320, 180) in the frame sits 140 px lower in the model's input.
        Box box = letterbox.ToFrame(64f, 176f, 320f, 320f);
        Assert.Equal(0.1f, box.X1, 4);
        Assert.Equal(0.1f, box.Y1, 4);
        Assert.Equal(0.5f, box.X2, 4);
        Assert.Equal(0.5f, box.Y2, 4);
    }

    [Theory]
    [InlineData(640, 360, 640, 384)] // 16:9 sub stream
    [InlineData(1920, 1080, 640, 384)]
    [InlineData(640, 480, 640, 480)] // 4:3, already a multiple of 32
    [InlineData(1440, 1080, 640, 480)] // scales to exactly 480: not rounded past it
    [InlineData(704, 576, 640, 544)] // D1 / PAL
    [InlineData(360, 640, 384, 640)] // portrait
    [InlineData(640, 512, 640, 512)] // a multiple of 32 stays
    [InlineData(640, 640, 640, 640)]
    [InlineData(320, 180, 640, 384)] // a smaller frame is scaled up, as by the fixed letterbox
    [InlineData(640, 20, 640, 32)] // never under one stride
    public void A_dynamic_input_is_the_frame_scaled_to_640_with_each_side_rounded_up_to_32(int width, int height, int inputWidth, int inputHeight)
    {
        Assert.Equal((inputWidth, inputHeight), Letterbox.InputFor(width, height, 640, 640, 32));
    }

    [Fact]
    public void A_sixteen_by_nine_frame_at_640_by_384_has_12_px_bands_and_boxes_map_back()
    {
        (int w, int h) = Letterbox.InputFor(640, 360, 640, 640, 32);
        var letterbox = Letterbox.For(640, 360, w, h, ModelEntry.LetterboxResize);

        Assert.Equal((1f, 0f, 12f), (letterbox.ScaleY, letterbox.PadX, letterbox.PadY));

        // A box from (64, 36) to (320, 180) in the frame sits 12 px lower in the model's input.
        Box box = letterbox.ToFrame(64f, 48f, 320f, 192f);
        Assert.Equal(0.1f, box.X1, 4);
        Assert.Equal(0.1f, box.Y1, 4);
        Assert.Equal(0.5f, box.X2, 4);
        Assert.Equal(0.5f, box.Y2, 4);
    }

    [Theory]
    [InlineData(704, 576)]
    [InlineData(360, 640)]
    [InlineData(1440, 1080)]
    public void A_box_in_a_dynamic_input_maps_back_to_the_same_place_in_the_frame(int width, int height)
    {
        (int w, int h) = Letterbox.InputFor(width, height, 640, 640, 32);
        var letterbox = Letterbox.For(width, height, w, h, ModelEntry.LetterboxResize);

        // The frame fills the input's longer side; the bands are only on the other, and smaller than one stride.
        Assert.True(letterbox.PadX < 16 && letterbox.PadY < 16, $"{letterbox.PadX}, {letterbox.PadY}");
        Assert.True(letterbox.PadX == 0 || letterbox.PadY == 0);

        // The frame's (0.1, 0.2)-(0.6, 0.9), carried into the input and back.
        float X(float f) => (f * width * letterbox.ScaleX) + letterbox.PadX;
        float Y(float f) => (f * height * letterbox.ScaleY) + letterbox.PadY;
        Box box = letterbox.ToFrame(X(0.1f), Y(0.2f), X(0.6f), Y(0.9f));
        Assert.Equal(0.1f, box.X1, 4);
        Assert.Equal(0.2f, box.Y1, 4);
        Assert.Equal(0.6f, box.X2, 4);
        Assert.Equal(0.9f, box.Y2, 4);
    }

    [Fact]
    public void A_704_by_576_frame_is_padded_10_px_top_and_bottom_at_640_by_544()
    {
        var letterbox = Letterbox.For(704, 576, 640, 544, ModelEntry.LetterboxResize);

        Assert.Equal(640f / 704f, letterbox.ScaleX, 5);
        Assert.Equal((0f, 10f), (letterbox.PadX, letterbox.PadY));
    }

    [Fact]
    public void A_letterboxed_input_holds_the_frame_between_grey_bands()
    {
        // A white 4 x 2 frame into a 4 x 4 input: rows 0 and 3 are padding, rows 1 and 2 the frame.
        byte[] bgr = [.. Enumerable.Repeat((byte)255, 4 * 2 * 3)];
        var letterbox = Letterbox.For(4, 2, 4, 4, ModelEntry.LetterboxResize);
        var input = new float[3 * 4 * 4];

        letterbox.Fill(bgr, input, ModelEntry.Rgb, 1f, null, null);

        Assert.Equal(114f, input[0]);
        Assert.Equal(255f, input[4]);
        Assert.Equal(255f, input[11]);
        Assert.Equal(114f, input[12]);
    }

    [Fact]
    public void A_stretched_input_maps_boxes_back_without_padding()
    {
        var letterbox = Letterbox.For(640, 360, 640, 640, ModelEntry.StretchResize);

        Assert.Equal(0f, letterbox.PadX);
        Assert.Equal(0f, letterbox.PadY);
        Box box = letterbox.ToFrame(64f, 64f, 320f, 320f);
        Assert.Equal(0.1f, box.X1, 4);
        Assert.Equal(0.1f, box.Y1, 4);
        Assert.Equal(0.5f, box.X2, 4);
        Assert.Equal(0.5f, box.Y2, 4);
    }

    [Fact]
    public void Channel_order_scale_mean_and_std_follow_the_entry()
    {
        // One pixel, B 10, G 20, R 30, stretched to one input pixel.
        byte[] bgr = [10, 20, 30];
        var letterbox = Letterbox.For(1, 1, 1, 1, ModelEntry.StretchResize);
        var input = new float[3];

        letterbox.Fill(bgr, input, ModelEntry.Rgb, 0.1f, [1f, 1f, 1f], [2f, 2f, 2f]);

        Assert.Equal((3f - 1f) / 2f, input[0], 4);
        Assert.Equal((2f - 1f) / 2f, input[1], 4);
        Assert.Equal((1f - 1f) / 2f, input[2], 4);

        letterbox.Fill(bgr, input, ModelEntry.Bgr, 1f, null, null);
        Assert.Equal([10f, 20f, 30f], input);
    }

    [Theory]
    [InlineData(ModelEntry.LetterboxResize)]
    [InlineData(ModelEntry.StretchResize)]
    public void Boxes_mapped_back_lie_within_zero_and_one(string resize)
    {
        var letterbox = Letterbox.For(640, 360, 640, 640, resize);

        // Boxes that reach into the padding or past the input's edges.
        Box box = letterbox.ToFrame(-20f, 10f, 700f, 630f);

        Assert.InRange(box.X1, 0f, 1f);
        Assert.InRange(box.Y1, 0f, 1f);
        Assert.InRange(box.X2, 0f, 1f);
        Assert.InRange(box.Y2, 0f, 1f);
        Assert.True(box.X2 >= box.X1 && box.Y2 >= box.Y1);
    }

    [Fact]
    public void An_unknown_resize_mode_is_refused()
    {
        Assert.Throws<ArgumentException>(() => Letterbox.For(640, 360, 640, 640, "crop"));
    }
}
