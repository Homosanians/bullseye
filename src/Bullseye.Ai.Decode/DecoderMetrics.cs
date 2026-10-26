using System.Diagnostics.Metrics;

namespace Bullseye.Ai.Decode;

/// <summary>
/// The decoder's instruments on the AI host's one meter (<c>Bullseye.Ai</c>): <c>bullseye.ai.decode.duration</c> (ms, tagged camera)
/// and <c>bullseye.ai.decode.frames</c> (tagged camera). A decoder is handed units without their camera, so the camera's loop
/// records each call here.
/// </summary>
public sealed class DecoderMetrics
{
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _frames;

    public DecoderMetrics(Meter meter)
    {
        ArgumentNullException.ThrowIfNull(meter);
        _duration = meter.CreateHistogram<double>("bullseye.ai.decode.duration", unit: "ms", description: "The time of one decode call, conversion to the analysis size included.");
        _frames = meter.CreateCounter<long>("bullseye.ai.decode.frames", unit: "{frame}", description: "Frames decoded.");
    }

    /// <summary>One decode call of <paramref name="camera"/>'s unit, and whether it gave a frame.</summary>
    public void Record(string camera, TimeSpan elapsed, bool frame)
    {
        var tag = new KeyValuePair<string, object?>("camera", camera);
        _duration.Record(elapsed.TotalMilliseconds, tag);
        if (frame)
        {
            _frames.Add(1, tag);
        }
    }
}
