using System.Buffers.Binary;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Ingest;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// From the frame builder through the recorder and the MP4 writer into a segment: a segment's
/// header holds one picture parameter set, so no sample may be written whose slices name another.
/// </summary>
public sealed class StreamRecorderPictureSetTests
{
    private static readonly byte[] OtherPps = SliceFixtures.Pps(VideoCodec.H264, 2, 0);

    private readonly ManualTimeProvider _time = new(StartUtc);

    /// <summary>The samples of every fragment of a segment, each as its NAL units.</summary>
    private static List<byte[][]> Samples(byte[] segment)
    {
        var samples = new List<byte[][]>();
        int at = 0;
        while (at + 8 <= segment.Length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(at));
            if (Encoding.ASCII.GetString(segment, at + 4, 4) == "moof")
            {
                int mdat = (int)BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(at + size));
                var fragment = FragmentInspector.Read(segment.AsMemory(at, size + mdat));
                for (int i = 0; i < fragment.Samples.Count; i++)
                {
                    samples.Add(NalUnitsOf(fragment.SampleBytes(i)));
                }

                size += mdat;
            }

            at += size;
        }

        return samples;
    }

    /// <summary>The units of one sample, each behind its four-byte length.</summary>
    private static byte[][] NalUnitsOf(byte[] sample)
    {
        var units = new List<byte[]>();
        for (int at = 0; at < sample.Length;)
        {
            int length = (int)BinaryPrimitives.ReadUInt32BigEndian(sample.AsSpan(at));
            units.Add(sample[(at + 4)..(at + 4 + length)]);
            at += 4 + length;
        }

        return [.. units];
    }

    [Fact]
    public void No_sample_is_written_whose_slice_names_a_picture_set_the_segment_does_not_hold_and_recording_resumes_at_the_next_keyframe()
    {
        var h = new RecorderHarness();
        var builder = new VideoAccessUnitBuilder(
            VideoCodec.H264,
            new StreamTimeline(new UnifiedClock(_time)),
            SliceFixtures.Units([TestStreams.Sps264, TestStreams.Pps264, OtherPps]));

        // 25 frames a second, a keyframe every second. In the first group the third frame names
        // picture set 2; the segment is set up with number 0, the one its keyframe names.
        for (uint frame = 0; frame < 27; frame++)
        {
            byte[] slice = frame % 25 == 0
                ? SliceFixtures.KeySlice(VideoCodec.H264, 0, filler: (int)frame)
                : SliceFixtures.DeltaSlice(VideoCodec.H264, frame == 2 ? 2 : 0, filler: (int)frame);
            if (builder.Build(SliceFixtures.Units([slice]), frame * (uint)F) is { } built)
            {
                h.Recorder.Append(built.Unit);
            }
        }

        h.Recorder.Complete();

        // The third frame and the 22 behind it never reached the recorder.
        Assert.Equal(23, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(4, h.Counters.FramesWritten);
        Assert.Equal(0, h.Counters.FramesDropped);

        // Every slice that was written names the picture set of the segment's header, and that header holds no other.
        RecordedSegment segment = Assert.Single(h.Segments);
        byte[][][] samples = [.. Samples(segment.Bytes)];
        Assert.Equal(4, samples.Length);
        Assert.All(samples, sample => Assert.All(sample, unit =>
        {
            Assert.Equal(ParameterSetRead.Found, ParameterSetIds.ReadPictureSetOfSlice(VideoCodec.H264, unit, out int named));
            Assert.Equal(0, named);
        }));
        Assert.True(segment.Bytes.AsSpan().IndexOf(TestStreams.Pps264) >= 0);
        Assert.True(segment.Bytes.AsSpan().IndexOf(OtherPps) < 0);

        // Recording goes on at the next keyframe, in the same segment. The recorder is not told that
        // frames were thrown away before it, as it is not for a frame the depacketizer gives up: the
        // hole is shorter than a jump, so the last frame before it lasts until that keyframe.
        Assert.Equal([Fragment(0, S, 2), Fragment(S, 2 * F, 2)], segment.Fragments);
        Assert.True(segment.Completed);
        Assert.DoesNotContain(h.Log.Lines, line => line.Level >= Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    [Fact]
    public void A_keyframe_that_names_another_picture_set_than_the_group_before_starts_a_new_segment_with_that_set()
    {
        var h = new RecorderHarness();
        var builder = new VideoAccessUnitBuilder(
            VideoCodec.H264,
            new StreamTimeline(new UnifiedClock(_time)),
            SliceFixtures.Units([TestStreams.Sps264, TestStreams.Pps264, OtherPps]));

        // The first group uses picture set 0 throughout, the second picture set 2 throughout.
        for (uint frame = 0; frame < 50; frame++)
        {
            int pps = frame < 25 ? 0 : 2;
            byte[] slice = frame % 25 == 0
                ? SliceFixtures.KeySlice(VideoCodec.H264, pps, filler: (int)frame)
                : SliceFixtures.DeltaSlice(VideoCodec.H264, pps, filler: (int)frame);
            h.Recorder.Append(builder.Build(SliceFixtures.Units([slice]), frame * (uint)F)!.Value.Unit);
        }

        h.Recorder.Complete();

        Assert.Equal(0, builder.OutOfChainFrames);
        Assert.Equal(50, h.Counters.FramesWritten);
        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal(2, segments.Count);
        Assert.True(segments[0].Bytes.AsSpan().IndexOf(OtherPps) < 0);
        Assert.True(segments[1].Bytes.AsSpan().IndexOf(OtherPps) >= 0);
        Assert.True(segments[1].Bytes.AsSpan().IndexOf(TestStreams.Pps264) < 0);
        Assert.All(Samples(segments[1].Bytes), sample => Assert.All(sample, unit =>
        {
            Assert.True(ParameterSetIds.TryReadPictureSetOfSlice(VideoCodec.H264, unit, out int named));
            Assert.Equal(2, named);
        }));
    }
}
