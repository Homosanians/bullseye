namespace Bullseye.Ai.Domain.Faces;

/// <summary>Why a detection is not taken for a face.</summary>
public enum FaceShapeFault
{
    /// <summary>It is taken for a face.</summary>
    None,

    /// <summary>The detector's score is under <see cref="FaceShape.LeastDetectorScore"/>.</summary>
    Unsure,

    /// <summary>The landmarks are collapsed together, or spread far past the box: no face's size.</summary>
    OutOfProportion,

    /// <summary>The landmarks do not fit the alignment template: no face's layout (a hat's brim, the back of a head, a blob).</summary>
    Misfit,

    /// <summary>The face is turned further than <see cref="FaceShape.MostYaw"/>: too far to the side to recognise.</summary>
    Turned,
}

/// <summary>
/// The not-a-face filter (names on hats, the backs of heads and things that are not faces, found on a person crop).
/// SCRFD answers each face with a score and five landmarks (left eye, right eye, nose, left and right mouth corner, in the frame's pixels)
/// and keeps any score of 0.5 (<c>ScrfdDecoder.ScoreFloor</c>, a recall-first default). A detection is dropped when:
/// <list type="bullet">
/// <item>its score is under <see cref="LeastDetectorScore"/>;</item>
/// <item>the similarity transform that aligns it (<see cref="FaceAlign.ToTemplate"/>, the one the crop is cut with) would scale its box
/// to more than <see cref="MostFill"/> or less than <see cref="LeastFill"/> of the aligned crop: the landmarks are collapsed into a small
/// part of the box (the back of a head), or spread far past it;</item>
/// <item>the five landmarks, carried by that transform, miss ArcFace's template by more than <see cref="MostFitError"/> template pixels on
/// average. A similarity only moves, turns and scales; it cannot flip a face or move one landmark against the others, so a layout no face
/// has (a nose above the eyes, crossed mouth corners, eyes on a line with the mouth) is left with a large error. Any roll fits;</item>
/// <item>its yaw (the nose's offset from the eyes' midline, along the eye line, over the eye distance) is over <see cref="MostYaw"/>.</item>
/// </list>
/// Provisional constants until crops of the server's cameras are measured. Pure.
/// </summary>
public static class FaceShape
{
    /// <summary>
    /// The least detector score a face is taken at. Above the decoder's 0.5: the owner's false faces (hats, the backs of heads) were found
    /// at its bottom, and a face the detector is that unsure of is not one recognition can use.
    /// </summary>
    public const double LeastDetectorScore = 0.6;

    /// <summary>
    /// The most mean distance, in the template's 112 px, between the aligned landmarks and the template's: 9 px, the value an open-source
    /// face pipeline uses with the same template and the same five points to stop "completely distorted or invalid" faces. The template's
    /// eyes are 35 px apart, so 9 px is a quarter of that: a real face turned or tilted stays well under it.
    /// </summary>
    public const double MostFitError = 9.0;

    /// <summary>
    /// The most yaw: the nose's offset from the eyes' midline over the eye distance. A head of usual proportions reads about 0.47 at 45
    /// degrees and 0.8 at 60; past 60 degrees one eye is hidden and the landmarks are guessed, so 0.8.
    /// </summary>
    public const double MostYaw = 0.8;

    /// <summary>
    /// The least size of the box once aligned, as a share of the aligned crop's side: the template is fitted to a face's box, so a face's box
    /// comes out about the crop's size (1). Under 0.5 the landmarks spread far past the box.
    /// </summary>
    public const double LeastFill = 0.5;

    /// <summary>The most size of the box once aligned, as a share of the crop's side: over 2, the landmarks are collapsed into a small part of it.</summary>
    public const double MostFill = 2.0;

    /// <summary>Whether a detection is taken for a face, and why not.</summary>
    public static FaceShapeFault Judge(FaceBox face)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (!(face.Score >= LeastDetectorScore))
        {
            return FaceShapeFault.Unsure;
        }

        IReadOnlyList<FacePoint> points = face.Landmarks;
        if (points.Count != FaceAlign.Template.Count || face.Rect.Width <= 0 || !Spread(points))
        {
            return FaceShapeFault.OutOfProportion;
        }

        // The layout first: a layout no face has fits no scale either, and is told as a misfit.
        Similarity fit = FaceAlign.ToTemplate(points);
        if (FitError(points, fit) > MostFitError)
        {
            return FaceShapeFault.Misfit;
        }

        double fill = fit.Scale * Math.Max(face.Rect.Width, face.Rect.Height) / FaceAlign.Size;
        if (!(fill >= LeastFill && fill <= MostFill))
        {
            return FaceShapeFault.OutOfProportion;
        }

        return Yaw(points) > MostYaw ? FaceShapeFault.Turned : FaceShapeFault.None;
    }

    /// <summary>The mean distance, in the template's pixels, between the landmarks carried by <paramref name="fit"/> and the template's.</summary>
    public static double FitError(IReadOnlyList<FacePoint> landmarks, Similarity fit)
    {
        ArgumentNullException.ThrowIfNull(landmarks);
        double sum = 0;
        for (int i = 0; i < landmarks.Count; i++)
        {
            FacePoint p = landmarks[i], t = FaceAlign.Template[i];
            double x = (fit.A * p.X) - (fit.B * p.Y) + fit.Tx - t.X;
            double y = (fit.B * p.X) + (fit.A * p.Y) + fit.Ty - t.Y;
            sum += Math.Sqrt((x * x) + (y * y));
        }

        return sum / landmarks.Count;
    }

    /// <summary>The nose's offset from the eyes' midline, measured along the eye line, over the eye distance; any roll reads the same.</summary>
    public static double Yaw(IReadOnlyList<FacePoint> landmarks)
    {
        ArgumentNullException.ThrowIfNull(landmarks);
        FacePoint left = landmarks[0], right = landmarks[1], nose = landmarks[2];
        double ex = right.X - left.X, ey = right.Y - left.Y;
        double eye = Math.Sqrt((ex * ex) + (ey * ey));
        if (eye <= 0)
        {
            return double.PositiveInfinity;
        }

        double along = ((nose.X - ((left.X + right.X) / 2.0)) * ex) + ((nose.Y - ((left.Y + right.Y) / 2.0)) * ey);
        return Math.Abs(along) / (eye * eye);
    }

    /// <summary>Whether the landmarks are not all on one point, so a transform can be fitted.</summary>
    private static bool Spread(IReadOnlyList<FacePoint> points) =>
        points.Any(point => Math.Abs(point.X - points[0].X) > 1e-3 || Math.Abs(point.Y - points[0].Y) > 1e-3);
}
