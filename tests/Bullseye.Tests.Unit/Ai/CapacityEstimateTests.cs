using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

public class CapacityEstimateTests
{
    [Fact]
    public void The_estimate_counts_every_decoded_frame_not_only_detected_ones()
    {
        // 4 cores, half of them for decoding: 2000 ms of decode a second. A camera decodes 25 frames a second at 10 ms each,
        // 250 ms a second, though only 5 of them go to the detector: 8 cameras, not the 40 the detected frames alone would give.
        int cameras = CapacityEstimate.Cameras(cores: 4, decodeMsPerFrame: 10, streamFps: 25, sustainedInferencesPerSecond: 1000, rateFps: 5);

        Assert.Equal(8, cameras);
    }

    [Fact]
    public void The_estimate_is_bounded_by_the_worker_throughput_with_its_headroom()
    {
        // Decoding is cheap here; the worker sustains 60 inferences a second, half of which is kept as headroom: 30 a second at
        // 5 a second per camera is 6 cameras.
        int cameras = CapacityEstimate.Cameras(cores: 16, decodeMsPerFrame: 1, streamFps: 10, sustainedInferencesPerSecond: 60, rateFps: 5);

        Assert.Equal(6, cameras);
    }

    [Fact]
    public void Without_a_measured_inference_the_estimate_is_not_known()
    {
        Assert.Equal(0, CapacityEstimate.Cameras(cores: 4, decodeMsPerFrame: 10, streamFps: 25, sustainedInferencesPerSecond: 0, rateFps: 5));
        Assert.Equal(0, CapacityEstimate.Cameras(cores: 4, decodeMsPerFrame: double.NaN, streamFps: 25, sustainedInferencesPerSecond: double.NaN, rateFps: 5));
    }
}
