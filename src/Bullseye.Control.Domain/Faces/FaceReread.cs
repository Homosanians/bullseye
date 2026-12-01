namespace Bullseye.Control.Domain.Faces;

/// <summary>The best face the dense re-read found in one frame.</summary>
public sealed record RereadFrame(DateTimeOffset At, int SizePx, double Quality, bool Cut, bool Native);

/// <summary>A sampled track: its span, and the largest face and best quality the normal passes read (0 for none).</summary>
public sealed record RereadTrack(string ObjectId, string CameraId, DateTimeOffset Start, DateTimeOffset End, int NormalSizePx, double NormalQuality);

/// <summary>What the dense re-read found on one camera, next to what the normal passes read of the same tracks.</summary>
public sealed record RereadCamera(
    string CameraId,
    int Tracks,
    int Settled,
    double? BestHeightMedian,
    double? BestQualityMedian,
    int Best80,
    double? NormalHeightMedian,
    int Normal80,
    int Gained,
    double? WhereMedian,
    int BestCut,
    int Native);

/// <summary>The dense re-read of a sample of person tracks.</summary>
public static class FaceReread
{
    public static readonly TimeSpan Step = TimeSpan.FromMilliseconds(500);

    public const int MostMoments = 120;

    public const int MomentsPerJob = 10;

    public static IReadOnlyList<T> Spread<T>(IReadOnlyList<T> newestFirst, Func<T, string> camera, int count) => throw new NotImplementedException();

    public static IReadOnlyList<DateTimeOffset> Moments(DateTimeOffset start, DateTimeOffset end) => throw new NotImplementedException();

    public static IReadOnlyList<IReadOnlyList<DateTimeOffset>> Jobs(IReadOnlyList<DateTimeOffset> moments) => throw new NotImplementedException();

    public static IReadOnlyList<RereadCamera> Of(IEnumerable<(RereadTrack Track, IReadOnlyList<RereadFrame> Frames, bool Settled)> tracks) =>
        throw new NotImplementedException();
}
