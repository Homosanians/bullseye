namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// Decode cost follows the sub stream's frame rate (Q5, D11): where a camera's decoding takes a large share of what the box has for
/// it, the advice is to lower that camera's sub stream to 5–10 fps on the camera. Advice to show, never acted on.
/// </summary>
public static class DecodeAdvice
{
    /// <summary>A camera whose decoding takes more than this share of its part of the decode room gets the advice.</summary>
    public const double LargeShare = 0.5;

    /// <summary>The top of the advised 5–10 fps: a stream at or under it is not told to go lower.</summary>
    public const double AdvisedMaxFps = 10;

    /// <summary>
    /// "Lower this camera's sub stream to 5–10 fps on the camera" when its decode cost is a large share of the estimate's room:
    /// <see cref="CapacityEstimate.DecodeCoreShare"/> of <paramref name="cores"/> shared among <paramref name="cameras"/>.
    /// </summary>
    public static bool SuggestLowerSubFps(double decodeMsPerFrame, double streamFps, int cores, int cameras)
    {
        if (cores <= 0 || cameras <= 0 || !(streamFps > AdvisedMaxFps) || !(decodeMsPerFrame > 0))
        {
            return false;
        }

        double room = CapacityEstimate.DecodeRoomMsPerSecond(cores) / cameras;
        return decodeMsPerFrame * streamFps > room * LargeShare;
    }
}
