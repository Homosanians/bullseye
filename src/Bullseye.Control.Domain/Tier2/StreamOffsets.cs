namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// A camera's stored sub-to-main offset (1f Task 8; the control database's <c>camera_stream_offsets</c>): main = sub + offset.
/// </summary>
/// <param name="Drift">How far it moved from the measurement before; null for the first.</param>
public sealed record StreamOffsetRecord(string CameraId, TimeSpan Offset, DateTimeOffset Measured, TimeSpan? Drift);

/// <summary>The window and the offset a module's tier-2 job is sent with.</summary>
public readonly record struct Tier2Window(DateTimeOffset From, DateTimeOffset To, TimeSpan Offset);

/// <summary>
/// When the sub-to-main offset is measured, how a new measurement is kept, and how jobs use it (1f Task 8). The
/// measurement is a core job (class <c>offset</c>, module <see cref="Modules.ModuleTableRules.Core"/>) at the lowest priority: once per camera after adoption, then
/// every <see cref="Refresh"/>. A camera not yet measured has its jobs' windows widened by <see cref="Unmeasured"/> either way. A
/// measurement that moved more than <see cref="DriftWarning"/> since the one before warns on the Intelligence page.
/// </summary>
public static class StreamOffsets
{
    /// <summary>A measured offset is measured again after this long.</summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromHours(24);

    /// <summary>
    /// After an attempt that measured nothing (nothing moved, no footage, a refused read), the next waits this long, so a quiet or
    /// unrecorded sub stream is not asked about at every turn of the queue.
    /// </summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>A move larger than this between two measurements warns (encoders whose lag wanders, or a camera reconfigured).</summary>
    public static readonly TimeSpan DriftWarning = TimeSpan.FromMilliseconds(200);

    /// <summary>How far an unmeasured camera's job windows are widened either way: a project decision saw 100-500 ms.</summary>
    public static readonly TimeSpan Unmeasured = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Whether the camera's offset should be measured now: never measured, or measured longer than <see cref="Refresh"/> ago; and no
    /// attempt within <see cref="RetryAfter"/> (a successful one counts as an attempt too).
    /// </summary>
    public static bool Due(StreamOffsetRecord? current, DateTimeOffset? lastAttempt, DateTimeOffset now)
    {
        if (lastAttempt is { } tried && now - tried < RetryAfter)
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

    /// <summary>Whether the record's drift warns: more than <see cref="DriftWarning"/>.</summary>
    public static bool Warns(StreamOffsetRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Drift is { } drift && drift > DriftWarning;
    }

    /// <summary>
    /// A job's window on the sub stream and its offset: as asked with the measured offset, or widened by <see cref="Unmeasured"/>
    /// either way with no offset while the camera is unmeasured. A job's best moments are single frames and are not widened; the
    /// cut-out around the box (twice its size) is what absorbs an unmeasured lag there.
    /// </summary>
    public static Tier2Window Window(DateTimeOffset from, DateTimeOffset to, StreamOffsetRecord? offset) =>
        offset is null ? new Tier2Window(from - Unmeasured, to + Unmeasured, TimeSpan.Zero) : new Tier2Window(from, to, offset.Offset);
}
