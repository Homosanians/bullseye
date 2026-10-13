using System.Buffers.Binary;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Ingest;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.Recording.RecorderHarness;

namespace Bullseye.Tests.Unit.Recording;

/// <summary>
/// From the frame builder through the recorder and the MP4 writer into a segment. A segment's
/// header holds the picture parameter sets its keyframe left with, however many: a stream that
/// uses several is recorded whole, and no sample is written whose slices name one the header
/// does not hold.
/// </summary>
public sealed class StreamRecorderPictureSetTests
{
    private readonly ManualTimeProvider _time = new(StartUtc);

    public static TheoryData<VideoCodec> BothCodecs => VideoPayloads.BothCodecs;

    /// <summary>The real sets of the test streams: the sequence set (H.265: and the video set) and picture set 0.</summary>
    private static byte[][] RealSets(VideoCodec codec) => codec == VideoCodec.H264
        ? [TestStreams.Sps264, TestStreams.Pps264]
        : [TestStreams.Vps265, TestStreams.Sps265, TestStreams.Pps265];

    /// <summary>The real picture set again under another number.</summary>
    private static byte[] PictureSet(VideoCodec codec, int id) =>
        TestStreams.WithPictureSetId(codec, codec == VideoCodec.H264 ? TestStreams.Pps264 : TestStreams.Pps265, id);

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, params byte[][] more) =>
        new(codec, new StreamTimeline(new UnifiedClock(_time)), SliceFixtures.Units([.. RealSets(codec), .. more]));

    /// <summary>
    /// Moves the server's clock to where a camera that is on time sends this frame. With the clock left
    /// standing, the timeline would see a camera running ahead of it and hold its frames back.
    /// </summary>
    private void OnTime(uint frame)
    {
        if (frame > 0)
        {
            _time.Advance(TimeSpan.FromMilliseconds(40));
        }
    }

    /// <summary>The header of a segment: everything before its first fragment.</summary>
    private static byte[] Header(byte[] segment) => segment[..segment.AsSpan().IndexOf("moof"u8)];

    private static bool Holds(byte[] bytes, byte[] set) => bytes.AsSpan().IndexOf(set) >= 0;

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

    /// <summary>Every unit of every sample is a slice, and names one of these picture sets.</summary>
    private static void AssertEverySliceNames(VideoCodec codec, byte[] segment, params int[] pictureSets)
    {
        Assert.All(Samples(segment), sample => Assert.All(sample, unit =>
        {
            Assert.Equal(ParameterSetRead.Found, ParameterSetIds.ReadPictureSetOfSlice(codec, unit, out int named));
            Assert.Contains(named, pictureSets);
        }));
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_stream_with_one_picture_set_for_keyframes_and_another_for_the_rest_is_written_whole_into_one_segment(VideoCodec codec)
    {
        var h = new RecorderHarness(session: codec);
        VideoAccessUnitBuilder builder = NewBuilder(codec, PictureSet(codec, 1));

        // 25 frames a second, a keyframe every second: keyframes name picture set 0, the others number 1.
        for (uint frame = 0; frame < 75; frame++)
        {
            OnTime(frame);
            byte[] slice = frame % 25 == 0
                ? SliceFixtures.KeySlice(codec, 0, filler: (int)frame)
                : SliceFixtures.DeltaSlice(codec, 1, filler: (int)frame);
            h.Recorder.Append(builder.Build(SliceFixtures.Units([slice]), frame * (uint)F)!.Value.Unit);
        }

        h.Recorder.Complete();

        Assert.Equal(0, builder.OutOfChainFrames);
        Assert.Equal(75, h.Counters.FramesWritten);
        Assert.Equal(0, h.Counters.FramesDropped);
        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25), Fragment(2 * S, S, 25)], segment.Fragments);

        // Both picture sets are in the configuration box of the header, and nowhere else in the file.
        byte[] header = Header(segment.Bytes);
        Assert.True(Holds(header, RealSets(codec)[^1]));
        Assert.True(Holds(header, PictureSet(codec, 1)));
        Assert.False(Holds(segment.Bytes[header.Length..], PictureSet(codec, 1)));
        Assert.Equal(75, Samples(segment.Bytes).Count);
        AssertEverySliceNames(codec, segment.Bytes, 0, 1);
        Assert.DoesNotContain(h.Log.Lines, line => line.Level >= LogLevel.Warning);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void A_third_picture_set_that_appears_in_the_stream_costs_the_rest_of_one_group_and_then_starts_a_new_segment(VideoCodec codec)
    {
        var h = new RecorderHarness(session: codec);
        VideoAccessUnitBuilder builder = NewBuilder(codec, PictureSet(codec, 1));
        byte[] third = PictureSet(codec, 2);

        // Three groups of 25 frames. In the first, frame 10 brings picture set 2 in front of a slice
        // that names number 1, and from frame 12 on the slices name number 2.
        for (uint frame = 0; frame < 75; frame++)
        {
            OnTime(frame);
            byte[] slice = frame % 25 == 0
                ? SliceFixtures.KeySlice(codec, 0, filler: (int)frame)
                : SliceFixtures.DeltaSlice(codec, frame >= 12 ? 2 : 1, filler: (int)frame);
            byte[][] units = frame == 10 ? [third, slice] : [slice];
            if (builder.Build(SliceFixtures.Units(units), frame * (uint)F) is { } built)
            {
                h.Recorder.Append(built.Unit);
            }
        }

        h.Recorder.Complete();

        // Frames 12 to 24 never reached the recorder; everything else is in a file.
        Assert.Equal(13, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(62, h.Counters.FramesWritten);
        Assert.Equal(0, h.Counters.FramesDropped);

        // The first segment holds picture sets 0 and 1 and the twelve frames that name them. The
        // keyframe of the second group brings number 2 as well: other sets, so a new segment, once.
        IReadOnlyList<RecordedSegment> segments = h.Segments;
        Assert.Equal(2, segments.Count);
        Assert.False(Holds(segments[0].Bytes, third));
        Assert.Equal(12, Samples(segments[0].Bytes).Count);
        AssertEverySliceNames(codec, segments[0].Bytes, 0, 1);

        byte[] header = Header(segments[1].Bytes);
        Assert.True(Holds(header, RealSets(codec)[^1]));
        Assert.True(Holds(header, PictureSet(codec, 1)));
        Assert.True(Holds(header, third));
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25)], segments[1].Fragments);
        AssertEverySliceNames(codec, segments[1].Bytes, 0, 2);
        Assert.All(segments, segment => Assert.True(segment.Completed));
        Assert.DoesNotContain(h.Log.Lines, line => line.Level >= LogLevel.Warning);
    }

    [Theory]
    [MemberData(nameof(BothCodecs))]
    public void No_sample_is_written_whose_slice_names_a_picture_set_the_camera_never_sent_and_recording_resumes_at_the_next_keyframe(VideoCodec codec)
    {
        var h = new RecorderHarness(session: codec);
        VideoAccessUnitBuilder builder = NewBuilder(codec);

        // In the first group the third frame names picture set 5, which nobody sent.
        for (uint frame = 0; frame < 27; frame++)
        {
            OnTime(frame);
            byte[] slice = frame % 25 == 0
                ? SliceFixtures.KeySlice(codec, 0, filler: (int)frame)
                : SliceFixtures.DeltaSlice(codec, frame == 2 ? 5 : 0, filler: (int)frame);
            if (builder.Build(SliceFixtures.Units([slice]), frame * (uint)F) is { } built)
            {
                h.Recorder.Append(built.Unit);
            }
        }

        h.Recorder.Complete();

        // The third frame and the 22 behind it never reached the recorder.
        Assert.Equal(23, builder.OutOfChainFrames);
        Assert.Equal(1, builder.PictureSetMismatches);
        Assert.Equal(new PictureSetMismatch(Named: 5, SequenceSet: 0, Configured: [0]), builder.LastMismatch);
        Assert.Equal(4, h.Counters.FramesWritten);
        Assert.Equal(0, h.Counters.FramesDropped);

        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal(4, Samples(segment.Bytes).Count);
        AssertEverySliceNames(codec, segment.Bytes, 0);

        // Recording goes on at the next keyframe, in the same segment. The recorder is not told that
        // frames were thrown away before it, as it is not for a frame the depacketizer gives up: the
        // hole is shorter than a jump, so the last frame before it lasts until that keyframe.
        Assert.Equal([Fragment(0, S, 2), Fragment(S, 2 * F, 2)], segment.Fragments);
        Assert.True(segment.Completed);
        Assert.DoesNotContain(h.Log.Lines, line => line.Level >= LogLevel.Warning);
    }

    [Fact]
    public void A_stream_with_256_picture_sets_on_one_sequence_set_is_still_written_group_after_group()
    {
        var h = new RecorderHarness();
        byte[][] others = [.. Enumerable.Range(1, 255).Select(id => PictureSet(VideoCodec.H264, id))];
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, others);

        // Keyframes name the highest number, the other frames the lowest. An avcC record names at
        // most 255 picture sets, so the keyframe leaves with that many, and the writer takes it.
        AccessUnit? first = null;
        for (uint frame = 0; frame < 50; frame++)
        {
            OnTime(frame);
            byte[] slice = frame % 25 == 0
                ? SliceFixtures.KeySlice(VideoCodec.H264, 255, filler: (int)frame)
                : SliceFixtures.DeltaSlice(VideoCodec.H264, 0, filler: (int)frame);
            AccessUnit unit = builder.Build(SliceFixtures.Units([slice]), frame * (uint)F)!.Value.Unit;
            first ??= unit;
            h.Recorder.Append(unit);
        }

        h.Recorder.Complete();

        Assert.Equal(255, Bullseye.Media.Mp4.CodecConfiguration.FromAnnexB(VideoCodec.H264, first!.Data).PictureSets.Count);
        Assert.Equal(50, h.Counters.FramesWritten);
        Assert.Equal(0, h.Counters.FramesDropped);
        RecordedSegment segment = Assert.Single(h.Segments);
        Assert.Equal([Fragment(0, S, 25), Fragment(S, S, 25)], segment.Fragments);
        Assert.True(Holds(Header(segment.Bytes), others[^1]));
        Assert.False(Holds(Header(segment.Bytes), others[^2]));
        AssertEverySliceNames(VideoCodec.H264, segment.Bytes, 0, 255);
        Assert.DoesNotContain(h.Log.Lines, line => line.Level >= LogLevel.Warning);
    }
}
