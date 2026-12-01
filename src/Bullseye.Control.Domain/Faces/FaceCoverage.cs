namespace Bullseye.Control.Domain.Faces;

/// <summary>One face read of a person track, as the normal passes stored it.</summary>
/// <param name="Job">The job it came from.</param>
/// <param name="SizePx">Its height in the main frame's pixels.</param>
/// <param name="Settles">Whether it is good enough that the second pass is not queued.</param>
public sealed record CoverageRead(string Job, int SizePx, double Quality, bool Settles);

/// <summary>A person track and its face reads, in time order.</summary>
public sealed record CoverageTrack(string CameraId, byte[]? BoxPath, IReadOnlyList<CoverageRead> Reads);

/// <summary>A spread of values: its median, and how many fall in each bucket between the edges.</summary>
public sealed record CoverageSpread(double? Median, IReadOnlyList<int> Buckets);

/// <summary>What the normal passes read of one camera's person tracks.</summary>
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

/// <summary>Where good faces are lost: the read-only analysis over stored person tracks.</summary>
public static class FaceCoverage
{
    public const double HeadRatio = 1.0 / 7;

    public static IReadOnlyList<int> HeightEdges { get; } = [40, FaceEnrolment.LeastSizePx, 120];

    public static IReadOnlyList<double> QualityEdges { get; } = [FaceEnrolment.LeastQuality, 0.55];

    public static int? EstimatedHead(byte[]? boxPath, int? mainHeight) => throw new NotImplementedException();

    public static bool NearestCut(byte[]? boxPath) => throw new NotImplementedException();

    public static bool SecondSkipped(IReadOnlyList<CoverageRead> reads) => throw new NotImplementedException();

    public static IReadOnlyList<CoverageCamera> Of(IEnumerable<CoverageTrack> tracks, Func<string, int?> mainHeight) => throw new NotImplementedException();
}
