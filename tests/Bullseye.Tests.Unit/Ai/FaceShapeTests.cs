using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Testing;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The not-a-face filter (names on hats, the backs of heads and things that are not faces): a detection is dropped when
/// the detector is unsure or its five landmarks cannot be a face's. Landmarks are made up, left eye first; no real face.
/// </summary>
public sealed class FaceShapeTests
{
    private static readonly PixelRect Box = new(0, 0, 112, 112);

    /// <summary>The alignment template: a frontal face filling the box.</summary>
    private static FacePoint[] Frontal => [.. FaceAlign.Template];

    private static FaceBox Face(FacePoint[] points, double score = 0.9) => new(Box, score, points);

    [Fact]
    public void A_frontal_face_is_a_face()
    {
        Assert.Equal(FaceShapeFault.None, FaceShape.Judge(Face(Frontal)));
    }

    [Fact]
    public void A_face_rolled_forty_degrees_is_still_a_face()
    {
        double turn = 40 * Math.PI / 180;
        FacePoint[] rolled = [.. Frontal.Select(point => Rotate(point, turn))];

        Assert.Equal(FaceShapeFault.None, FaceShape.Judge(Face(rolled)));
    }

    [Fact]
    public void A_face_turned_a_little_is_still_a_face()
    {
        // The nose a third of the eye distance off the eyes' midline: about 35 degrees. The quality marks it down; it is still a face.
        FacePoint[] turned = [new(42, 51), new(72, 51), new(67, 72), new(46, 92), new(71, 92)];

        Assert.Equal(FaceShapeFault.None, FaceShape.Judge(Face(turned)));
    }

    [Fact]
    public void A_face_turned_past_the_cap_is_dropped()
    {
        // Eyes close together, the nose out past the nearer eye: past 60 degrees.
        FacePoint[] profile = [new(50, 51), new(72, 51), new(82, 72), new(58, 92), new(76, 92)];

        Assert.True(FaceShape.Yaw(profile) > FaceShape.MostYaw);
        Assert.Equal(FaceShapeFault.Turned, FaceShape.Judge(Face(profile)));
    }

    [Fact]
    public void The_back_of_a_head_with_its_landmarks_collapsed_is_dropped()
    {
        FacePoint[] collapsed = [new(56, 56), new(57, 56), new(56.5f, 57), new(56, 57.5f), new(57, 57.5f)];
        FacePoint[] onePoint = [new(56, 56), new(56, 56), new(56, 56), new(56, 56), new(56, 56)];

        Assert.Equal(FaceShapeFault.OutOfProportion, FaceShape.Judge(Face(collapsed)));
        Assert.Equal(FaceShapeFault.OutOfProportion, FaceShape.Judge(Face(onePoint)));
    }

    [Fact]
    public void A_hat_brim_read_with_the_nose_and_mouth_above_the_eyes_is_dropped()
    {
        // The face's layout flipped upside down without swapping left and right: no turn or scale fits it.
        FacePoint[] hat = [new(38, 80), new(74, 80), new(56, 60), new(42, 40), new(70, 40)];

        Assert.Equal(FaceShapeFault.Misfit, FaceShape.Judge(Face(hat)));
    }

    [Fact]
    public void A_mouth_above_the_nose_is_dropped()
    {
        FacePoint[] mouthUp = [new(38, 50), new(74, 50), new(56, 92), new(42, 62), new(70, 62)];

        Assert.Equal(FaceShapeFault.Misfit, FaceShape.Judge(Face(mouthUp)));
    }

    [Fact]
    public void Landmarks_on_one_line_are_dropped()
    {
        // A blob's edge: all five points on a row.
        FacePoint[] line = [new(20, 56), new(40, 56), new(56, 56), new(72, 56), new(92, 56)];

        Assert.Equal(FaceShapeFault.Misfit, FaceShape.Judge(Face(line)));
    }

    [Fact]
    public void Landmarks_spread_far_past_the_box_are_dropped()
    {
        FacePoint[] spread = [.. Frontal.Select(point => new FacePoint((point.X * 4) - 168, (point.Y * 4) - 168))];

        Assert.Equal(FaceShapeFault.OutOfProportion, FaceShape.Judge(Face(spread)));
    }

    // ---------- Layouts as the detector gives them on what is not a face ----------

