namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// A camera's stored sub-to-main offset (the control database's <c>camera_stream_offsets</c>): main = sub + offset.
/// </summary>
/// <param name="Drift">How far it moved from the measurement before; null for the first.</param>
public sealed record StreamOffsetRecord(string CameraId, TimeSpan Offset, DateTimeOffset Measured, TimeSpan? Drift);

/// <summary>
/// The window and the offset a module's tier-2 job is sent with, and how far each best moment is widened either way (the job's
/// <c>widen_ms</c>; zero once the camera is measured).
/// </summary>
public readonly record struct Tier2Window(DateTimeOffset From, DateTimeOffset To, TimeSpan Offset, TimeSpan Widen);

/// <summary>One recorded read of a job: the stream (<c>sub</c> or <c>main</c>) and its extent.</summary>
public readonly record struct RecordedExtent(string Stream, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// When the sub-to-main offset is measured, how a new measurement is kept, and how jobs use it. The
/// measurement is a core job (class <c>offset</c>, module <see cref="Modules.ModuleTableRules.Core"/>) after every class but re-index: once per
/// camera after adoption, then every <see cref="Refresh"/>; an attempt that measured nothing backs off (<see cref="RetryAfter"/>). Each is
/// measured over the newest of the camera's tracks that moved (<see cref="Around"/>): the control host's <c>StreamOffsetSweep</c> queues it. A
/// camera not yet measured has its jobs' windows and best moments widened by <see cref="Unmeasured"/> either way. A measurement that
/// moved more than <see cref="DriftThreshold"/> since the one before warns in the log (no page shows it yet).
/// </summary>
public static class StreamOffsets
{
    /// <summary>A measured offset is measured again after this long.</summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromHours(24);

    /// <summary>The first wait after an attempt that measured nothing; it doubles with each such attempt in a row, up to <see cref="Refresh"/>.</summary>
    public static readonly TimeSpan FirstRetry = TimeSpan.FromHours(1);

    /// <summary>The least move between two measurements that warns (encoders whose lag wanders, or a camera reconfigured).</summary>
    public static readonly TimeSpan DriftWarning = TimeSpan.FromMilliseconds(200);

    /// <summary>How far an unmeasured camera's job windows and moments are widened either way: cameras measured 100-500 ms.</summary>
    public static readonly TimeSpan Unmeasured = TimeSpan.FromMilliseconds(500);

    /// <summary>How far the AI host searches either way, so how much wider than the window it reads the main stream (Ai's <c>StreamOffset.MaxLag</c>).</summary>
    public static readonly TimeSpan MaxLag = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How far a read grant reaches past its range either way: a job's window is moved by the camera's offset (at most what the AI host
    /// searches, <see cref="MaxLag"/>) and, while it is unmeasured, widened by <see cref="Unmeasured"/>. Re-index and the analysis replay pad by it.
    /// </summary>
    public static readonly TimeSpan GrantPadding = MaxLag + Unmeasured;

    /// <summary>The longest window the AI host measures over (Ai's <c>StreamOffset.MaxWindow</c>): it refuses a longer job as invalid.</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromSeconds(30);

    /// <summary>How long a window <see cref="Around"/> gives at most: a moving track's first seconds, well inside <see cref="MaxWindow"/>.</summary>
    public static readonly TimeSpan Span = TimeSpan.FromSeconds(20);

    /// <summary>How far before the track's start and after its end the window reaches: the change of its coming and going is in it.</summary>
    public static readonly TimeSpan Lead = TimeSpan.FromSeconds(1);

    /// <summary>How far, as a share of the picture, a track's box must move or grow for its window to be measured on: a parked car changes nothing.</summary>
    public const double LeastMove = 0.05;

    /// <summary>
    /// The window an offset job measures on, from one of the camera's ended tracks: from <see cref="Lead"/> before its start to
    /// <see cref="Lead"/> after its end, at most <see cref="Span"/>. Null when the track's box never moved or grew by
    /// <see cref="LeastMove"/> (or it has no path): the measurement aligns change, and a still box makes none.
    /// </summary>
    /// <param name="boxes">The track's boxes from its path (<see cref="Tier2Moments.Boxes"/>): corners as shares of the picture.</param>
    public static (DateTimeOffset From, DateTimeOffset To)? Around(DateTimeOffset start, DateTimeOffset end, IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        if (end < start || !Moves(boxes))
        {
            return null;
        }

        DateTimeOffset from = start - Lead, to = end + Lead;
        return (from, to - from > Span ? from + Span : to);
    }

    /// <summary>Whether any box's centre or size is <see cref="LeastMove"/> or more from the first's, either way.</summary>
    private static bool Moves(IReadOnlyList<(int Ms, float X1, float Y1, float X2, float Y2)> boxes)
    {
        if (boxes.Count < 2)
        {
            return false;
        }

        (int _, float x1, float y1, float x2, float y2) = boxes[0];
        return boxes.Any(box =>
            Math.Abs((box.X1 + box.X2 - x1 - x2) / 2) >= LeastMove || Math.Abs((box.Y1 + box.Y2 - y1 - y2) / 2) >= LeastMove
            || Math.Abs(box.X2 - box.X1 - (x2 - x1)) >= LeastMove || Math.Abs(box.Y2 - box.Y1 - (y2 - y1)) >= LeastMove);
    }

    /// <summary>
    /// Exactly what an offset job over [from, to) reads, in order: the sub stream over the window, then the main stream widened by
    /// <see cref="MaxLag"/> either way. The grant for the job must cover both.
    /// </summary>
    public static IReadOnlyList<RecordedExtent> Reads(DateTimeOffset from, DateTimeOffset to) =>
        [new RecordedExtent("sub", from, to), new RecordedExtent("main", from - MaxLag, to + MaxLag)];

    /// <summary>How long after the last attempt the next waits, given how many attempts in a row measured nothing: 1 h, 2 h, 4 h ... 24 h.</summary>
    public static TimeSpan RetryAfter(int fruitlessAttempts)
    {
        if (fruitlessAttempts <= 0)
        {
            return TimeSpan.Zero;
        }

        TimeSpan wait = FirstRetry * Math.Pow(2, Math.Min(fruitlessAttempts - 1, 10));
        return wait > Refresh ? Refresh : wait;
    }

    /// <summary>
    /// Whether the camera's offset should be measured now: never measured, or measured at least <see cref="Refresh"/> ago; and, after
    /// attempts in a row that measured nothing, not within <see cref="RetryAfter"/> of the last.
    /// </summary>
    public static bool Due(StreamOffsetRecord? current, DateTimeOffset? lastAttempt, int fruitlessAttempts, DateTimeOffset now)
    {
        if (lastAttempt is { } tried && now - tried < RetryAfter(fruitlessAttempts))
        {
            return false;
        }

        return current is null || now - current.Measured >= Refresh;
    }

    /// <summary>The record a new measurement makes, its drift taken from the one before.</summary>
    public static StreamOffsetRecord Next(string cameraId, StreamOffsetRecord? previous, TimeSpan offset, DateTimeOffset measured)
    {
        ArgumentException.ThrowIfNullOrEmpty(cameraId);
        return new StreamOffsetRecord(cameraId, offset, measured, previous is null ? null : (offset - previous.Offset).Duration());
    }

    /// <summary>
    /// The drift that warns for a measurement good to <paramref name="resolution"/> (half a frame of the slower stream): the larger of
    /// <see cref="DriftWarning"/> and twice the resolution, since two measurements can each be off by it.
    /// </summary>
    public static TimeSpan DriftThreshold(TimeSpan resolution)
    {
        TimeSpan twice = resolution.Duration() * 2;
        return twice > DriftWarning ? twice : DriftWarning;
    }

    /// <summary>The resolution of a camera's measurement from its streams' frame rates: half a frame of the slower one.</summary>
    public static TimeSpan Resolution(double subFps, double mainFps)
    {
        double slower = Math.Min(subFps, mainFps);
        return slower > 0 ? TimeSpan.FromSeconds(0.5 / slower) : TimeSpan.Zero;
    }

    /// <summary>Whether the record's drift warns: more than <see cref="DriftThreshold"/> for its resolution.</summary>
    public static bool Warns(StreamOffsetRecord record, TimeSpan resolution)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Drift is { } drift && drift > DriftThreshold(resolution);
    }

    /// <summary>
    /// A job's window on the sub stream, its offset and its moments' widening: as asked with the measured offset, or, while the camera
    /// is unmeasured, the window widened by <see cref="Unmeasured"/> either way, no offset, and each best moment scanned
    /// <see cref="Unmeasured"/> either side.
    /// </summary>
    public static Tier2Window Window(DateTimeOffset from, DateTimeOffset to, StreamOffsetRecord? offset) =>
        offset is null
            ? new Tier2Window(from - Unmeasured, to + Unmeasured, TimeSpan.Zero, Unmeasured)
            : new Tier2Window(from, to, offset.Offset, TimeSpan.Zero);
}
