using Bullseye.Ai.Domain.Pipeline;

namespace Bullseye.Tests.Unit.Ai;

public class DecodeAdviceTests
{
    [Fact]
    public void A_camera_whose_decode_takes_a_large_share_gets_the_lower_fps_advice()
    {
        // 4 cores and 4 cameras: 500 ms of decode a second for each. 25 frames at 20 ms is all of it.
        Assert.True(DecodeAdvice.SuggestLowerSubFps(decodeMsPerFrame: 20, streamFps: 25, cores: 4, cameras: 4));

        // The same camera at 25 frames of 2 ms takes a tenth of its room.
        Assert.False(DecodeAdvice.SuggestLowerSubFps(decodeMsPerFrame: 2, streamFps: 25, cores: 4, cameras: 4));
    }

    [Fact]
    public void A_camera_already_at_ten_fps_or_fewer_gets_no_advice_to_lower_it()
    {
        Assert.False(DecodeAdvice.SuggestLowerSubFps(decodeMsPerFrame: 100, streamFps: 10, cores: 4, cameras: 4));
    }
}