    public static TheoryData<string, FacePoint[]> NotFaces => new()
    {
        // A crop of a hat alone: the points squeezed into the brim, the "mouth" and "nose" above the "eyes".
        { "hat only", [new(40, 30), new(70, 31), new(56, 22), new(45, 15), new(67, 15)] },
        // A hat brim over a face hidden below it: the eyes found on the brim's lower edge, under the nose found on the crown.
        { "eyes below the nose", [new(38, 70), new(74, 70), new(56, 50), new(42, 90), new(70, 90)] },
        // The back of a head: the points bunched near the middle of the hair.
        { "back of a head", [new(52, 60), new(60, 60), new(56, 62), new(53, 64), new(59, 64)] },
        // A blob: points anywhere in the box.
        { "blob", [new(10, 90), new(100, 20), new(30, 30), new(90, 95), new(60, 5)] },
        // An ear and the side of the head: the eyes stacked on one another.
        { "eyes stacked", [new(56, 30), new(58, 70), new(70, 52), new(40, 85), new(45, 95)] },
    };

    [Theory]
    [MemberData(nameof(NotFaces))]
    public void A_layout_a_detector_gives_on_what_is_not_a_face_is_dropped(string what, FacePoint[] landmarks)
    {
        Assert.False(FaceShape.Judge(Face(landmarks)) == FaceShapeFault.None, what);
    }

    [Fact]
    public void The_fit_error_cap_is_inclusive()
    {
        Assert.Equal(0, FaceShape.FitError(Frontal, FaceAlign.ToTemplate(Frontal)), 6);
        Assert.Equal(9.0, FaceShape.MostFitError);
    }

    [Fact]
    public void The_detector_score_floor_is_inclusive()
    {
        Assert.Equal(FaceShapeFault.None, FaceShape.Judge(Face(Frontal, FaceShape.LeastDetectorScore)));
        Assert.Equal(FaceShapeFault.Unsure, FaceShape.Judge(Face(Frontal, FaceShape.LeastDetectorScore - 0.001)));
    }

    [Fact]
    public void The_floors_are_above_the_decoder_s_and_inside_a_face_s_proportions()
    {
        Assert.True(FaceShape.LeastDetectorScore > 0.5);
        Assert.InRange(FaceShape.MostYaw, 0.47, 1.0);
        Assert.True(FaceShape.LeastFill < 1 && FaceShape.MostFill > 1);
    }

    [Fact]
    public void The_family_drops_a_detection_that_is_not_a_face_and_keeps_one_that_is()
    {
        const int width = 320, height = 240;
        var face = new PixelRect(100, 60, 112, 112);
        var hat = new PixelRect(40, 20, 50, 50);
        var unsure = new PixelRect(220, 20, 60, 60);
        var family = new FakeFaceFamily
        {
            Faces =
            [
                new FakeFace(face, 0.9),
                new FakeFace(hat, 0.9) { Landmarks = [new(50, 50), new(75, 50), new(62, 40), new(52, 30), new(72, 30)] },
                new FakeFace(unsure, 0.55),
            ],
        };
        using ITier2Models models = family.Load(default);
        byte[] bgr = new byte[width * height * 3];
        FakeFaceFamily.Paint(bgr, width, face, id: 10, contrast: 40);
        var frame = new DecodedFrame(DateTimeOffset.UnixEpoch, width, height, bgr, new GreyPlane(8, 8, new byte[64]));
        var tier2 = new Tier2Frame(frame, CutOut.Around(new Box(0, 0, 1, 1), width, height, FaceModule.DetectorInput), DateTimeOffset.UnixEpoch)
        {
            Settings = new Dictionary<string, string>(StringComparer.Ordinal),
            Target = new PixelRect(10, 10, 300, 220),
            Label = "person",
        };

        IReadOnlyList<Tier2Finding> found = models.Run(tier2, default);

        Assert.Equal(face, Assert.Single(found).Crop);
    }

    private static FacePoint Rotate(FacePoint point, double angle)
    {
        double x = point.X - 56, y = point.Y - 56;
        return new FacePoint((float)(56 + (x * Math.Cos(angle)) - (y * Math.Sin(angle))), (float)(56 + (x * Math.Sin(angle)) + (y * Math.Cos(angle))));
    }
}
