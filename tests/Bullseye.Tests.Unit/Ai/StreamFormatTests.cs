using Bullseye.Ai.Domain.Decode;

namespace Bullseye.Tests.Unit.Ai;

public class StreamFormatTests
{
    [Theory]
    [InlineData(704, 576)]
    [InlineData(640, 480)]
    [InlineData(720, 576)]
    public void A_sub_stream_that_squeezes_a_16_9_picture_is_analysed_in_the_pictures_shape(int width, int height)
    {
        StreamFormat format = Format(width, height) with { Picture = new PictureShape(1920, 1080) };

        Assert.Equal(1080.0 / 1920, format.Aspect, 6);
    }

    [Theory]
    [InlineData(640, 360, 1920, 1080)] // the same shape
    [InlineData(1280, 720, 2560, 1440)] // the same shape, other sizes
    [InlineData(640, 360, 2688, 1944)] // a 16:9 sub stream under a 4:3 main stream: a crop or bars, not a squeeze
    [InlineData(640, 480, 1080, 1920)] // a turned main stream
    [InlineData(360, 640, 1920, 1080)] // a turned sub stream
    public void A_sub_stream_that_does_not_squeeze_the_picture_keeps_its_own_shape(int width, int height, int pictureWidth, int pictureHeight)
    {
        StreamFormat format = Format(width, height) with { Picture = new PictureShape(pictureWidth, pictureHeight) };

        Assert.Equal((double)height / width, format.Aspect, 6);
    }

    [Fact]
    public void With_no_picture_known_the_stream_pixels_are_the_shape()
    {
        Assert.Equal(576.0 / 704, Format(704, 576).Aspect, 6);
        Assert.Equal(576.0 / 704, (Format(704, 576) with { Picture = new PictureShape(0, 0) }).Aspect, 6);
    }

    private static StreamFormat Format(int width, int height) => new(StreamFormat.H264, width, height, ReadOnlyMemory<byte>.Empty, []);
}
