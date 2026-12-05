using Bullseye.Control.Domain.Tier2;

namespace Bullseye.Control.Domain.Faces;

/// <summary>A person track as the measurement reads it: its key, its camera, its start and its box path as stored.</summary>
public sealed record PathTrack(string Key, string CameraId, DateTimeOffset Start, byte[]? BoxPath);

/// <summary>
/// How many of one camera's person tracks a gait model could read. <paramref name="Ready64"/> and <paramref name="Ready128"/> count the
/// tracks with <see cref="GaitReadiness.LeastFrames"/> frames of walking at least 64 and 128 px high; they and
/// <paramref name="FramesPerSecond"/> are null when the main stream's height or frame rate is unknown. <paramref name="StretchMedianSeconds"/>
/// is the median of each track's longest stretch at 64 px, over the tracks with one; null when none has one or the height is unknown.
/// </summary>
public sealed record ReadinessCamera(string CameraId, int Tracks, double? FramesPerSecond, int? Ready64, int? Ready128, double? StretchMedianSeconds);

/// <summary>
/// Whether person tracks hold enough walking for a gait model, and which tracks were in one picture together (the pairs that are
/// surely two persons). Reads box paths only: no picture. Pure.
/// </summary>
public static class GaitReadiness
{
    /// <summary>The least frames of walking a gait model reads.</summary>
    public const int LeastFrames = 25;

    /// <summary>The least box height in the main frame's pixels a gait model reads, and the height it reads comfortably.</summary>
    public const int LeastHeightPx = 64, ComfortableHeightPx = 128;

    /// <summary>The most IoU with another person's box before the stretch holds part of someone else: the body crop's own gate.</summary>
    public const double MaxOverlap = 0.3;

    /// <summary>The gap between two records that ends a stretch: the detector records about five a second.</summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(1);

    private readonly record struct Record(DateTimeOffset At, float X1, float Y1, float X2, float Y2)
    {
        public float Width => X2 - X1;

        public float CentreX => (X1 + X2) / 2;

        public float CentreY => (Y1 + Y2) / 2;
    }

    /// <summary>
    /// The longest run of the track's consecutive records, each under a second from the one before, whose box is not cut at an edge
    /// (<see cref="Tier2Moments.Cut"/>), is at least <paramref name="leastHeightPx"/> high in the main frame's pixels, and overlaps no
    /// other track's box recorded within <see cref="Tier2Moments.Spacing"/> above <see cref="MaxOverlap"/>; a run counts only when its
    /// box centre moves at least its median box width from its first record to its last. Zero when there is none.
    /// </summary>
    /// <param name="sameCamera">The camera's tracks; the track itself among them (by key) is left out.</param>
    public static TimeSpan LongestStretch(PathTrack track, IReadOnlyList<PathTrack> sameCamera, int mainHeight, int leastHeightPx)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(sameCamera);
        Record[] records = Records(track);
        if (records.Length == 0 || mainHeight <= 0)
        {
            return TimeSpan.Zero;
        }

        DateTimeOffset from = records[0].At - Tier2Moments.Spacing, to = records[^1].At + Tier2Moments.Spacing;
        Record[] others = [.. sameCamera.Where(other => !string.Equals(other.Key, track.Key, StringComparison.Ordinal))
            .SelectMany(Records).Where(other => other.At > from && other.At < to)];

        TimeSpan longest = TimeSpan.Zero;
        var run = new List<Record>();
        foreach (Record record in records)
        {
            bool whole = !Tier2Moments.Cut((0, record.X1, record.Y1, record.X2, record.Y2))
                && (record.Y2 - record.Y1) * mainHeight >= leastHeightPx
                && !others.Any(other => (other.At - record.At).Duration() < Tier2Moments.Spacing && IoU(record, other) > MaxOverlap);
            if (!whole || (run.Count > 0 && record.At - run[^1].At >= MaxGap))
            {
                longest = Max(longest, Walked(run));
                run.Clear();
            }

            if (whole)
            {
                run.Add(record);
            }
        }

