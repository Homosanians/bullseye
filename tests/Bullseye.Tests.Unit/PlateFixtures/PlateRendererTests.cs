using System.Security.Cryptography;
using Bullseye.Tools.PlateFixtures;

namespace Bullseye.Tests.Unit.PlateFixtures;

public class PlateRendererTests
{
    [Fact]
    public void Same_seed_renders_the_same_plates()
    {
        for (int i = 0; i < 5; i++)
        {
            PlateSample a = PlateRenderer.RenderVehicle(7, i, 320, 240, 20 + (i * 8));
            PlateSample b = PlateRenderer.RenderVehicle(7, i, 320, 240, 20 + (i * 8));

            Assert.Equal(a.Text, b.Text);
            Assert.Equal(a.Plate, b.Plate);
            Assert.Equal(SHA256.HashData(a.Image.Pixels), SHA256.HashData(b.Image.Pixels));
        }
    }

    [Fact]
    public void Another_seed_renders_other_plates()
    {
        PlateSample a = PlateRenderer.RenderVehicle(7, 0, 320, 240, 30);
        PlateSample b = PlateRenderer.RenderVehicle(8, 0, 320, 240, 30);

        Assert.NotEqual(SHA256.HashData(a.Image.Pixels), SHA256.HashData(b.Image.Pixels));
    }

    [Fact]
    public void A_text_follows_one_of_the_made_up_formats()
    {
        var random = new Random(3);
        for (int i = 0; i < 200; i++)
        {
            string spaced = PlateRenderer.PlateText(random);

            string shape = string.Concat(spaced.Select(c => char.IsDigit(c) ? 'D' : char.IsLetter(c) ? 'L' : c));
            Assert.Contains(shape, PlateRenderer.Formats);
        }
    }

    [Fact]
    public void The_plate_lies_inside_the_picture_and_has_about_its_nominal_height()
    {
        for (int i = 0; i < 20; i++)
        {
            PlateSample s = PlateRenderer.RenderVehicle(1, i, 640, 480, 40);

            Assert.InRange(s.Plate.X0, 0, 640);
            Assert.InRange(s.Plate.X1, s.Plate.X0, 640);
            Assert.InRange(s.Plate.Height, 38, 40 * 1.8);
        }
    }

    [Fact]
    public void A_clip_frame_is_the_same_for_the_same_seed_and_index()
    {
        var frame1 = new byte[160 * 90 * 3];
        var frame2 = new byte[160 * 90 * 3];

        Box b1 = new ClipRenderer(5, 160, 90, 10).Render(4, frame1);
        Box b2 = new ClipRenderer(5, 160, 90, 10).Render(4, frame2);

        Assert.Equal(b1, b2);
        Assert.Equal(frame1, frame2);
    }

    [Fact]
    public void The_png_writer_writes_a_signature_and_an_end_chunk()
    {
        using var stream = new MemoryStream();

        Png.Write(stream, new RgbImage(4, 3));

        byte[] bytes = stream.ToArray();
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, bytes[..4]);
        Assert.Equal("IEND"u8.ToArray(), bytes[^8..^4]);
    }
}
