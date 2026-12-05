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

    /// <summary>
    /// How far, in its own box widths, a box centre travels over the next second for the person to count as moving. The distance mixes
    /// the picture's x and y fractions as they are: the main stream's aspect is not known here, so a vertical step weighs a little
    /// differently from a sideways one on a wide picture.
    /// </summary>
    public const double MovingWidthsPerSecond = 0.25;

    /// <summary>How much the box height changes over the next second, as a share of it, for the person to count as moving (walking at or away from the camera).</summary>
    public const double MovingHeightChange = 0.10;

    /// <summary>The gap between two records that ends a stretch, and the time over which a record's movement is read: the detector records about five a second.</summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(1);

    private readonly record struct Record(DateTimeOffset At, float X1, float Y1, float X2, float Y2)
    {
        public float Width => X2 - X1;

        public float CentreX => (X1 + X2) / 2;

        public float CentreY => (Y1 + Y2) / 2;

        public float Height => Y2 - Y1;
    }

    /// <summary>
    /// The longest run of the track's consecutive records, each under a second from the one before, whose box is not cut at an edge
    /// (<see cref="Tier2Moments.Cut"/>), is at least <paramref name="leastHeightPx"/> high in the main frame's pixels, overlaps no
    /// other track's box recorded within <see cref="Tier2Moments.Spacing"/> above <see cref="MaxOverlap"/>, and is moving
    /// (<see cref="Moving"/>). Zero when there is none.
    /// </summary>
    /// <param name="sameCamera">The camera's tracks; the track itself among them (by key) is left out.</param>
    public static TimeSpan LongestStretch(PathTrack track, IReadOnlyList<PathTrack> sameCamera, int mainHeight, int leastHeightPx)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentNullException.ThrowIfNull(sameCamera);
        return LongestStretch(Records(track),
            [.. sameCamera.Where(other => !string.Equals(other.Key, track.Key, StringComparison.Ordinal)).Select(Records)], mainHeight, leastHeightPx);
    }

    /// <summary><see cref="LongestStretch(PathTrack, IReadOnlyList{PathTrack}, int, int)"/> over paths decoded already.</summary>
    private static TimeSpan LongestStretch(Record[] records, IReadOnlyList<Record[]> others, int mainHeight, int leastHeightPx)
    {
        if (records.Length == 0 || mainHeight <= 0)
        {
            return TimeSpan.Zero;
        }

        DateTimeOffset from = records[0].At - Tier2Moments.Spacing, to = records[^1].At + Tier2Moments.Spacing;
        Record[] near = [.. others.SelectMany(other => other).Where(other => other.At > from && other.At < to).OrderBy(other => other.At)];

        TimeSpan longest = TimeSpan.Zero;
        var run = new List<Record>();
        foreach (Record record in records)
        {
            bool whole = !Tier2Moments.Cut((0, record.X1, record.Y1, record.X2, record.Y2))
                && record.Height * mainHeight >= leastHeightPx
                && !Overlapped(record, near);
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

    /// <summary>
    /// Whether a box of <paramref name="near"/> (in time order) recorded within <see cref="Tier2Moments.Spacing"/> of the record overlaps
    /// it above <see cref="MaxOverlap"/>: only those within the spacing are looked at.
    /// </summary>
    private static bool Overlapped(Record record, Record[] near)
    {
        // The first record later than the spacing before this one.
        int low = 0, high = near.Length;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (record.At - near[middle].At >= Tier2Moments.Spacing)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        for (int i = low; i < near.Length && near[i].At - record.At < Tier2Moments.Spacing; i++)
        {
            if (IoU(record, near[i]) > MaxOverlap)
            {
                return true;
            }
        }

        return false;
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

            Record[][] paths = [.. all.Select(Records)];
            Record[][][] near = Neighbours(paths);
            TimeSpan[] least = [.. paths.Select((path, i) => LongestStretch(path, near[i], height, LeastHeightPx))];
            double? median = FaceCoverage.Median([.. least.Where(stretch => stretch > TimeSpan.Zero).Select(stretch => stretch.TotalSeconds)]);
            if (fps is not { } rate || rate <= 0)
            {
                return new ReadinessCamera(group.Key, all.Length, null, null, null, median);
            }

            int comfortable = paths.Select((path, i) => LongestStretch(path, near[i], height, ComfortableHeightPx)).Count(stretch => Ready(stretch, rate));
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
    /// For each decoded path, the camera's other paths whose span comes within <see cref="Tier2Moments.Spacing"/> of its own: the only
    /// ones that can overlap it.
    /// </summary>
    private static Record[][][] Neighbours(Record[][] paths) =>
        [.. paths.Select((own, i) => own.Length == 0
            ? []
            : paths.Where((other, j) => j != i && other.Length > 0
                && other[0].At - own[^1].At < Tier2Moments.Spacing && own[0].At - other[^1].At < Tier2Moments.Spacing).ToArray())];

    private static bool Ready(TimeSpan stretch, double fps) => stretch.TotalSeconds * fps >= LeastFrames;

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static Record[] Records(PathTrack track) =>
        [.. Tier2Moments.Boxes(track.BoxPath).Select(box => new Record(track.Start.AddMilliseconds(box.Ms), box.X1, box.Y1, box.X2, box.Y2))];

    /// <summary>The duration of the run's longest sequence of consecutive moving records (<see cref="Moving"/>); zero without two.</summary>
    private static TimeSpan Walked(List<Record> run)
    {
        TimeSpan longest = TimeSpan.Zero;
        int first = -1;
        for (int i = 0; i < run.Count; i++)
        {
            if (!Moving(run, i))
            {
                first = -1;
                continue;
            }

            first = first < 0 ? i : first;
            longest = Max(longest, run[i].At - run[first].At);
        }

        return longest;
    }

    /// <summary>
    /// Whether the run's record is moving: over the next second of the run (to its first record at least a second later; when less than
    /// a second of the run is left, over the run's last second instead) its box centre travels at least <see cref="MovingWidthsPerSecond"/>
    /// of its width, or its height changes by at least <see cref="MovingHeightChange"/>. The travel mixes x and y fractions of the
    /// picture, whose aspect is not known here. A movement read between two records only, never across the whole run, so walking out
    /// and back counts and standing after a walk does not.
    /// </summary>
    private static bool Moving(List<Record> run, int index)
    {
        int from = index, to = index + 1;
        while (to < run.Count && run[to].At - run[index].At < MaxGap)
        {
            to++;
        }

        if (to == run.Count)
        {
            to = run.Count - 1;
            from = run.FindLastIndex(record => run[^1].At - record.At >= MaxGap) is var last and >= 0 ? last : 0;
        }

        if (from == to)
        {
            return false;
        }

        (Record a, Record b) = (run[from], run[to]);
        double travel = Math.Sqrt(Math.Pow(b.CentreX - a.CentreX, 2) + Math.Pow(b.CentreY - a.CentreY, 2));
        return travel >= MovingWidthsPerSecond * a.Width || Math.Abs(b.Height - a.Height) >= MovingHeightChange * a.Height;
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
