using System.Text.Json;
using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Domain.Frames;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// The faces family's measurement (a <c>measure</c> job): each frame's head crop, the top of the person's box widened, goes to the
/// detector on a canvas of its own size, so a near face keeps its pixels; the answer is the face's height, quality and whether the person's box was
/// cut, never a vector or an embedding. A fake detector records what it was handed. Synthetic frames only.
/// </summary>
public sealed class FaceMeasureTests
{
    private const int Width = 1920, Height = 1080;
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    // A near person on a 2 MP frame: 800 px tall, so the whole box would be shrunk 2.5 times onto the 320 canvas.
    private static readonly PixelRect Person = new(800, 200, 400, 800);
    private static readonly PixelRect Face = new(950, 260, 100, 120);

    [Fact]
    public void The_measure_class_and_the_edge_rule_are_the_control_host_s()
    {
        Assert.Equal(Tier2Classes.Measure, Tier2Frame.MeasureClass);
        Assert.Equal(Tier2Moments.EdgeMargin, FaceMeasure.EdgeMargin);
        Assert.Equal(Bullseye.Control.Host.Faces.FaceCoverageRuns.MeasuredKind, FaceMeasure.Kind);
    }

    [Fact]
    public void The_head_crop_is_the_top_of_the_person_widened_and_read_at_its_own_resolution()
    {
        var detector = new Recorder([Face]);
        var embedder = new NoEmbedder();
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, embedder)).Load(default);

        IReadOnlyList<Tier2Finding> found = models.Run(Frame(Person, measure: true), default);

        (PixelRect region, int maxSide) = Assert.Single(detector.Calls);
        // 30 % of the person box's height from its top, a tenth of its height above it, a quarter of its width each side.
        Assert.Equal(new PixelRect(700, 120, 600, 320), region);
        Assert.Equal(FaceMeasure.HeadRegion(Person, Width, Height), region);
        Assert.Equal(1f, FaceCanvas.For(region.Width, region.Height, maxSide).Scale);

        Tier2Finding face = Assert.Single(found);
        Assert.Equal(FaceMeasure.Kind, face.Kind);
        using JsonDocument value = JsonDocument.Parse(face.ValueJson);
        Assert.Equal(120, value.RootElement.GetProperty("size_px").GetInt32());
        Assert.InRange(value.RootElement.GetProperty("quality").GetDouble(), 0, 1);
        Assert.False(value.RootElement.GetProperty("cut").GetBoolean());
        Assert.True(value.RootElement.GetProperty("native").GetBoolean());
    }

    [Fact]
    public void A_measured_frame_is_never_embedded_and_its_answer_carries_no_vector_or_picture()
    {
        var detector = new Recorder([Face]);
        var embedder = new NoEmbedder();
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, embedder)).Load(default);

        IReadOnlyList<Tier2Finding> found = models.Run(Frame(Person, measure: true), default);
        IReadOnlyList<Tier2Conclusion> answer = models.Conclude(found, default);

        Tier2Conclusion conclusion = Assert.Single(answer);
        Assert.Null(conclusion.Vector);
        Assert.Equal(0, embedder.Calls);
        Assert.All(found, finding => Assert.Equal(0, finding.Crop.Width * finding.Crop.Height));
    }

    [Fact]
    public void A_person_cut_at_the_bottom_is_marked_cut()
    {
        var nearest = new PixelRect(800, 300, 400, Height - 300);
        var detector = new Recorder([new PixelRect(950, 330, 100, 120)]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        Tier2Finding face = Assert.Single(models.Run(Frame(nearest, measure: true), default));

        Assert.True(JsonDocument.Parse(face.ValueJson).RootElement.GetProperty("cut").GetBoolean());
        Assert.True(FaceMeasure.Cut(nearest, Width, Height));
        Assert.False(FaceMeasure.Cut(Person, Width, Height));
    }

    [Fact]
    public void A_normal_job_still_looks_in_the_whole_box_on_the_detector_s_own_canvas()
    {
        var detector = new Recorder([Face]);
        using ITier2Models models = new FaceTier2Family(_ => new FaceStages(detector, new NoEmbedder())).Load(default);

        Tier2Frame frame = Frame(Person, measure: false);
        models.Run(frame, default);

        (PixelRect region, int maxSide) = Assert.Single(detector.Calls);
        Assert.Equal(FaceTier2Family.Region(frame), region);
        Assert.Equal(FaceModule.DetectorInput, maxSide);
    }

    private static Tier2Frame Frame(PixelRect person, bool measure)
    {
        var frame = new DecodedFrame(T0, Width, Height, new byte[Width * Height * 3], new GreyPlane(8, 8, new byte[64]));
        var box = new Box((float)person.X / Width, (float)person.Y / Height, (float)person.Right / Width, (float)person.Bottom / Height);
        return new Tier2Frame(frame, CutOut.Around(box, Width, Height, FaceModule.DetectorInput), T0)
        {
            Target = person,
            Label = "person",
            Measure = measure,
        };
    }

    /// <summary>A detector that finds the given faces wherever they lie in its region, and records each region and canvas it was handed.</summary>
    private sealed class Recorder(IReadOnlyList<PixelRect> faces) : IFaceDetector
    {
        public List<(PixelRect Region, int MaxSide)> Calls { get; } = [];

        public string Model => "fake-face-detect";

        public string ModelVersion => "1";

        public string Device => "fake";

        public IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, CancellationToken cancellation) =>
            Detect(frame, region, FaceModule.DetectorInput, cancellation);

        public IReadOnlyList<FaceBox> Detect(DecodedFrame frame, PixelRect region, int maxSide, CancellationToken cancellation)
        {
            Calls.Add((region, maxSide));
            return [.. faces
                .Where(face => face.X >= region.X && face.Y >= region.Y && face.Right <= region.Right && face.Bottom <= region.Bottom)
                .Select(face => new FaceBox(face, 0.9, [.. FaceAlign.Template.Select(point => new FacePoint(
                    face.X + (point.X * face.Width / FaceAlign.Size),
                    face.Y + (point.Y * face.Height / FaceAlign.Size)))]))];
        }

        public void Dispose()
        {
        }
    }

    private sealed class NoEmbedder : IFaceEmbedder
    {
        public int Calls { get; private set; }

        public string Model => "fake-face-embed";

        public string ModelVersion => "1";

        public string Device => "fake";

        public float[] Embed(ReadOnlySpan<byte> aligned, CancellationToken cancellation)
        {
            Calls++;
            return [1f, 0f];
        }

        public void Dispose()
        {
        }
    }
}
