namespace Bullseye.Ai.Domain.Decode;

/// <summary>
/// One encoded frame of a camera's sub stream as the feed delivers it.
/// </summary>
/// <param name="Sequence">The media core's number for the frame, rising by one per camera within one feed call.</param>
/// <param name="At">The frame's time on the box's unified timeline (UTC).</param>
/// <param name="Keyframe">The frame starts a group of pictures.</param>
/// <param name="TimelineBroke">Frames were lost or the stream started again before this one: what came before is not its reference.</param>
/// <param name="AnnexB">The access unit in Annex-B form, start codes included. Whoever hands the unit over says how long the bytes stay valid.</param>
public readonly record struct EncodedUnit(ulong Sequence, DateTimeOffset At, bool Keyframe, bool TimelineBroke, ReadOnlyMemory<byte> AnnexB);

/// <summary>
/// What a camera's units decode with, from the feed's <c>FeedCodec</c>.
/// </summary>
/// <param name="Codec"><c>h264</c> or <c>h265</c>.</param>
/// <param name="Width">The picture's width.</param>
/// <param name="Height">The picture's height.</param>
/// <param name="ConfigurationRecord">The avcC or hvcC record as the media core holds it. The decoder never uses it as extradata: hvcC puts FFmpeg's decoder into length-prefixed mode (seen in the decoder comparison).</param>
/// <param name="AnnexBParameterSets">VPS (H.265), SPS and PPS, each an Annex-B NAL unit with its start code. These are the decoder's extradata.</param>
public sealed record StreamFormat(string Codec, int Width, int Height, ReadOnlyMemory<byte> ConfigurationRecord, IReadOnlyList<ReadOnlyMemory<byte>> AnnexBParameterSets)
{
    public const string H264 = "h264";

    public const string H265 = "h265";
}
