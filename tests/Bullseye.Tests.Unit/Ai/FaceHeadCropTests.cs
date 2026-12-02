using System.Text.Json;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Tier2;
using static Bullseye.Tests.Unit.Ai.FaceMeasureTests;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The normal pass reads an upright person's head crop: the top of the box, widened, on a canvas of its own size up to
/// <see cref="FaceModule.HeadCanvas"/>, so a near face is no longer shrunk with the whole box onto the 320 canvas. A box that would not be
/// shrunk, or a person who is not upright, is read whole as before. The face is still aligned from the frame's own pixels. A fake detector
/// records what it was handed. Synthetic frames only.
/// </summary>
public sealed class FaceHeadCropTests
{
    private const int Width = 1920, Height = 1080;

    [Fact]
    public void A_near_upright_person_s_faces_are_looked_for_in_the_head_crop_on_its_own_canvas()
    {
        // 800 px tall: the whole box (880 px with its margin) would be shrunk 2.75 times onto 320.
        var person = new PixelRect(800, 200, 400, 800);
        var face = new PixelRect(950, 260, 100, 120);
        var detector = new Recorder([face]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        Tier2Finding found = Assert.Single(models.Run(Frame(person, measure: false), default));

        (PixelRect region, int canvas) = Assert.Single(detector.Calls);
        Assert.Equal(FaceHead.Region(person, Width, Height), region);
        Assert.Equal(FaceModule.HeadCanvas, canvas);
        // The 600 x 320 head crop on a 480 canvas: shrunk 1.25 times, not 2.75.
        Assert.Equal(0.8f, FaceCanvas.For(region.Width, region.Height, canvas).Scale);

        // The face stays in the frame's own pixels, where it is aligned from.
        using JsonDocument value = JsonDocument.Parse(found.ValueJson);
        Assert.Equal(face, Box(value.RootElement.GetProperty("box")));
        Assert.Equal(120, value.RootElement.GetProperty("size_px").GetInt32());
    }

    [Fact]
    public void A_short_box_is_read_whole_on_the_detector_s_own_canvas()
    {
        // 250 px tall: the whole box with its margin (300 px) fits 320 unshrunk, so the head crop would buy nothing.
        var person = new PixelRect(900, 400, 100, 250);
        var detector = new Recorder([]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        Tier2Frame frame = Frame(person, measure: false);
        models.Run(frame, default);

        (PixelRect region, int canvas) = Assert.Single(detector.Calls);
        Assert.Equal(new PixelRect(890, 375, 120, 300), region);
        Assert.Equal(FaceModule.DetectorInput, canvas);
    }

    [Fact]
    public void A_person_lying_down_is_read_whole()
    {
        var person = new PixelRect(500, 600, 800, 300);
        var detector = new Recorder([]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        models.Run(Frame(person, measure: false), default);

        (PixelRect region, int canvas) = Assert.Single(detector.Calls);
        Assert.Equal(new PixelRect(420, 570, 960, 360), region);
        Assert.Equal(FaceModule.DetectorInput, canvas);
    }

    [Fact]
    public void A_near_person_cut_at_the_chest_gets_a_head_crop_reaching_down_by_the_box_s_width()
    {
        // Head and shoulders only, cut at the picture's bottom: 600 px tall, 400 wide. The head is a third of this box, not a seventh, so
        // the crop reaches 0.8 of the width (320 px) below the box's top rather than 30 % of its height (180 px).
        var person = new PixelRect(800, 480, 400, 600);
        var detector = new Recorder([]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        models.Run(Frame(person, measure: false), default);

        (PixelRect region, int canvas) = Assert.Single(detector.Calls);
        Assert.Equal(new PixelRect(700, 420, 600, 380), region);
        Assert.Equal(FaceModule.HeadCanvas, canvas);
    }

    [Fact]
    public void The_nearest_moment_of_an_approaching_person_cut_at_the_feet_gets_a_head_crop()
    {
        // The near-moment fixture's last box: 383 px wide, 680 px of a 1,150 px person showing, cut at the picture's bottom. Under twice
        // as tall as wide only because the feet are out of the picture.
        var person = new PixelRect(768, 400, 383, 680);
        var face = new PixelRect(910, 434, 102, 127);
        var detector = new Recorder([face]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        Assert.Single(models.Run(Frame(person, measure: false), default));

        (PixelRect region, int canvas) = Assert.Single(detector.Calls);
        Assert.Equal(FaceHead.Region(person, Width, Height), region);
        Assert.Equal(FaceModule.HeadCanvas, canvas);
        Assert.True(region.Height < person.Height * 0.6);
    }

    [Fact]
    public void A_person_lying_at_the_bottom_of_the_picture_is_read_whole()
    {
        var person = new PixelRect(500, 780, 800, 300);
        var detector = new Recorder([]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        models.Run(Frame(person, measure: false), default);

        (_, int canvas) = Assert.Single(detector.Calls);
        Assert.Equal(FaceModule.DetectorInput, canvas);
    }

    private static PixelRect Box(JsonElement box) => new(box[0].GetInt32(), box[1].GetInt32(), box[2].GetInt32(), box[3].GetInt32());

    [Fact]
    public void The_head_canvas_is_a_detector_canvas_between_the_detector_s_own_and_the_measurement_s()
    {
        Assert.Equal(0, FaceModule.HeadCanvas % FaceCanvas.Multiple);
        Assert.InRange(FaceModule.HeadCanvas, FaceModule.DetectorInput + 1, FaceMeasure.MostCanvas - 1);
    }
}
