using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Tests.Unit.AiDomain;

public class CutOutTests
{
    [Fact]
    public void CutOut_is_twice_the_box_and_never_scaled_up()
    {
        // A 300 px box on a 1920 × 1080 frame: a 600 px square, scaled down to the 384 px input.
        CutOutArea large = CutOut.Around(Pixels(800, 300, 1100, 600, 1920, 1080), 1920, 1080, 384);
        Assert.Equal(600, large.Source.Width);
        Assert.Equal(600, large.Source.Height);
        Assert.Equal(384f / 600f, large.Scale, 3);
        Assert.Equal(950, large.Source.X + (large.Source.Width / 2));
        Assert.Equal(450, large.Source.Y + (large.Source.Height / 2));

        // A 60 px box: the model's input, 384 px, at scale 1, never more.
        CutOutArea small = CutOut.Around(Pixels(900, 500, 960, 560, 1920, 1080), 1920, 1080, 384);
        Assert.Equal(384, small.Source.Width);
        Assert.Equal(1f, small.Scale);
    }

    [Fact]
    public void CutOut_is_clamped_inside_the_frame()
    {
        CutOutArea corner = CutOut.Around(Pixels(1800, 980, 1920, 1080, 1920, 1080), 1920, 1080, 384);
        Assert.Equal(1920, corner.Source.Right);
        Assert.Equal(1080, corner.Source.Bottom);
        Assert.Equal(384, corner.Source.Width);

        // Twice a 700 px box is wider than the frame is high: the square is the frame's height.
        CutOutArea huge = CutOut.Around(Pixels(600, 200, 1300, 900, 1920, 1080), 1920, 1080, 384);
        Assert.Equal(1080, huge.Source.Width);
        Assert.Equal(0, huge.Source.Y);
        Assert.InRange(huge.Source.X, 0, 1920 - 1080);

        // A frame smaller than the input: all of it, unscaled; the model's input is letterboxed.
        CutOutArea tiny = CutOut.Around(new Box(0.4f, 0.4f, 0.6f, 0.6f), 320, 240, 384);
        Assert.Equal(new PixelRect(40, 0, 240, 240), tiny.Source);
        Assert.Equal(1f, tiny.Scale);
    }

    [Fact]
    public void Above_the_families_largest_side_the_cut_out_takes_the_lower_part_of_the_box()
    {
        // A 1000 px vehicle on a 4K frame: 2000 px would lose the plate (Task 1), so 800 px around the vehicle's lower part.
        CutOutArea area = CutOut.Around(Pixels(1000, 600, 2000, 1600, 3840, 2160), 3840, 2160, 384, maxSide: 800);
        Assert.Equal(800, area.Source.Width);
        Assert.Equal(1500, area.Source.X + 400);
        Assert.Equal(1800, area.Source.Bottom);
        Assert.True(area.Source.Y > 600);
    }

    [Fact]
    public void A_box_maps_through_when_the_aspects_agree_and_covers_both_readings_when_they_do_not()
    {
        var box = new Box(0.1f, 0.2f, 0.3f, 0.4f);
        Assert.Equal(box, CutOut.Map(box, 640, 360, 1920, 1080));
        Assert.Equal(box, CutOut.Map(box, 0, 0, 1920, 1080));

        // A 4:3 sub of a 16:9 main: squeezed (the same fractions) or a centred crop (x pulled to the middle); the area covers both.
        Box mapped = CutOut.Map(box, 704, 528, 1920, 1080);
        Assert.Equal(0.1f, mapped.X1, 3);
        Assert.Equal(0.5f + ((0.3f - 0.5f) * 0.75f), mapped.X2, 3);
        Assert.Equal(0.2f, mapped.Y1, 3);
        Assert.Equal(0.4f, mapped.Y2, 3);
    }

    [Fact]
    public void The_path_gives_the_nearest_box_to_a_moment()
    {
        var start = DateTimeOffset.FromUnixTimeMilliseconds(1_000_000);
        (int, Box)[] path = [(0, new Box(0, 0, 0.1f, 0.1f)), (1000, new Box(0.5f, 0.5f, 0.6f, 0.6f))];
        Assert.Equal(path[1].Item2, CutOut.At(path, start, start.AddMilliseconds(800)));
        Assert.Equal(path[0].Item2, CutOut.At(path, start, start.AddMilliseconds(-50)));
        Assert.Null(CutOut.At([], start, start));
    }

    private static Box Pixels(float x1, float y1, float x2, float y2, int width, int height) => new(x1 / width, y1 / height, x2 / width, y2 / height);
}
