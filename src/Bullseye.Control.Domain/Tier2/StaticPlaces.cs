namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// A place on a camera's main picture where a module's reads keep landing in many tracks (plates: the camera's clock or a sign read as a
/// plate), in fractions of the picture: x, y, width and height. <paramref name="FirstSeen"/> is its earliest sighting,
/// <paramref name="LastSeen"/> its latest sighting, hit or fitted read; <paramref name="Learned"/> when it was learned, null while it is a
/// candidate or once a fitted read blocked it (<see cref="Blocked"/>).
/// </summary>
public sealed record StaticPlace(string Id, string Module, string CameraId, double X, double Y, double Width, double Height,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? Learned)
{
    /// <summary>When a read that fitted a format last landed on it: a real plate is seen there, so it is never learned again; null for none.</summary>
    public DateTimeOffset? Blocked { get; init; }

    /// <summary>How many tracks were sighted on it with a read that fitted no format.</summary>
    public int Tracks { get; init; }
}

/// <summary>What one read of a job teaches the static places (<see cref="StaticPlaces.Of"/>).</summary>
public enum StaticLesson
{
    /// <summary>Nothing: a read of the sub stream, or one without a box.</summary>
    None,

    /// <summary>A read that fitted no format, on the main stream: one sighting of its place.</summary>
    Sight,

    /// <summary>A read that fitted a format, on the main stream: its place is a real plate's and is never learned.</summary>
    Block,
}

/// <summary>
/// The rules of a module's static places (plates precision, stage 1; a module declares <c>tier2.staticPlaces</c>). The control host learns
/// a place from each job's chosen box (its <c>crop_window</c>) when the read fits no format, sends the learned places of the camera with
/// each job, and the module's family drops a finding on one before choosing among the rest. Pure.
/// <list type="bullet">
/// <item>Two boxes are one place at an intersection over union of <see cref="SameIoU"/> or more.</item>
/// <item>A place is learned once <see cref="MinTracks"/> different tracks were sighted on it over at least <see cref="MinSpan"/>, with the vehicles at <see cref="MinPositions"/> positions apart (<see cref="Varied"/>).</item>
/// <item>A read that fits a format on or near a place (<see cref="BlockIoU"/>) blocks it for good: the owner's car parked in one spot shows its plate at one box in many
/// tracks, and a dirty plate reads unfitted now and then. A learned place a fitted read lands on is un-learned.</item>
/// <item>Only main-stream reads teach: a sub-stream picture may have another aspect, so its fractions are of another picture.</item>
/// <item>A candidate not sighted for <see cref="CandidateAge"/> is dropped; a learned place, or a blocked one with sightings, not seen for <see cref="LearnedAge"/>
/// is forgotten. Nothing else is ever deleted: reads and crops stay as they are.</item>
/// </list>
/// </summary>
public static class StaticPlaces
{
    /// <summary>The least intersection over union of two boxes for them to be one place (the AI host's drop uses the same, IgnoredIoU).</summary>
    public const double SameIoU = 0.8;

    /// <summary>
    /// The least intersection over union of a read that fitted a format with a place for it to block the place. Looser than
    /// <see cref="SameIoU"/>: a learned place has the AI host set aside every box on it, so the fitted reads of a car parked there only come
    /// back when they overlap it less; and a plate a little apart from where its dirty reads gathered is the same plate.
    /// </summary>
    public const double BlockIoU = 0.5;

    /// <summary>The least number of different tracks sighted on a place for it to be learned.</summary>
    public const int MinTracks = 5;

    /// <summary>The least time between a place's first and last sighting for it to be learned: a parked car's one stay is not enough.</summary>
    public static readonly TimeSpan MinSpan = TimeSpan.FromHours(2);

    /// <summary>A candidate (neither learned nor blocked) not sighted for this long is dropped.</summary>
    public static readonly TimeSpan CandidateAge = TimeSpan.FromDays(2);

    /// <summary>A learned or blocked place not seen for this long is forgotten.</summary>
    public static readonly TimeSpan LearnedAge = TimeSpan.FromDays(30);