        return Max(longest, Walked(run));
    }

    /// <summary>Each camera's readiness, cameras in id order.</summary>
    /// <param name="main">A camera's main stream height in pixels and frame rate, by id; null when unknown.</param>
    public static IReadOnlyList<ReadinessCamera> Of(IReadOnlyList<PathTrack> tracks, Func<string, (int Height, double? Fps)?> main)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(main);
        return [.. tracks.GroupBy(track => track.CameraId, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
        {
            PathTrack[] all = [.. group];
            if (main(group.Key) is not (> 0 and var height, var fps))
            {
                return new ReadinessCamera(group.Key, all.Length, null, null, null, null);
            }

            PathTrack[][] near = Neighbours(all);
            TimeSpan[] least = [.. all.Select((track, i) => LongestStretch(track, near[i], height, LeastHeightPx))];
            double? median = FaceCoverage.Median([.. least.Where(stretch => stretch > TimeSpan.Zero).Select(stretch => stretch.TotalSeconds)]);
            if (fps is not { } rate || rate <= 0)
            {
                return new ReadinessCamera(group.Key, all.Length, null, null, null, median);
            }

            int comfortable = all.Select((track, i) => LongestStretch(track, near[i], height, ComfortableHeightPx)).Count(stretch => Ready(stretch, rate));
            return new ReadinessCamera(group.Key, all.Length, rate, least.Count(stretch => Ready(stretch, rate)), comfortable, median);
        })];
    }

    /// <summary>
    /// The keys of each two tracks of one camera with a record of one within <see cref="Tier2Moments.Spacing"/> of a record of the
    /// other: in one picture together, so two persons. Each pair once, its keys in ordinal order; pairs in ordinal order.
    /// </summary>
    public static IReadOnlyList<(string A, string B)> OnePicture(IReadOnlyList<PathTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        var pairs = new List<(string A, string B)>();
        foreach (IGrouping<string, PathTrack> camera in tracks.GroupBy(track => track.CameraId, StringComparer.Ordinal))
        {
            (string Key, DateTimeOffset[] Times)[] seen = [.. camera
                .Select(track => (track.Key, Times: Records(track).Select(record => record.At).Order().ToArray()))
                .Where(track => track.Times.Length > 0)
                .OrderBy(track => track.Times[0])];
            for (int i = 0; i < seen.Length; i++)
            {
                for (int j = i + 1; j < seen.Length && seen[j].Times[0] - seen[i].Times[^1] < Tier2Moments.Spacing; j++)
                {
                    if (Together(seen[i].Times, seen[j].Times))
                    {
                        pairs.Add(string.CompareOrdinal(seen[i].Key, seen[j].Key) < 0 ? (seen[i].Key, seen[j].Key) : (seen[j].Key, seen[i].Key));
                    }
                }
            }
        }

        return [.. pairs.Distinct().OrderBy(pair => pair.A, StringComparer.Ordinal).ThenBy(pair => pair.B, StringComparer.Ordinal)];
    }

    /// <summary>
    /// For each track, the tracks whose records span comes within <see cref="Tier2Moments.Spacing"/> of its own: the only ones that can
    /// overlap it, so a camera's paths are not all read again for each of its tracks.
    /// </summary>
    private static PathTrack[][] Neighbours(PathTrack[] tracks)
    {
        (DateTimeOffset From, DateTimeOffset To)?[] spans = [.. tracks.Select(track => Records(track) is { Length: > 0 } records
            ? (records.Min(record => record.At), records.Max(record => record.At))
            : ((DateTimeOffset, DateTimeOffset)?)null)];
        return [.. spans.Select(span => span is not { } own
            ? Array.Empty<PathTrack>()
            : [.. tracks.Where((_, j) => spans[j] is { } other && other.From - own.To < Tier2Moments.Spacing && own.From - other.To < Tier2Moments.Spacing)])];
    }

    private static bool Ready(TimeSpan stretch, double fps) => stretch.TotalSeconds * fps >= LeastFrames;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static Record[] Records(PathTrack track) =>
        [.. Tier2Moments.Boxes(track.BoxPath).Select(box => new Record(track.Start.AddMilliseconds(box.Ms), box.X1, box.Y1, box.X2, box.Y2))];

    /// <summary>The run's duration when its box centre moves at least its median width from its first record to its last; else zero.</summary>
    private static TimeSpan Walked(List<Record> run)
    {
        if (run.Count < 2)
        {
            return TimeSpan.Zero;
        }

        double moved = Math.Sqrt(Math.Pow(run[^1].CentreX - run[0].CentreX, 2) + Math.Pow(run[^1].CentreY - run[0].CentreY, 2));
        double width = FaceCoverage.Median([.. run.Select(record => (double)record.Width)])!.Value;
        return moved >= width ? run[^1].At - run[0].At : TimeSpan.Zero;
    }

    /// <summary>Whether two sorted lists of times hold a time of each within <see cref="Tier2Moments.Spacing"/> of the other.</summary>
    private static bool Together(DateTimeOffset[] a, DateTimeOffset[] b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if ((a[i] - b[j]).Duration() < Tier2Moments.Spacing)
            {
                return true;
            }

            if (a[i] < b[j])
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return false;
    }

    /// <summary>The intersection over union of two boxes, as the body crop's overlap gate counts it; 0 without overlap or area.</summary>
    private static double IoU(Record a, Record b)
    {
        double width = Math.Max(0, Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1));
        double height = Math.Max(0, Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1));
        double intersection = width * height;
        double union = (Math.Max(0, a.X2 - a.X1) * Math.Max(0, a.Y2 - a.Y1)) + (Math.Max(0, b.X2 - b.X1) * Math.Max(0, b.Y2 - b.Y1)) - intersection;
        return union <= 0 ? 0 : intersection / union;
    }
}
