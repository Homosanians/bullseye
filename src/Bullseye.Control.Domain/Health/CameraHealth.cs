using Bullseye.Control.Domain.Events;
using Bullseye.Media.Domain;

namespace Bullseye.Control.Domain.Health;

/// <summary>One stream as the health pass sees it: what it is for, and whether it is down or flapping now.</summary>
public sealed record StreamHealth(StreamDuty Duty, bool Down, bool Flapping);

/// <summary>A camera's one problem: its event kind, how bad it is, and the stream it is about (none for the whole camera).</summary>
public sealed record CameraProblem(string Kind, EventSeverity Severity, StreamRole? Role);

/// <summary>One fault, one problem: a camera's streams judged together, the widest problem first.</summary>
public static class CameraHealth
{
    /// <summary>
    /// The camera's problem, the first that matches:
    /// <list type="number">
    /// <item>every stream down: <c>camera_offline</c>, error;</item>
    /// <item>every recorded stream down while another receives: <c>camera_stream_down</c>, error, nothing is recorded;</item>
    /// <item>a recorded main down or flapping while a recorded sub receives: <c>recording_degraded</c>, warning, low quality only;</item>
    /// <item>a stream that is not recorded down: <c>camera_stream_down</c>, warning;</item>
    /// <item>any stream flapping: <c>camera_stream_flapping</c>, warning.</item>
    /// </list>
    /// Null when none matches, and for a camera with no streams to judge.
    /// </summary>
    public static CameraProblem? Judge(IReadOnlyList<StreamHealth> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        if (streams.Count == 0)
        {
            return null;
        }

        if (streams.All(stream => stream.Down))
        {
            return new CameraProblem(SystemEventKinds.CameraOffline, EventSeverity.Error, null);
        }

        var recorded = streams.Where(stream => stream.Duty.Recorded).ToList();
        if (recorded.Count > 0 && recorded.All(stream => stream.Down))
        {
            return new CameraProblem(SystemEventKinds.CameraStreamDown, EventSeverity.Error, recorded[0].Duty.Stream);
        }

        StreamHealth? main = streams.FirstOrDefault(stream => stream.Duty.Stream == StreamRole.Main);
        StreamHealth? sub = streams.FirstOrDefault(stream => stream.Duty.Stream == StreamRole.Sub);
        if (main is { Duty.Recorded: true } && (main.Down || main.Flapping) && sub is { Duty.Recorded: true, Down: false })
        {
            return new CameraProblem(SystemEventKinds.RecordingDegraded, EventSeverity.Warning, StreamRole.Main);
        }

        if (streams.FirstOrDefault(stream => !stream.Duty.Recorded && stream.Down) is { } unrecorded)
        {
            return new CameraProblem(SystemEventKinds.CameraStreamDown, EventSeverity.Warning, unrecorded.Duty.Stream);
        }

        if (streams.FirstOrDefault(stream => stream.Flapping) is { } flapping)
        {
            return new CameraProblem(SystemEventKinds.CameraStreamFlapping, EventSeverity.Warning, flapping.Duty.Stream);
        }

        return null;
    }

    /// <summary>
    /// Where a problem stands in the precedence of <see cref="Judge"/>: 1 for the widest (<c>camera_offline</c>) to 5 for flapping, and
    /// <see cref="int.MaxValue"/> for a kind it does not judge. A lower rank is an escalation.
    /// </summary>
    public static int Rank(string kind, EventSeverity severity) => kind switch
    {
        SystemEventKinds.CameraOffline => 1,
        SystemEventKinds.CameraStreamDown when severity == EventSeverity.Error => 2,
        SystemEventKinds.RecordingDegraded => 3,
        SystemEventKinds.CameraStreamDown => 4,
        SystemEventKinds.CameraStreamFlapping => 5,
        _ => int.MaxValue,
    };
}
