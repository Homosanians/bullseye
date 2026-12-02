using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.Faces;

/// <summary>One face read of a person track, as the normal passes stored it.</summary>
/// <param name="Job">The job it came from: a track's first read is its first pass's.</param>
/// <param name="SizePx">Its height in the main frame's pixels.</param>
/// <param name="Quality">Its quality, 0 to 1 (the AI host's rule score).</param>
/// <param name="Settles">Whether it settles the track, so its second pass is not queued (<see cref="Tier2Tracks.Settles"/>).</param>
public sealed record CoverageRead(string Job, int SizePx, double Quality, bool Settles);

/// <summary>A person track: its camera, its box path as stored (D8) and its face reads in time order.</summary>
public sealed record CoverageTrack(string CameraId, byte[]? BoxPath, IReadOnlyList<CoverageRead> Reads);

/// <summary>A spread of values: its median (null with none), and how many fall in each bucket the edges make, the lowest first.</summary>
public sealed record CoverageSpread(double? Median, IReadOnlyList<int> Buckets);

/// <summary>
/// What the normal passes read of one camera's person tracks. <paramref name="Height"/> spreads each track's largest face read and
/// <paramref name="Quality"/> its best quality, over the tracks with a face; <paramref name="HeadMedian"/> is the median head height
/// estimated at each track's largest box (null when the camera's main stream size is unknown). The rest are counts of tracks.
/// </summary>
/// <param name="Face80">Tracks with a face read at least <see cref="FaceEnrolment.LeastSizePx"/> high.</param>
/// <param name="CutNearest">
/// Tracks whose largest box touched an edge. Before faces read a box cut at the bottom (2026-12), their nearest moment was never a
/// second-pass candidate; the count is kept as it was, so tracks of before and after compare.
/// </param>
/// <param name="SecondSkipped">Tracks whose second pass was skipped because the first pass matched.</param>
/// <param name="LostNotRead">Tracks whose estimated head was at least the floor while no read reached it: big enough, not read.</param>
public sealed record CoverageCamera(
    string CameraId,
    int Tracks,
    int WithFace,
    CoverageSpread Height,
    CoverageSpread Quality,
    int Face80,
    int CutNearest,
    int SecondSkipped,
    double? HeadMedian,
    int LostNotRead);

/// <summary>
/// Where good faces are lost: a read-only count over stored person tracks, per camera, of what the normal passes read
/// against what the picture held. Numbers only: no face, name or picture. Pure.
/// </summary>
public static class FaceCoverage
{
    /// <summary>
    /// A standing adult's head is about a seventh of their height: the head estimated at a track's largest box. For a box cut at the
    /// picture's edge (a person nearest, cut at the bottom) that box is shorter than the person, so the estimate is a lower bound.
    /// </summary>
    public const double HeadRatio = 1.0 / 7;

    /// <summary>The edges of the height buckets, in pixels: the enrolment floor in the middle.</summary>
    public static IReadOnlyList<int> HeightEdges { get; } = [40, FaceEnrolment.LeastSizePx, 120];

    /// <summary>The edges of the quality buckets: the least quality of a sample first.</summary>
    public static IReadOnlyList<double> QualityEdges { get; } = [FaceEnrolment.LeastQuality, 0.55];

    /// <summary>
    /// The head height in the main frame's pixels at the path's largest box (by area, as <see cref="Tier2Moments"/> ranks boxes):
    /// <see cref="HeadRatio"/> of its height, rounded. Null without a path or without the main stream's height.
    /// </summary>
    public static int? EstimatedHead(byte[]? boxPath, int? mainHeight)
    {
        if (mainHeight is not { } height || height <= 0 || Largest(boxPath) is not { } box)
        {
            return null;
        }

        return (int)Math.Round((box.Y2 - box.Y1) * height * HeadRatio, MidpointRounding.AwayFromZero);
    }

    /// <summary>Whether the path's largest box is cut at an edge (<see cref="Tier2Moments.Cut"/>), the bottom one too: where the person was nearest.</summary>
    public static bool NearestCut(byte[]? boxPath) => Largest(boxPath) is { } box && Tier2Moments.Cut(box);

    /// <summary>
    /// Whether the track's second pass was skipped because its first pass settled it: every read comes from one job, the first, and one
    /// of them settles. The jobs themselves are gone once done, so this is rebuilt from the reads; a second pass that ran and found no face
    /// is counted as skipped too.
    /// </summary>
    public static bool SecondSkipped(IReadOnlyList<CoverageRead> reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Count > 0 && reads.All(read => read.Job == reads[0].Job) && reads.Any(read => read.Settles);
    }

    /// <summary>The counts of each camera's tracks, cameras in id order.</summary>
    /// <param name="mainHeight">A camera's main stream height in pixels, by id; null when unknown.</param>
    public static IReadOnlyList<CoverageCamera> Of(IEnumerable<CoverageTrack> tracks, Func<string, int?> mainHeight)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(mainHeight);
        return [.. tracks.GroupBy(track => track.CameraId, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
        {
            int? height = mainHeight(group.Key);
            CoverageTrack[] all = [.. group];
            CoverageTrack[] read = [.. all.Where(track => track.Reads.Count > 0)];
            double[] best = [.. read.Select(track => (double)track.Reads.Max(each => each.SizePx))];
            double[] quality = [.. read.Select(track => track.Reads.Max(each => each.Quality))];
            int?[] heads = [.. all.Select(track => EstimatedHead(track.BoxPath, height))];
            return new CoverageCamera(
                group.Key,
                all.Length,
                read.Length,
                new CoverageSpread(Median(best), Buckets(best, [.. HeightEdges.Select(edge => (double)edge)])),
                new CoverageSpread(Median(quality), Buckets(quality, QualityEdges)),
                best.Count(size => size >= FaceEnrolment.LeastSizePx),
                all.Count(track => NearestCut(track.BoxPath)),
                all.Count(track => SecondSkipped(track.Reads)),
                Median([.. heads.OfType<int>().Select(head => (double)head)]),
                all.Zip(heads).Count(each => each.Second >= FaceEnrolment.LeastSizePx
                    && (each.First.Reads.Count == 0 || each.First.Reads.Max(read => read.SizePx) < FaceEnrolment.LeastSizePx)));
        })];
    }

    /// <summary>The median of the values; null for none.</summary>
    internal static double? Median(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return null;
        }

        double[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>How many values fall below the first edge, between each two, and at or above the last.</summary>
    private static int[] Buckets(IReadOnlyList<double> values, IReadOnlyList<double> edges)
    {
        int[] buckets = new int[edges.Count + 1];
        foreach (double value in values)
        {
            buckets[edges.Count(edge => value >= edge)]++;
        }

        return buckets;
    }

    private static (int Ms, float X1, float Y1, float X2, float Y2)? Largest(byte[]? boxPath)
    {
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(boxPath);
        return boxes.Count == 0 ? null : boxes.MaxBy(box => Math.Max(0f, box.X2 - box.X1) * Math.Max(0f, box.Y2 - box.Y1));
    }
}
