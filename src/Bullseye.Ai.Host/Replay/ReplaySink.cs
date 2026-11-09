using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Motion;
using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Ai.Host.Replay;

/// <summary>
/// Where an analysis replay's pipeline hands its results: nowhere that keeps them. Its tracks and motion changes never reach the
/// result queue, so nothing becomes an event, an object or a best frame; the trace already says each change, as a record. It
/// encodes no best frame. A test may watch what the pipeline handed it.
/// </summary>
internal sealed class ReplaySink(IPipelineSink? watch = null) : IPipelineSink
{
    public void Motion(string cameraId, MotionChange change) => watch?.Motion(cameraId, change);

    public void Track(TrackReport report) => watch?.Track(report);

    public byte[] EncodeBestFrame(DecodedFrame frame) => [];
}
