using Bullseye.Media.Recording;

namespace Bullseye.Tests.Unit.Recording;

public class SegmentAudioMuxTests
{
    /// <summary>The segment the fixture holds: 10 s at 25 fps with a keyframe each second, in one segment, then completed.</summary>
    internal static RecorderHarness RecordFixtureStream(RecorderHarness harness)
    {
        harness.FeedStream(0, 10 * RecorderHarness.S);
        harness.Recorder.Complete();
        return harness;
    }

    internal static string FixturePath => Path.Combine(AppContext.BaseDirectory, "Recording", "Fixtures", "audio-off-segment.mp4");

    [Fact]
    public void With_recording_audio_off_a_segment_is_byte_for_byte_as_before()
    {
        // The fixture was recorded by the recorder as it was before audio could be recorded (Phase 1e, Task 6), and committed apart.
        RecorderHarness harness = RecordFixtureStream(new RecorderHarness());

        RecordedSegment segment = Assert.Single(harness.Segments);
        Assert.Equal(File.ReadAllBytes(FixturePath), segment.Bytes);
    }
}
