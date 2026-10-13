using System.Security.Cryptography;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Mp4.TestStreams;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// The bytes of a recorded file, pinned. The hashes were taken from the writer as it was before
/// it learned to report a fragment's end and to start a fragment with a delta frame, so a file
/// written for the same frames is the same file as before.
/// </summary>
public class RecordedBytesTests
{
    private const int Frame = 3_600;

    [Theory]
    [InlineData(VideoCodec.H264, "5798C54061A5B62783994433824A4BC18B36C2CC5776BFC9ABD3BDC7E745FC6B")]
    [InlineData(VideoCodec.H265, "34AD07EBF714E97A9F321697E7B218159BE7D907FFA9491AC49C4D4E239D6B07")]
    public void A_file_written_the_way_the_recorder_writes_it_is_byte_for_byte_what_it_was(VideoCodec codec, string sha256)
    {
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(codec, FrameOf(codec, 0)));
        long start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)).Ticks;
        using var file = new MemoryStream();
        file.Write(writer.CreateInitSegment().Span);

        // A group whose end is known, one with uneven frame times, one after a gap whose end is
        // not known, and a single frame that repeats the duration before it.
        file.Write(writer.WriteFragment(Group(codec, start, 25, Frame), new MediaTime(start + (25L * Frame))).Span);
        file.Write(writer.WriteFragment(Group(codec, start + (25L * Frame), 25, Frame, jitter: 7), new MediaTime(start + (50L * Frame))).Span);
        file.Write(writer.WriteFragment(Group(codec, start + (300L * Frame), 10, 6_000)).Span);
        file.Write(writer.WriteFragment(Group(codec, start + (400L * Frame), 1, Frame)).Span);

        string actual = Convert.ToHexString(SHA256.HashData(file.ToArray()));
        Assert.True(sha256 == actual, $"The file hashes to {actual}.");
    }

    private static List<AccessUnit> Group(VideoCodec codec, long start, int count, int step, int jitter = 0) =>
    [
        .. Enumerable.Range(0, count).Select(i => new AccessUnit(
            new MediaTime(start + (i * (long)step) + (i == 0 ? 0 : (i % 3) * jitter)),
            i == 0,
            FrameOf(codec, i))),
    ];

    private static byte[] FrameOf(VideoCodec codec, int index) => (codec, index == 0) switch
    {
        (VideoCodec.H264, true) => Keyframe264(size: 900),
        (VideoCodec.H264, false) => Delta264(size: 60 + index),
        (_, true) => Keyframe265(size: 900),
        _ => Delta265(size: 60 + index),
    };
}
