namespace Bullseye.Control.Domain.Faces;

/// <summary>One face of a sighting as enrolment sees it: its height on the main stream's picture, the AI host's <c>small</c> mark and its quality.</summary>
public sealed record EnrolCandidate(string Id, int SizePx, bool Small, double Quality);

/// <summary>Why no face of a sighting may become a sample.</summary>
public enum EnrolBlock
{
    /// <summary>No face of the sighting is kept with its picture and vector.</summary>
    NoFace,

    /// <summary>Its faces are all shorter than the least height of a sample.</summary>
    TooSmall,

    /// <summary>A face is high enough, but the AI host marked it small.</summary>
    MarkedSmall,

    /// <summary>A face is high enough and not marked small, but none is sharp and frontal enough.</summary>
    LowQuality,
}

/// <summary>
/// Whether a sighting's face may become a sample and, when none may, why: <paramref name="Block"/> null means it may. <paramref name="SizePx"/>
/// is the height of the face the reason speaks of (null for <see cref="EnrolBlock.NoFace"/>); <paramref name="NeededPx"/> the least height a
/// sample needs on its camera.
/// </summary>
public sealed record EnrolVerdict(EnrolBlock? Block, int? SizePx, int NeededPx)
{
    /// <summary>Whether a face of the sighting may be a sample.</summary>
    public bool Eligible => Block is null;
}

/// <summary>
/// Which face of a sighting may become a person's sample (1h Task 7). Only a face at least <see cref="LeastSizePx"/> high and at least the
/// camera's <see cref="Settings.SettingPaths.FaceMinSize"/>, not marked small, whose quality is at least <see cref="LeastQuality"/>; of
/// those, the best by quality. A face under the floor never names, suggests or adds certainty, and never becomes a sample either. Pure.
/// </summary>
public static class FaceEnrolment
{
    /// <summary>The owner's floor: no face shorter than this many pixels is enrolled, whatever <see cref="Settings.SettingPaths.FaceMinSize"/> says.</summary>
    public const int LeastSizePx = 80;

    /// <summary>
    /// The least quality of a sample (the AI host's rule score: size, sharpness, pose and the detector's score multiplied, 0 to 1). A sharp
    /// frontal face of 80 px scores about 0.55; a blurred or turned one falls under it. A starting value, kept as a named constant (not a
    /// setting) until enrolments on the server's cameras are measured.
    /// </summary>
    public const double LeastQuality = 0.3;

    /// <summary>The least height of a sample on a camera with <paramref name="minSize"/> as its <see cref="Settings.SettingPaths.FaceMinSize"/>.</summary>
    public static int LeastSize(int minSize) => Math.Max(LeastSizePx, minSize);

    /// <summary>Whether this face may be a sample.</summary>
    public static bool Eligible(EnrolCandidate face, int minSize)
    {
        ArgumentNullException.ThrowIfNull(face);
        return !face.Small && face.SizePx >= LeastSize(minSize) && face.Quality >= LeastQuality;
    }

    /// <summary>The best face that may be a sample, by quality; null when none may.</summary>
    public static EnrolCandidate? Best(IEnumerable<EnrolCandidate> faces, int minSize)
    {
        ArgumentNullException.ThrowIfNull(faces);
        return faces.Where(face => Eligible(face, minSize)).OrderByDescending(face => face.Quality).ThenBy(face => face.Id, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>
    /// Whether any of these faces may be a sample (exactly when <see cref="Best"/> finds one) and, when none may, the reason nearest to
    /// passing: a face high enough and not marked small is only short of quality; a face high enough is only marked small; else the
    /// highest face is too small.
    /// </summary>
    public static EnrolVerdict Verdict(IEnumerable<EnrolCandidate> faces, int minSize)
    {
        ArgumentNullException.ThrowIfNull(faces);
        EnrolCandidate[] all = [.. faces];
        int least = LeastSize(minSize);
        if (Best(all, minSize) is { } best)
        {
            return new EnrolVerdict(null, best.SizePx, least);
        }

        if (all.Length == 0)
        {
            return new EnrolVerdict(EnrolBlock.NoFace, null, least);
        }

        EnrolCandidate[] high = [.. all.Where(face => face.SizePx >= least).OrderByDescending(face => face.SizePx)];
        if (high.FirstOrDefault(face => !face.Small) is { } unsharp)
        {
            return new EnrolVerdict(EnrolBlock.LowQuality, unsharp.SizePx, least);
        }

        return high.Length > 0
            ? new EnrolVerdict(EnrolBlock.MarkedSmall, high[0].SizePx, least)
            : new EnrolVerdict(EnrolBlock.TooSmall, all.Max(face => face.SizePx), least);
    }
}