    /// <summary>The intersection over union of two boxes (x, y, width, height), 0 to 1.</summary>
    public static double IoU((double X, double Y, double W, double H) a, (double X, double Y, double W, double H) b)
    {
        double w = Math.Max(0, Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X));
        double h = Math.Max(0, Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y));
        double both = w * h;
        double union = (a.W * a.H) + (b.W * b.H) - both;
        return union <= 0 ? 0 : both / union;
    }

    /// <summary>The place <paramref name="box"/> is on: of those at <see cref="SameIoU"/> or more, the one it overlaps most; null for none.</summary>
    public static StaticPlace? Match(IReadOnlyList<StaticPlace> places, (double X, double Y, double W, double H) box)
    {
        ArgumentNullException.ThrowIfNull(places);
        StaticPlace? best = null;
        double most = 0;
        foreach (StaticPlace place in places)
        {
            double iou = IoU((place.X, place.Y, place.Width, place.Height), box);
            if (iou >= SameIoU && iou > most)
            {
                best = place;
                most = iou;
            }
        }

        return best;
    }

    /// <summary>Whether <paramref name="tracks"/> tracks sighted between <paramref name="first"/> and <paramref name="last"/> learn a place.</summary>
    public static bool IsLearned(int tracks, DateTimeOffset first, DateTimeOffset last) => tracks >= MinTracks && last - first >= MinSpan;

    /// <summary>Whether a place is learned: <see cref="IsLearned"/>, and no fitted read ever landed on it.</summary>
    public static bool Learns(int tracks, DateTimeOffset first, DateTimeOffset last, bool blocked) => !blocked && IsLearned(tracks, first, last);

    /// <summary>
    /// What a read teaches: <see cref="StaticLesson.Sight"/> when it fitted no format, <see cref="StaticLesson.Block"/> when it fitted one,
    /// and <see cref="StaticLesson.None"/> when it was read from the sub stream (<paramref name="streamRead"/> "sub"; empty is the main
    /// stream, as from an AI host before streams were named) or its <paramref name="window"/> is no box.
    /// </summary>
    public static StaticLesson Of(bool fitted, string? streamRead, IReadOnlyList<float> window)
    {
        ArgumentNullException.ThrowIfNull(window);
        return streamRead == Tier2ReadWindows.Sub || Box(window) is null ? StaticLesson.None : fitted ? StaticLesson.Block : StaticLesson.Sight;
    }

    /// <summary>A crop window (x, y, width and height in fractions of the frame) as a box; null when it is not four finite values of some size.</summary>
    public static (double X, double Y, double W, double H)? Box(IReadOnlyList<float> window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.Count != 4 || window.Any(value => !float.IsFinite(value)) || !(window[2] > 0) || !(window[3] > 0))
        {
            return null;
        }

        return (window[0], window[1], window[2], window[3]);
    }

    /// <summary>
    /// The least number of vehicle positions, apart from each other (<see cref="DifferentPosition"/>), a place's sightings must come from
    /// for it to be learned: on-screen text stays put while the vehicles under it move, whereas a car parked in one spot, however many
    /// tracks its stay splits into, is one position.
    /// </summary>
    public const int MinPositions = 3;

    /// <summary>Two vehicle boxes are different positions below this intersection over union.</summary>
    public const double DifferentPosition = 0.5;

    /// <summary>
    /// Whether the vehicles' boxes at their sightings (x1, y1, x2, y2) hold <see cref="MinPositions"/> positions apart from each other,
    /// each below <see cref="DifferentPosition"/> with every other. Taken greedily in order, so it may miss a set but never finds one that
    /// is not there: a place may be learned later, never wrongly.
    /// </summary>
    public static bool Varied(IReadOnlyList<(double X1, double Y1, double X2, double Y2)> vehicles)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        var apart = new List<(double X, double Y, double W, double H)>(MinPositions);
        foreach ((double x1, double y1, double x2, double y2) in vehicles)
        {
            (double X, double Y, double W, double H) box = (x1, y1, x2 - x1, y2 - y1);
            if (box.W > 0 && box.H > 0 && apart.TrueForAll(other => IoU(other, box) < DifferentPosition))
            {
                apart.Add(box);
                if (apart.Count >= MinPositions)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A track's box (x1, y1, x2, y2 in fractions of the picture) at <paramref name="at"/>: its record nearest in time, the path's
    /// milliseconds counted from <paramref name="start"/>. Null without a path.
    /// </summary>
    public static (double X1, double Y1, double X2, double Y2)? ObjectBoxAt(byte[]? boxPath, DateTimeOffset start, DateTimeOffset at)
    {
        IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes = Tier2Moments.Boxes(boxPath);
        if (boxes.Count == 0)
        {
            return null;
        }

        double ms = (at - start).TotalMilliseconds;
        (int _, float x1, float y1, float x2, float y2) = boxes.MinBy(box => Math.Abs(box.Ms - ms));
        return (x1, y1, x2, y2);
    }

    /// <summary>
    /// Whether a place is forgotten at <paramref name="now"/>: a candidate after <see cref="CandidateAge"/>, a learned one after
    /// <see cref="LearnedAge"/>, and a blocked one after <see cref="LearnedAge"/> when unfitted reads were sighted on it (a parked car's
    /// dirty plate), else after <see cref="CandidateAge"/> (a passing car's fitted read that blocked nothing), so those stay few.
    /// </summary>
    public static bool IsStale(StaticPlace place, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(place);
        TimeSpan age = place.Learned is not null || (place.Blocked is not null && place.Tracks > 0) ? LearnedAge : CandidateAge;
        return now - place.LastSeen > age;
    }
}
