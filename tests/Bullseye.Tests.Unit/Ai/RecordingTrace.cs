using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>Every verdict a pipeline traces, kept in lists; the reused buffers it is handed are copied.</summary>
internal sealed class RecordingTrace : IPipelineTrace
{
    public List<(DateTimeOffset At, bool Decoded)> Decodes { get; } = [];

    public List<(DateTimeOffset At, MotionSample Sample, byte[] Cells)> Motions { get; } = [];

    public List<(DateTimeOffset At, GateCause Cause, bool Due)> Gates { get; } = [];

    public List<(DateTimeOffset At, Detection[] Raw)> Detections { get; } = [];

    public List<(DateTimeOffset At, Detection Detection, DropReason Reason)> Drops { get; } = [];

    public List<(DateTimeOffset At, Detection Detection, Association Outcome, long Track, bool Weak)> Associations { get; } = [];

    public List<(DateTimeOffset At, long Track, TrackEvent Change, TrackHold Hold, bool Weak)> Changes { get; } = [];

    public List<(DateTimeOffset At, long Track, string Zone, bool Entered)> Zones { get; } = [];

    public void Decode(DateTimeOffset at, bool decoded) => Decodes.Add((at, decoded));

    public void Motion(DateTimeOffset at, in MotionSample sample) => Motions.Add((at, sample, sample.Cells.ToArray()));

    public void Gate(DateTimeOffset at, GateCause cause, bool due) => Gates.Add((at, cause, due));

    public void Detected(DateTimeOffset at, ReadOnlySpan<Detection> raw) => Detections.Add((at, raw.ToArray()));

    public void Dropped(DateTimeOffset at, in Detection detection, DropReason reason) => Drops.Add((at, detection, reason));

    public void Associated(DateTimeOffset at, in Detection detection, Association outcome, long track, bool weak) =>
        Associations.Add((at, detection, outcome, track, weak));

    public void Track(DateTimeOffset at, long track, TrackEvent change, TrackHold hold, bool weak) => Changes.Add((at, track, change, hold, weak));

    public void Zone(DateTimeOffset at, long track, string zoneId, bool entered) => Zones.Add((at, track, zoneId, entered));
}
