using System.Text.Json;
using Bullseye.Ai.Domain.Tier2;

namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// The faces module's measurement, on a <see cref="Tier2Frame.Measure"/> job: what a track could give, not what is
/// kept. In each frame the head crop (the top <see cref="HeadShare"/> of the person's box, widened) goes to the detector on a canvas of its
/// own size up to <see cref="MostCanvas"/>, so a near face keeps its pixels where the normal pass shrinks the whole box onto
/// <see cref="FaceModule.DetectorInput"/>. The frame's largest face is answered as its height, quality, whether the person's box was cut at an edge
/// and whether the crop was read unshrunk: numbers only. Nothing is embedded and no crop picture is asked for.
/// </summary>
public static class FaceMeasure
{
    /// <summary>The kind of a measured frame's answer: the control host only counts it.</summary>
    public const string Kind = "face_measure";

    /// <summary>The share of the person's box, from its top, the head crop takes.</summary>
    public const double HeadShare = 0.3;

    /// <summary>How much the head crop is widened on each side, as a share of the person box's width (a turned or leaning head).</summary>
    public const double HeadWiden = 0.25;

    /// <summary>How far above the person's box the head crop reaches, as a share of its height (a box that clips the top of the head).</summary>
    public const double HeadAbove = 0.1;

    /// <summary>How near the picture's edge (a fraction) a box side must be to count as cut: the control host's <c>Tier2Moments.EdgeMargin</c>.</summary>
    public const float EdgeMargin = 0.005f;

    /// <summary>The largest canvas a head crop is read on: a crop larger than this (a person filling a 4K picture) is shrunk to it.</summary>
    public const int MostCanvas = 1280;

    /// <summary>The head crop of a person's box in the frame's pixels, inside the frame; null when none of it is.</summary>
    public static PixelRect? HeadRegion(PixelRect person, int width, int height)
    {
        int widen = (int)Math.Round(person.Width * HeadWiden);
        int above = (int)Math.Round(person.Height * HeadAbove);
        int x1 = Math.Clamp(person.X - widen, 0, width), y1 = Math.Clamp(person.Y - above, 0, height);
        int x2 = Math.Clamp(person.Right + widen, 0, width), y2 = Math.Clamp(person.Y + (int)Math.Round(person.Height * HeadShare), 0, height);
        return x2 > x1 && y2 > y1 ? new PixelRect(x1, y1, x2 - x1, y2 - y1) : null;
    }

    /// <summary>The canvas a head crop is read on: its longer side rounded up to <see cref="FaceCanvas.Multiple"/>, at least the detector's own, at most <see cref="MostCanvas"/>.</summary>
    public static int CanvasFor(PixelRect region)
    {
        int longer = Math.Max(region.Width, region.Height);
        int side = FaceCanvas.Multiple * (int)Math.Ceiling(longer / (double)FaceCanvas.Multiple);
        return Math.Clamp(side, FaceModule.DetectorInput, MostCanvas);
    }

    /// <summary>Whether the person's box lies within <see cref="EdgeMargin"/> of an edge of the frame.</summary>
    public static bool Cut(PixelRect person, int width, int height) =>
        person.X <= EdgeMargin * width || person.Y <= EdgeMargin * height
        || person.Right >= (1 - EdgeMargin) * width || person.Bottom >= (1 - EdgeMargin) * height;

    /// <summary>
    /// The frame's largest face in the person's head crop, as a finding of <see cref="Kind"/> with no crop; none without a person's box or
    /// a face with its five landmarks.
    /// </summary>
    internal static Tier2Finding? Read(Tier2Frame frame, IFaceDetector detector, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(detector);
        int width = frame.Frame.Width, height = frame.Frame.Height;
        if (frame.Target is not { } person || HeadRegion(person, width, height) is not { } head)
        {
            return null;
        }

        int canvas = CanvasFor(head);
        FaceBox? face = detector.Detect(frame.Frame, head, canvas, cancellation)
            .Where(each => each.Rect.Width > 0 && each.Landmarks.Count == FaceAlign.Template.Count)
            .OrderByDescending(each => each.Rect.Height)
            .FirstOrDefault();
        if (face is null)
        {
            return null;
        }

        byte[] crop = FaceAlign.Align(frame.Frame.Bgr.Span, width, height, face.Landmarks);
        double quality = FaceQuality.Score(face.Rect.Height, FaceQuality.Sharpness(crop, FaceAlign.Size), FaceQuality.Pose(face.Landmarks), face.Score);
        bool native = FaceCanvas.For(head.Width, head.Height, detector.TakesAnySize ? canvas : FaceModule.DetectorInput).Scale >= 1f;
        string value = JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["size_px"] = face.Rect.Height,
            ["quality"] = Math.Round(quality, 4),
            ["cut"] = Cut(person, width, height),
            ["native"] = native,
        });
        return new Tier2Finding(Kind, value, face.Score, default);
    }

    /// <summary>The measured findings answered as they are, one conclusion each, with no vector.</summary>
    internal static IReadOnlyList<Tier2Conclusion> Conclude(IReadOnlyList<Tier2Finding> found)
    {
        ArgumentNullException.ThrowIfNull(found);
        return [.. found.Select((finding, index) => (finding, index)).Where(each => each.finding.Kind == Kind)
            .Select(each => new Tier2Conclusion(each.index, each.finding.ValueJson, each.finding.Confidence))];
    }
}
