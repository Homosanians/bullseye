using Bullseye.Media.Domain;
using Bullseye.Media.Ingest.Rtsp;
using Bullseye.Tests.Unit.Media;

namespace Bullseye.Tests.Unit.Ingest;

public class VideoAccessUnitBuilderTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    // H.264: the NAL type is the low five bits of the first byte. The sets and slices are real as
    // far as the numbers go by which they name each other: every one of them is number 0.
    private static readonly byte[] Sps = [0x67, 0x64, 0x00, 0x1F, 0xAC];
    private static readonly byte[] Pps = [0x68, 0xEE, 0x3C];
    private static readonly byte[] Idr = [0x65, 0x88, 0x84, 0x00];
    private static readonly byte[] IdrSecondSlice = [0x65, 0x11, 0x22];
    private static readonly byte[] NonIdr = [0x41, 0x9A, 0x01];
    private static readonly byte[] Sei = [0x06, 0x05, 0x01];
    private static readonly byte[] Aud = [0x09, 0xF0];
    private static readonly byte[] DescribedSps = [0x67, 0x42, 0x00, 0x0A, 0xF8];
    private static readonly byte[] DescribedPps = [0x68, 0xCE, 0x01];

    // The twelve bytes of general profile, tier and level that stand before the number of an H.265 sequence set.
    private static readonly byte[] ProfileAndLevel = [0x01, 0x60, 0x00, 0x00, 0x03, 0x00, 0x90, 0x00, 0x00, 0x03, 0x00, 0x00, 0x03, 0x00, 0x5D];

    // H.265: the NAL type is bits 1 to 6 of the first byte; the second byte is layer and temporal id.
    private static readonly byte[] Vps265 = [0x40, 0x01, 0x0C];
    private static readonly byte[] Sps265 = [0x42, 0x01, 0x01, .. ProfileAndLevel, 0xA0];
    private static readonly byte[] Pps265 = [0x44, 0x01, 0xC1];
    private static readonly byte[] Idr265 = [0x26, 0x01, 0xAF];
    private static readonly byte[] Trail265 = [0x02, 0x01, 0xD0];
    private static readonly byte[] Sei265 = [0x4E, 0x01, 0x05];
    private static readonly byte[] DescribedVps265 = [0x40, 0x01, 0x0A];
    private static readonly byte[] DescribedSps265 = [0x42, 0x01, 0x01, .. ProfileAndLevel, 0xB0];
    private static readonly byte[] DescribedPps265 = [0x44, 0x01, 0xCC];

    private readonly ManualTimeProvider _time = new(Start);

    private StreamTimeline NewTimeline() => new(new UnifiedClock(_time));

    private VideoAccessUnitBuilder NewBuilder(VideoCodec codec, params byte[][] described) =>
        new(codec, NewTimeline(), described.Select(nal => (ReadOnlyMemory<byte>)nal));

    private static BuiltAccessUnit Build(VideoAccessUnitBuilder builder, uint rtp, params byte[][] nals)
    {
        BuiltAccessUnit? built = builder.Build([.. nals.Select(nal => (ReadOnlyMemory<byte>)nal)], rtp);
        Assert.NotNull(built);
        return built.Value;
    }

    private static byte[] AnnexB(params byte[][] nals) => [.. nals.SelectMany(nal => (byte[])[0, 0, 0, 1, .. nal])];

    private static byte[] WithStartCode(byte[] nal, int length) => length == 3 ? [0, 0, 1, .. nal] : [0, 0, 0, 1, .. nal];

    [Fact]
    public void An_h264_idr_frame_with_its_own_parameter_sets_is_a_keyframe_in_annex_b()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, DescribedSps, DescribedPps);

        BuiltAccessUnit built = Build(builder, 1000, Sps, Pps, Idr);

        Assert.True(built.Unit.IsKeyframe);
        Assert.False(built.MissingParameterSets);
        Assert.Equal(AnnexB(Sps, Pps, Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void An_h264_idr_frame_without_parameter_sets_gets_the_described_ones_in_front()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, DescribedSps, DescribedPps);

        BuiltAccessUnit built = Build(builder, 1000, Idr);

        Assert.True(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(DescribedSps, DescribedPps, Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void An_h264_non_idr_frame_is_not_a_keyframe_and_gets_no_parameter_sets()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, DescribedSps, DescribedPps);

        BuiltAccessUnit built = Build(builder, 1000, NonIdr);

        Assert.False(built.Unit.IsKeyframe);
        Assert.False(built.MissingParameterSets);
        Assert.Equal(AnnexB(NonIdr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void A_frame_of_several_slices_is_one_access_unit()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        BuiltAccessUnit built = Build(builder, 1000, Sps, Pps, Sei, Idr, IdrSecondSlice);

        Assert.True(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(Sps, Pps, Sei, Idr, IdrSecondSlice), built.Unit.Data.ToArray());
    }

    [Fact]
    public void Only_the_missing_parameter_set_is_added_and_the_sets_stay_in_decoding_order()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, DescribedSps, DescribedPps);

        BuiltAccessUnit built = Build(builder, 1000, Sei, Sps, Idr);

        Assert.Equal(AnnexB(Sps, DescribedPps, Sei, Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void Parameter_sets_seen_in_the_stream_replace_the_described_ones()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, DescribedSps, DescribedPps);
        Build(builder, 1000, Sps, Pps, Idr);
        Build(builder, 4600, NonIdr);

        BuiltAccessUnit built = Build(builder, 8200, Idr);

        Assert.Equal(AnnexB(Sps, Pps, Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void Parameter_sets_sent_as_a_unit_of_their_own_are_held_for_the_next_keyframe()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        BuiltAccessUnit? alone = builder.Build([Sps, Pps], 1000);
        BuiltAccessUnit built = Build(builder, 1000, Idr);

        Assert.Null(alone);
        Assert.True(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(Sps, Pps, Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void A_keyframe_with_no_parameter_sets_anywhere_is_delivered_and_flagged()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        BuiltAccessUnit built = Build(builder, 1000, Idr);

        Assert.True(built.Unit.IsKeyframe);
        Assert.True(built.MissingParameterSets);
        Assert.Equal(AnnexB(Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void Added_parameter_sets_go_after_an_access_unit_delimiter()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264, DescribedSps, DescribedPps);

        BuiltAccessUnit built = Build(builder, 1000, Aud, Idr);

        Assert.Equal(AnnexB(Aud, DescribedSps, DescribedPps, Idr), built.Unit.Data.ToArray());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Start_codes_on_the_input_are_not_doubled(int startCodeLength)
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        BuiltAccessUnit built = Build(
            builder,
            1000,
            WithStartCode(Sps, startCodeLength),
            WithStartCode(Pps, startCodeLength),
            WithStartCode(Idr, startCodeLength));

        Assert.True(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(Sps, Pps, Idr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void A_unit_with_nothing_in_it_is_not_a_frame()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        Assert.Null(builder.Build([], 1000));
        Assert.Null(builder.Build([ReadOnlyMemory<byte>.Empty, new byte[] { 0, 0, 0, 1 }], 1000));
    }

    [Fact]
    public void An_h265_idr_frame_with_its_own_parameter_sets_is_a_keyframe_in_annex_b()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedVps265, DescribedSps265, DescribedPps265);

        BuiltAccessUnit built = Build(builder, 1000, Vps265, Sps265, Pps265, Sei265, Idr265);

        Assert.True(built.Unit.IsKeyframe);
        Assert.False(built.MissingParameterSets);
        Assert.Equal(AnnexB(Vps265, Sps265, Pps265, Sei265, Idr265), built.Unit.Data.ToArray());
    }

    [Fact]
    public void An_h265_idr_frame_without_parameter_sets_gets_the_described_ones_in_order()
    {
        // Given out of order, as a description may list them.
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedPps265, DescribedSps265, DescribedVps265);

        BuiltAccessUnit built = Build(builder, 1000, Idr265);

        Assert.True(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(DescribedVps265, DescribedSps265, DescribedPps265, Idr265), built.Unit.Data.ToArray());
    }

    [Fact]
    public void An_h265_trailing_frame_is_not_a_keyframe()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedVps265, DescribedSps265, DescribedPps265);

        BuiltAccessUnit built = Build(builder, 1000, Trail265);

        Assert.False(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(Trail265), built.Unit.Data.ToArray());
    }

    [Theory]
    [InlineData(16)] // BLA_W_LP
    [InlineData(19)] // IDR_W_RADL
    [InlineData(20)] // IDR_N_LP
    [InlineData(21)] // CRA
    public void Every_h265_random_access_type_is_a_keyframe(int nalType)
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedVps265, DescribedSps265, DescribedPps265);
        byte[] slice = [(byte)(nalType << 1), 0x01, 0x55];

        BuiltAccessUnit built = Build(builder, 1000, slice);

        Assert.True(built.Unit.IsKeyframe);
        Assert.Equal(AnnexB(DescribedVps265, DescribedSps265, DescribedPps265, slice), built.Unit.Data.ToArray());
    }

    [Fact]
    public void An_h265_keyframe_missing_only_the_vps_gets_only_the_vps()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedVps265, DescribedSps265, DescribedPps265);

        BuiltAccessUnit built = Build(builder, 1000, Sps265, Pps265, Idr265);

        Assert.Equal(AnnexB(DescribedVps265, Sps265, Pps265, Idr265), built.Unit.Data.ToArray());
    }

    [Fact]
    public void A_described_sei_message_is_not_treated_as_a_parameter_set()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedVps265, DescribedSps265, DescribedPps265, Sei265);

        BuiltAccessUnit built = Build(builder, 1000, Idr265);

        Assert.Equal(AnnexB(DescribedVps265, DescribedSps265, DescribedPps265, Idr265), built.Unit.Data.ToArray());
    }

    [Fact]
    public void An_h265_keyframe_with_an_incomplete_set_is_flagged()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H265, DescribedSps265, DescribedPps265);

        BuiltAccessUnit built = Build(builder, 1000, Idr265);

        Assert.True(built.MissingParameterSets);
    }

    [Fact]
    public void The_data_is_a_copy_that_survives_the_input_buffer()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);
        byte[] pooled = [.. NonIdr];

        BuiltAccessUnit built = Build(builder, 1000, pooled);
        Array.Clear(pooled);

        Assert.Equal(AnnexB(NonIdr), built.Unit.Data.ToArray());
    }

    [Fact]
    public void Frame_times_follow_the_raw_rtp_timestamps()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        BuiltAccessUnit first = Build(builder, 4_000_000_000, Sps, Pps, Idr);
        _time.Advance(TimeSpan.FromMilliseconds(55)); // late on the network; the timeline must not care
        BuiltAccessUnit second = Build(builder, 4_000_003_600, NonIdr);

        Assert.Equal(MediaTime.FromUtc(Start), first.Unit.Time);
        Assert.Equal(TimeSpan.FromMilliseconds(40), second.Unit.Time.Since(first.Unit.Time));
        Assert.False(second.Sample.Jumped);
    }

    [Fact]
    public void A_32_bit_rtp_wrap_between_frames_keeps_time_moving_forward()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);

        BuiltAccessUnit first = Build(builder, uint.MaxValue - 1_799, NonIdr);
        BuiltAccessUnit second = Build(builder, 1_800, NonIdr);

        Assert.Equal(3_600, second.Unit.Time.Ticks - first.Unit.Time.Ticks);
    }

    [Fact]
    public void A_parameter_set_unit_does_not_touch_the_timeline()
    {
        VideoAccessUnitBuilder builder = NewBuilder(VideoCodec.H264);
        _time.Advance(TimeSpan.FromSeconds(2));

        builder.Build([Sps, Pps], 500);
        _time.Advance(TimeSpan.FromSeconds(1));
        BuiltAccessUnit built = Build(builder, 500, Idr);

        // The first real frame anchors the timeline, three seconds in.
        Assert.Equal(MediaTime.FromUtc(Start.AddSeconds(3)), built.Unit.Time);
    }

    /// <summary>What a session does when it starts: restart the stream's timelines, then build on them.</summary>
    private static VideoAccessUnitBuilder NewSession(RtspStreamTimelines timelines)
    {
        timelines.Restart();
        return new VideoAccessUnitBuilder(VideoCodec.H264, timelines.Video);
    }

    [Fact]
    public void A_new_session_with_unrelated_rtp_timestamps_continues_the_same_timeline_forward()
    {
        var timelines = new RtspStreamTimelines(new UnifiedClock(_time));
        VideoAccessUnitBuilder firstSession = NewSession(timelines);
        BuiltAccessUnit first = Build(firstSession, 900_000, Sps, Pps, Idr);
        BuiltAccessUnit lastBefore = Build(firstSession, 903_600, NonIdr);

        // The camera drops, the watchdog fires, the receiver reconnects three seconds later.
        _time.Advance(TimeSpan.FromSeconds(3));
        VideoAccessUnitBuilder secondSession = NewSession(timelines);
        BuiltAccessUnit firstAfter = Build(secondSession, 3_123_456_789, Sps, Pps, Idr);
        BuiltAccessUnit secondAfter = Build(secondSession, 3_123_456_789 + 3_600, NonIdr);

        Assert.False(first.Sample.Jumped);
        Assert.True(firstAfter.Sample.Jumped);
        Assert.True(firstAfter.Unit.Time > lastBefore.Unit.Time);
        Assert.Equal(MediaTime.FromUtc(Start.AddSeconds(3)), firstAfter.Unit.Time);
        Assert.Equal(TimeSpan.FromMilliseconds(40), secondAfter.Unit.Time.Since(firstAfter.Unit.Time));
    }

    [Fact]
    public void A_new_session_that_restarts_rtp_timestamps_at_zero_does_not_go_back_in_time()
    {
        var timelines = new RtspStreamTimelines(new UnifiedClock(_time));
        VideoAccessUnitBuilder firstSession = NewSession(timelines);
        Build(firstSession, 50_000_000, Sps, Pps, Idr);
        _time.Advance(TimeSpan.FromSeconds(4));
        BuiltAccessUnit lastBefore = Build(firstSession, 50_000_000 + (4 * 90_000), NonIdr);

        _time.Advance(TimeSpan.FromSeconds(2));
        VideoAccessUnitBuilder secondSession = NewSession(timelines);
        BuiltAccessUnit firstAfter = Build(secondSession, 0, Sps, Pps, Idr);

        Assert.True(firstAfter.Unit.Time > lastBefore.Unit.Time);
        Assert.Equal(MediaTime.FromUtc(Start.AddSeconds(6)), firstAfter.Unit.Time);
    }

    [Fact]
    public void A_new_session_whose_first_timestamp_lands_just_under_the_old_one_does_not_go_back_in_time()
    {
        var timelines = new RtspStreamTimelines(new UnifiedClock(_time));
        VideoAccessUnitBuilder firstSession = NewSession(timelines);
        BuiltAccessUnit lastBefore = Build(firstSession, 900_000, Sps, Pps, Idr);

        // Half a second under the last timestamp: inside the window where the timeline takes a
        // frame for a reordered one and maps it earlier. A new session must not be read that way.
        _time.Advance(TimeSpan.FromSeconds(3));
        VideoAccessUnitBuilder secondSession = NewSession(timelines);
        BuiltAccessUnit firstAfter = Build(secondSession, 900_000 - 45_000, Sps, Pps, Idr);

        Assert.True(firstAfter.Unit.Time > lastBefore.Unit.Time);
        Assert.Equal(MediaTime.FromUtc(Start.AddSeconds(3)), firstAfter.Unit.Time);
    }

    [Fact]
    public void A_new_session_is_anchored_to_the_clock_even_when_its_timestamps_look_like_a_continuation()
    {
        var timelines = new RtspStreamTimelines(new UnifiedClock(_time));
        VideoAccessUnitBuilder firstSession = NewSession(timelines);
        Build(firstSession, 900_000, Sps, Pps, Idr);

        // Thirty seconds later the first timestamp is two seconds on: close enough to pass for the
        // same stream, which would put the new frames 28 seconds in the past.
        _time.Advance(TimeSpan.FromSeconds(30));
        VideoAccessUnitBuilder secondSession = NewSession(timelines);
        BuiltAccessUnit firstAfter = Build(secondSession, 900_000 + (2 * 90_000), Sps, Pps, Idr);

        Assert.True(firstAfter.Sample.Jumped);
        Assert.Equal(MediaTime.FromUtc(Start.AddSeconds(30)), firstAfter.Unit.Time);
    }

    [Fact]
    public void A_new_session_restarts_the_audio_timelines_too()
    {
        var timelines = new RtspStreamTimelines(new UnifiedClock(_time));
        timelines.Restart();
        timelines.Video.Map(1_000);
        MediaTime lastAudio = timelines.Audio(8_000).Map(160_000).Time;

        _time.Advance(TimeSpan.FromSeconds(3));
        timelines.Restart();
        TimelineSample audio = timelines.Audio(8_000).Map(160_000 - 4_000);

        Assert.Same(timelines.Audio(8_000), timelines.Audio(8_000));
        Assert.True(audio.Jumped);
        Assert.True(audio.Time > lastAudio);
        Assert.Equal(MediaTime.FromUtc(Start.AddSeconds(3)), audio.Time);
    }

    [Fact]
    public void Only_the_audio_timeline_of_the_current_clock_rate_is_kept()
    {
        var timelines = new RtspStreamTimelines(new UnifiedClock(_time));
        StreamTimeline first = timelines.Audio(8_000);
        MediaTime last = first.Map(160_000).Time;

        // The camera's audio was changed from G.711 to AAC and back: each change starts a new
        // timeline, so a camera that keeps changing its clock rate cannot pile them up.
        _time.Advance(TimeSpan.FromSeconds(1));
        StreamTimeline other = timelines.Audio(16_000);
        StreamTimeline back = timelines.Audio(8_000);

        Assert.NotSame(first, other);
        Assert.NotSame(first, back);
        Assert.Same(back, timelines.Audio(8_000));
        Assert.True(back.Map(0).Time > last);
    }
}
