using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Paths;
using Bullseye.Ai.Domain.Tier2;
using Bullseye.Ai.Testing;
using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// A synthetic person walking towards a 2 MP camera: six path records half a second apart, the person growing from
/// 300 to 1,150 px tall, cut at the picture's bottom from the fourth on. Their face is a ninth of their full height. The second pass's
/// moments are picked from the path by the plates' rule (every box off every edge, today's rule for faces too) and by the faces' rule (a
/// box cut at the bottom counts), each moment's frame is read by the faces family over a fake detector, and the reads go through the
/// coverage count. No real face or person anywhere.
/// </summary>
public sealed class FaceNearMomentTests
{
    private const int Width = 1920, Height = 1080;
    private static readonly DateTimeOffset Start = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_approaching_person_s_near_moment_gives_a_face_of_80_px_where_today_s_moments_stay_under_it()
    {
        byte[] path = ApproachingPath();

        int[] today = Read(path, bottomCut: false);
        int[] near = Read(path, bottomCut: true);

        Assert.All(today, size => Assert.InRange(size, 1, FaceEnrolment.LeastSizePx - 1));
        Assert.InRange(near.Max(), FaceEnrolment.LeastSizePx, int.MaxValue);

        // What the coverage count reports for the track: a face of 80 px read, and no longer a head big enough left unread.
        CoverageCamera before = Coverage(path, today), after = Coverage(path, near);
        Assert.Equal((0, 1), (before.Face80, before.LostNotRead));
        Assert.Equal((1, 0), (after.Face80, after.LostNotRead));
        Assert.True(after.Height.Median > before.Height.Median);
    }

    /// <summary>The person's box per record: the top moving down 60 px and the full height growing 170 px a record, a third as wide.</summary>
    private static byte[] ApproachingPath() =>
        PathCodec.WriteBoxes([.. Enumerable.Range(0, 6).Select(k =>
        {
            int top = 100 + (60 * k), tall = Tall(k), wide = tall / 3;
            return (500 * k, new Box((960f - (wide / 2)) / Width, (float)top / Height, (960f + (wide / 2)) / Width, Math.Min(1f, (float)(top + tall) / Height)));
        })]);

    private static int Tall(int k) => 300 + (170 * k);

    /// <summary>The face heights the faces family reads at the second pass's moments, by the rule given.</summary>
    private static int[] Read(byte[] path, bool bottomCut)
    {
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(path);
        var sizes = new List<int>();
        foreach (DateTimeOffset moment in Tier2Moments.Largest(path, Start, 5, bottomCut: bottomCut))
        {
            int ms = (int)(moment - Start).TotalMilliseconds, k = ms / 500;
            (_, float x1, float y1, float x2, float y2) = boxes.Single(box => box.Ms == ms);
            var person = new PixelRect((int)Math.Round(x1 * Width), (int)Math.Round(y1 * Height),
                (int)Math.Round((x2 - x1) * Width), (int)Math.Round((y2 - y1) * Height));

            // The face is a ninth of the person's full height (a box cut at the bottom is shorter than the person), near the box's top.
            int face = Tall(k) / 9;
            var fake = new FakeFaceFamily { Faces = [new FakeFace(new PixelRect(960 - (face * 2 / 5), person.Y + (Tall(k) * 3 / 100), face * 4 / 5, face), 0.9)] };
            using ITier2Models models = fake.Load(default);
            IReadOnlyList<Tier2Finding> found = models.Run(FaceMeasureTests.Frame(person, measure: false), default);
            foreach (Tier2Conclusion conclusion in models.Conclude(found))
            {
                sizes.Add(JsonDocument.Parse(conclusion.ValueJson).RootElement.GetProperty("size_px").GetInt32());
            }
        }

        return [.. sizes];
    }

    private static CoverageCamera Coverage(byte[] path, int[] sizes) =>
        Assert.Single(FaceCoverage.Of([new CoverageTrack("cam", path, [.. sizes.Select(size => new CoverageRead("job", size, 0.5, Settles: false))])], _ => Height));
}
