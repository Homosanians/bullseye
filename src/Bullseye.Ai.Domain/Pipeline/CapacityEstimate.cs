namespace Bullseye.Ai.Domain.Pipeline;

/// <summary>
/// "This box can analyse about N cameras" (Q8), from what the box measured: each camera's decode cost and the worker's inference
/// cost. A figure to show, never a control input (D11). Every camera counts at its full rate cap, which is what a camera woken
/// always costs all the time and a camera woken by motion or events costs while it is awake.
/// </summary>
public static class CapacityEstimate
{
    /// <summary>The worker's sustained throughput is halved before it is shared out: the headroom of the first gate.</summary>
    public const double WorkerHeadroom = 2;

    /// <summary>The share of the box's cores that decoding may take; the rest is for the recorder and everything else.</summary>
    public const double DecodeCoreShare = 0.5;

    /// <summary>
    /// Cameras at the given cap that fit: the worker's sustained throughput ÷ <see cref="WorkerHeadroom"/> at
    /// <paramref name="rateFps"/> inferences a second each, and <see cref="DecodeCoreShare"/> of the box's cores for decoding at
    /// <paramref name="decodeMsPerFrame"/> for every frame the stream sends, whether the detector sees it or not. 0 when nothing
    /// has been measured yet.
    /// </summary>
    public static int Cameras(int cores, double decodeMsPerFrame, double streamFps, double sustainedInferencesPerSecond, int rateFps)
    {
        if (cores <= 0 || rateFps <= 0 || !(sustainedInferencesPerSecond > 0) || !double.IsFinite(sustainedInferencesPerSecond))
        {
            return 0;
        }

        double byWorker = sustainedInferencesPerSecond / WorkerHeadroom / rateFps;
        double decodeMsPerSecond = decodeMsPerFrame * streamFps;
        double byDecode = decodeMsPerSecond > 0 && double.IsFinite(decodeMsPerSecond) ? DecodeRoomMsPerSecond(cores) / decodeMsPerSecond : double.PositiveInfinity;
        double fit = Math.Floor(Math.Min(byWorker, byDecode));
        return fit >= int.MaxValue ? int.MaxValue : (int)fit;
    }

    /// <summary>The decode time a second that <see cref="DecodeCoreShare"/> of <paramref name="cores"/> gives, in milliseconds.</summary>
    internal static double DecodeRoomMsPerSecond(int cores) => cores * DecodeCoreShare * 1000;
}
