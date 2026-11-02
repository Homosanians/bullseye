using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Media.Host;

/// <summary>
/// The ranges of one camera's footage that its counted events protect, as the control plane sent them: closed ranges
/// [<see cref="StartsMs"/>[i], <see cref="EndsMs"/>[i]] in milliseconds since the Unix epoch, both ends inclusive, and,
/// while an event is in progress, everything from <see cref="OpenFromMs"/> on. The alert ranges are the part of it that alerts
/// protect, in the same form; none when they are null.
/// </summary>
public sealed record EventFootageCamera(
    string CameraId,
    IReadOnlyList<long> StartsMs,
    IReadOnlyList<long> EndsMs,
    long? OpenFromMs,
    IReadOnlyList<long>? AlertStartsMs = null,
    IReadOnlyList<long>? AlertEndsMs = null,
    long? AlertOpenFromMs = null);

/// <summary>
/// The footage of counted events the media core holds, whole, with the digest the control plane gave it. Immutable: a new
/// set replaces the one before (<see cref="MediaCore.EventFootage"/>). <see cref="Events"/> is what the retention planner
/// reads, made once when the set is made: each range as a counted event without rolls, which the control plane has already
/// applied, and an open range as an event still in progress.
/// </summary>
public sealed class EventFootageSet
{
    /// <summary>The most ranges one set may hold: closed ranges, and one for each open one.</summary>
    public const int MaxRanges = CoreRules.MaxEventFootageRanges;

    private readonly byte[] _digest;

    private EventFootageSet(byte[] digest, IReadOnlyList<EventFootageCamera> cameras, IReadOnlyList<RecordedEvent> events)
    {
        _digest = digest;
        Cameras = cameras;
        Events = events;
    }

    /// <summary>No set: nothing is protected by an event, and the digest is empty.</summary>
    public static EventFootageSet None { get; } = new([], [], []);

    /// <summary>The control plane's digest of this set, as it was sent. Empty for <see cref="None"/>.</summary>
    public ReadOnlySpan<byte> Digest => _digest;

    /// <summary>The ranges per camera, as they were sent.</summary>
    public IReadOnlyList<EventFootageCamera> Cameras { get; }

    /// <summary>The ranges as the retention planner reads them.</summary>
    public IReadOnlyList<RecordedEvent> Events { get; }

    /// <summary>
    /// The set of <paramref name="cameras"/>, or null with the reason in <paramref name="problem"/> when it cannot be used:
    /// a camera id that is not one, a camera twice, starts and ends that do not pair, a range that ends before it starts, a
    /// time that is not a time, or more than <see cref="MaxRanges"/> ranges. Ranges need not be sorted or apart, and a camera
    /// that does not run is allowed: its footage still ages out.
    /// </summary>
    public static EventFootageSet? Create(ReadOnlySpan<byte> digest, IReadOnlyList<EventFootageCamera> cameras, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(cameras);
        problem = ProblemOf(cameras);
        if (problem is not null)
        {
            return null;
        }

        var events = new List<RecordedEvent>();
        foreach (EventFootageCamera camera in cameras)
        {
            for (int i = 0; i < camera.StartsMs.Count; i++)
            {
                // Both ends are inclusive, as the planner's range is: the end is taken as it is.
                events.Add(new RecordedEvent(camera.CameraId, At(camera.StartsMs[i]), At(camera.EndsMs[i]), Counted: true, TimeSpan.Zero, TimeSpan.Zero));
            }

            if (camera.OpenFromMs is { } open)
            {
                events.Add(new RecordedEvent(camera.CameraId, At(open), EndUtc: null, Counted: true, TimeSpan.Zero, TimeSpan.Zero));
            }

            // An alert range is event footage too: it is read as a counted event that is an alert.
            for (int i = 0; i < (camera.AlertStartsMs?.Count ?? 0); i++)
            {
                events.Add(new RecordedEvent(camera.CameraId, At(camera.AlertStartsMs![i]), At(camera.AlertEndsMs![i]), Counted: true, TimeSpan.Zero, TimeSpan.Zero) { Alert = true });
            }

            if (camera.AlertOpenFromMs is { } alertOpen)
            {
                events.Add(new RecordedEvent(camera.CameraId, At(alertOpen), EndUtc: null, Counted: true, TimeSpan.Zero, TimeSpan.Zero) { Alert = true });
            }
        }

        return new EventFootageSet(digest.ToArray(), [.. cameras], events);
    }

    private static DateTimeOffset At(long unixMs) => DateTimeOffset.FromUnixTimeMilliseconds(unixMs);

    private static string? ProblemOf(IReadOnlyList<EventFootageCamera> cameras)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        long ranges = 0;
        foreach (EventFootageCamera camera in cameras)
        {
            if (camera is null || camera.StartsMs is null || camera.EndsMs is null)
            {
                return "A camera of the event footage is missing its ranges.";
            }

            if (!SegmentPath.IsValidCameraId(camera.CameraId))
            {
                return "The event footage names a camera id that is not usable as a directory name (lowercase letters, digits, '-' and '_', at most 64).";
            }

            if (!seen.Add(camera.CameraId))
            {
                return "The event footage lists a camera more than once.";
            }

            if (camera.StartsMs.Count != camera.EndsMs.Count)
            {
                return "The event footage of a camera has not as many ends as starts.";
            }

            if ((camera.AlertStartsMs?.Count ?? 0) != (camera.AlertEndsMs?.Count ?? 0))
            {
                return "The alert footage of a camera has not as many ends as starts.";
            }

            ranges += camera.StartsMs.Count + (camera.OpenFromMs is null ? 0 : 1) + (camera.AlertStartsMs?.Count ?? 0) + (camera.AlertOpenFromMs is null ? 0 : 1);
            if (ranges > MaxRanges)
            {
                return $"At most {MaxRanges} event footage ranges may be sent.";
            }

            if ((camera.OpenFromMs is { } open && !IsTime(open)) || (camera.AlertOpenFromMs is { } alertOpen && !IsTime(alertOpen)))
            {
                return "An event footage range has a time that is not a time.";
            }

            if ((RangeProblem(camera.StartsMs, camera.EndsMs) ?? RangeProblem(camera.AlertStartsMs ?? [], camera.AlertEndsMs ?? [])) is { } problem)
            {
                return problem;
            }
        }

        return null;
    }

    private static string? RangeProblem(IReadOnlyList<long> starts, IReadOnlyList<long> ends)
    {
        for (int i = 0; i < starts.Count; i++)
        {
            long start = starts[i];
            long end = ends[i];
            if (!IsTime(start) || !IsTime(end))
            {
                return "An event footage range has a time that is not a time.";
            }

            if (end < start)
            {
                return "An event footage range must not end before it starts.";
            }
        }

        return null;
    }

    private static bool IsTime(long unixMs) => unixMs is >= WireMapping.MinUnixMs and <= WireMapping.MaxUnixMs;
}
