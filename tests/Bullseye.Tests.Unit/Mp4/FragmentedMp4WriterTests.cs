using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Mp4.TestStreams;

namespace Bullseye.Tests.Unit.Mp4;

public class FragmentedMp4WriterTests
{
    private const int Frame = 3_600; // 25 fps in 90 kHz ticks

    public static TheoryData<VideoCodec> Codecs => new() { VideoCodec.H264, VideoCodec.H265 };

    private static byte[] Key(VideoCodec codec) => codec == VideoCodec.H264 ? Keyframe264() : Keyframe265();

    private static byte[] Delta(VideoCodec codec) => codec == VideoCodec.H264 ? Delta264() : Delta265();

    private static FragmentedMp4Writer NewWriter(VideoCodec codec) =>
        new(CodecConfiguration.FromAnnexB(codec, Key(codec)));

    /// <summary>Access units at start + i * step ticks, the first one a keyframe.</summary>
    private static List<AccessUnit> Units(VideoCodec codec, long start, int count, int step = Frame) =>
    [
        .. Enumerable.Range(0, count).Select(i => new AccessUnit(new MediaTime(start + (i * (long)step)), i == 0, i == 0 ? Key(codec) : Delta(codec))),
    ];

    private static FragmentScan Scan(FragmentedMp4Writer writer, params ReadOnlyMemory<byte>[] fragments)
    {
        var file = new MemoryStream();
        file.Write(writer.CreateInitSegment().Span);
        foreach (ReadOnlyMemory<byte> fragment in fragments)
        {
            file.Write(fragment.Span);
        }

        file.Position = 0;
        return FragmentReader.Read(file);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Writes_an_init_segment_the_reader_finds_a_90kHz_track_in(VideoCodec codec)
    {
        FragmentScan scan = Scan(NewWriter(codec));

        Assert.Equal(90_000u, scan.Timescales[1]);
        Assert.False(scan.Truncated);
    }

    [Theory]
    [InlineData(VideoCodec.H264, "avc1", "avcC")]
    [InlineData(VideoCodec.H265, "hvc1", "hvcC")]
    public void Puts_the_sample_entry_and_the_configuration_record_in_the_init_segment(VideoCodec codec, string entry, string record)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        byte[] init = writer.CreateInitSegment().ToArray();
        string text = Encoding.Latin1.GetString(init);

        Assert.StartsWith("ftyp", text[4..]);
        Assert.Contains("moov", text);
        Assert.Contains("mvex", text);
        Assert.Contains("trex", text);
        Assert.Contains(entry, text);
        Assert.Contains(record, text);
        Assert.NotEqual(-1, init.AsSpan().IndexOf(writer.Configuration.ConfigurationRecord.Span));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Writes_fragments_with_the_expected_base_decode_times_durations_and_sample_counts(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        long start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 12, 8, 0, 0, TimeSpan.Zero)).Ticks;

        ReadOnlyMemory<byte> first = writer.WriteFragment(Units(codec, start, 25), new MediaTime(start + (25 * Frame)));
        ReadOnlyMemory<byte> second = writer.WriteFragment(Units(codec, start + (25 * Frame), 25), new MediaTime(start + (50 * Frame)));
        ReadOnlyMemory<byte> third = writer.WriteFragment(Units(codec, start + (50 * Frame), 10));

        Assert.Equal(
            [new Fragment(1, 0, 90_000, 25), new Fragment(1, 90_000, 90_000, 25), new Fragment(1, 180_000, 36_000, 10)],
            Scan(writer, first, second, third).Fragments);
    }

    [Fact]
    public void Takes_the_last_sample_duration_from_the_start_of_the_next_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        ReadOnlyMemory<byte> fragment = writer.WriteFragment(Units(VideoCodec.H264, 1_000, 3), new MediaTime(1_000 + 12_000));

        Assert.Equal([new Fragment(1, 0, 12_000, 3)], Scan(writer, fragment).Fragments);
    }

    [Fact]
    public void Repeats_the_previous_sample_duration_for_the_last_sample_when_the_next_start_is_unknown()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = Units(VideoCodec.H264, 0, 3);

        var inspected = FragmentInspector.Read(writer.WriteFragment(units));

        Assert.Equal([3_600u, 3_600u, 3_600u], inspected.Samples.Select(sample => sample.Duration));
    }

    [Fact]
    public void Uses_the_last_known_duration_for_a_single_sample_fragment_without_a_next_start()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        writer.WriteFragment(Units(VideoCodec.H264, 0, 2, step: 3_000));

        var inspected = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 6_000, 1)));

        Assert.Equal(3_000u, inspected.Samples[0].Duration);
    }

    [Fact]
    public void Rejects_a_single_sample_first_fragment_without_a_next_start_because_it_has_no_duration()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(Units(VideoCodec.H264, 0, 1)));
    }

    [Fact]
    public void Shows_a_timeline_jump_as_a_jump_in_the_base_decode_time()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        ReadOnlyMemory<byte> before = writer.WriteFragment(Units(VideoCodec.H264, 0, 25), new MediaTime(25 * Frame));
        long afterStart = (25 * Frame) + (5 * 90_000); // five seconds missing
        ReadOnlyMemory<byte> after = writer.WriteFragment(Units(VideoCodec.H264, afterStart, 25));

        Fragment[] fragments = [.. Scan(writer, before, after).Fragments];

        Assert.Equal(90_000, fragments[0].BaseDecodeTime + fragments[0].Duration);
        Assert.Equal(90_000 + (5 * 90_000), fragments[1].BaseDecodeTime);
    }

    [Fact]
    public void Shows_a_jump_when_the_caller_ends_a_fragment_early_and_the_next_one_starts_late()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        // The caller knows the stream stopped after one second, so it passes no next start for the last sample.
        ReadOnlyMemory<byte> before = writer.WriteFragment(Units(VideoCodec.H264, 0, 25));
        ReadOnlyMemory<byte> after = writer.WriteFragment(Units(VideoCodec.H264, 10 * 90_000, 25));

        Fragment[] fragments = [.. Scan(writer, before, after).Fragments];

        Assert.Equal(90_000, fragments[0].Duration);
        Assert.Equal(10 * 90_000, fragments[1].BaseDecodeTime);
    }

    [Fact]
    public void Shows_a_backward_step_as_a_base_decode_time_before_the_end_of_the_previous_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        ReadOnlyMemory<byte> before = writer.WriteFragment(Units(VideoCodec.H264, 0, 25), new MediaTime(25 * Frame));
        ReadOnlyMemory<byte> after = writer.WriteFragment(Units(VideoCodec.H264, 10 * Frame, 25));

        Fragment[] fragments = [.. Scan(writer, before, after).Fragments];

        Assert.Equal(10 * Frame, fragments[1].BaseDecodeTime);
        Assert.True(fragments[1].BaseDecodeTime < fragments[0].BaseDecodeTime + fragments[0].Duration);
    }

    [Fact]
    public void Rejects_a_fragment_that_starts_before_the_first_sample_ever_written()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        writer.WriteFragment(Units(VideoCodec.H264, 100_000, 25));

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(Units(VideoCodec.H264, 50_000, 25)));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Rejects_a_fragment_that_does_not_start_with_a_keyframe(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), false, Delta(codec)), new AccessUnit(new MediaTime(Frame), false, Delta(codec))];

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(units));
    }

    [Fact]
    public void Rejects_a_fragment_whose_first_unit_is_flagged_as_a_keyframe_but_has_no_keyframe_slice()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), true, Delta264())];

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(units, new MediaTime(Frame)));
    }

    [Fact]
    public void Rejects_an_empty_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        Assert.Throws<ArgumentException>(() => writer.WriteFragment([]));
    }

    [Fact]
    public void Rejects_an_access_unit_without_any_nal_unit()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), true, Key(VideoCodec.H264)), new AccessUnit(new MediaTime(Frame), false, new byte[] { 1, 2, 3 })];

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(units));
    }

    [Fact]
    public void Rejects_times_that_do_not_increase_inside_a_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = Units(VideoCodec.H264, 0, 3);
        units[2] = units[2] with { Time = units[1].Time };

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(units));
    }

    [Fact]
    public void Rejects_a_next_fragment_start_that_is_not_after_the_last_sample()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(Units(VideoCodec.H264, 0, 3), new MediaTime(2 * Frame)));
    }

    [Fact]
    public void Leaves_no_trace_of_a_rejected_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        Assert.Throws<ArgumentException>(() => writer.WriteFragment([new AccessUnit(new MediaTime(500_000), false, Delta264())]));

        var inspected = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 700_000, 2)));

        Assert.Equal(1u, inspected.Sequence);
        Assert.Equal(0ul, inspected.BaseDecodeTime);
    }

    [Fact]
    public void Numbers_fragments_in_sequence()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        var first = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 0, 2), new MediaTime(2 * Frame)));
        var second = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 2 * Frame, 2)));

        Assert.Equal([1u, 2u], [first.Sequence, second.Sequence]);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void Sets_the_sync_sample_flag_only_on_keyframes(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        List<AccessUnit> units = Units(codec, 0, 4);
        units[3] = units[3] with { IsKeyframe = true, Data = Key(codec) };

        var inspected = FragmentInspector.Read(writer.WriteFragment(units));

        Assert.Equal([0x02000000u, 0x01010000u, 0x01010000u, 0x02000000u], inspected.Samples.Select(sample => sample.Flags));
    }

    [Fact]
    public void Writes_length_prefixed_nal_units_and_leaves_out_parameter_sets_already_in_the_init_segment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        byte[] slice = Slice264(idr: true, size: 40);

        var inspected = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 0, 2), new MediaTime(2 * Frame)));

        Assert.Equal([4u + (uint)slice.Length, 4u + (uint)Slice264(false).Length], inspected.Samples.Select(sample => sample.Size));
        Assert.Equal([0, 0, 0, (byte)slice.Length, .. slice], inspected.SampleBytes(0));
    }

    [Fact]
    public void Keeps_every_other_nal_unit_of_an_access_unit_in_order()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H265);
        byte[] sei = [0x4E, 0x01, 0xAA, 0xBB];
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), true, AnnexB(Vps265, Sps265, Pps265, sei, Slice265(true, 10)))];

        var inspected = FragmentInspector.Read(writer.WriteFragment(units, new MediaTime(Frame)));

        byte[] slice = Slice265(true, 10);
        Assert.Equal([0, 0, 0, 4, .. sei, 0, 0, 0, (byte)slice.Length, .. slice], inspected.SampleBytes(0));
    }

    [Fact]
    public void Points_the_data_offset_at_the_first_byte_of_the_mdat_payload()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        var inspected = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 0, 3), new MediaTime(3 * Frame)));

        Assert.Equal(inspected.MoofSize + 8, inspected.DataOffset);
    }

    [Fact]
    public void Returns_buffers_that_later_calls_do_not_overwrite()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        ReadOnlyMemory<byte> first = writer.WriteFragment(Units(VideoCodec.H264, 0, 2), new MediaTime(2 * Frame));
        byte[] copy = first.ToArray();

        writer.WriteFragment(Units(VideoCodec.H264, 2 * Frame, 5));
        writer.CreateInitSegment();

        Assert.Equal(copy, first.ToArray());
    }

    [Fact]
    public void Accepts_repeated_parameter_sets_that_match_the_init_segment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        var inspected = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 0, 1), new MediaTime(Frame)));

        Assert.Single(inspected.Samples);
    }

    [Fact]
    public void Reports_a_change_of_sps_instead_of_writing_samples_the_init_segment_cannot_decode()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), true, AnnexB(OtherSps264, OtherPps264, Slice264(true)))];

        var exception = Assert.Throws<CodecConfigurationChangedException>(() => writer.WriteFragment(units, new MediaTime(Frame)));

        Assert.Equal((320, 240), (exception.NewConfiguration!.Width, exception.NewConfiguration.Height));
    }

    [Fact]
    public void Reports_a_change_of_sps_that_arrives_in_the_middle_of_a_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = Units(VideoCodec.H264, 0, 3);
        units[2] = units[2] with { Data = AnnexB(OtherSps264, Slice264(false)) };

        var exception = Assert.Throws<CodecConfigurationChangedException>(() => writer.WriteFragment(units));

        Assert.Null(exception.NewConfiguration);
    }

    [Fact]
    public void Reports_a_change_of_pps_alone()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), true, AnnexB(Sps264, OtherPps264, Slice264(true)))];

        Assert.Throws<CodecConfigurationChangedException>(() => writer.WriteFragment(units, new MediaTime(Frame)));
    }

    [Fact]
    public void Reports_a_change_of_h265_vps_sps_or_pps()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H265);
        byte[] changed = [.. Pps265[..^1], (byte)(Pps265[^1] ^ 0x10)];
        List<AccessUnit> units = [new AccessUnit(new MediaTime(0), true, AnnexB(Vps265, Sps265, changed, Slice265(true)))];

        Assert.Throws<CodecConfigurationChangedException>(() => writer.WriteFragment(units, new MediaTime(Frame)));
    }

    [Fact]
    public void Takes_the_new_configuration_into_a_new_writer_with_its_own_timeline()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = [new AccessUnit(new MediaTime(900_000), true, AnnexB(OtherSps264, OtherPps264, Slice264(true)))];
        var exception = Assert.Throws<CodecConfigurationChangedException>(() => writer.WriteFragment(units, new MediaTime(903_600)));

        var next = new FragmentedMp4Writer(exception.NewConfiguration!);

        Assert.Equal("avc1.42C01E", next.Configuration.CodecString);
        Assert.Equal(0ul, FragmentInspector.Read(next.WriteFragment(units, new MediaTime(903_600))).BaseDecodeTime);
    }

    [Fact]
    public void Rejects_a_step_of_31_seconds_inside_a_fragment_naming_both_timestamps_and_leaves_the_writer_unchanged()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = Units(VideoCodec.H264, 1_000, 3);
        long late = units[1].Time.Ticks + (31 * 90_000);
        units[2] = units[2] with { Time = new MediaTime(late) };

        var exception = Assert.Throws<ArgumentException>(() => writer.WriteFragment(units));

        Assert.Contains((units[1].Time.Ticks).ToString(System.Globalization.CultureInfo.InvariantCulture), exception.Message);
        Assert.Contains(late.ToString(System.Globalization.CultureInfo.InvariantCulture), exception.Message);
        var next = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 500_000, 2)));
        Assert.Equal((1u, 0ul), (next.Sequence, next.BaseDecodeTime));
    }

    [Fact]
    public void Accepts_a_step_of_16_seconds_inside_a_fragment()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = Units(VideoCodec.H264, 0, 3, step: 16 * 90_000);

        var inspected = FragmentInspector.Read(writer.WriteFragment(units));

        Assert.Equal(16u * 90_000, inspected.Samples[0].Duration);
    }

    [Fact]
    public void Honours_a_custom_maximum_sample_duration()
    {
        var writer = new FragmentedMp4Writer(CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(VideoCodec.H264)), TimeSpan.FromSeconds(2));

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(Units(VideoCodec.H264, 0, 2, step: 3 * 90_000)));
        var inspected = FragmentInspector.Read(writer.WriteFragment(Units(VideoCodec.H264, 0, 2, step: 90_000)));
        Assert.Equal(90_000u, inspected.Samples[0].Duration);
    }

    [Fact]
    public void Applies_the_maximum_sample_duration_to_the_last_sample_when_the_next_start_is_given()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);

        Assert.Throws<ArgumentException>(() => writer.WriteFragment(Units(VideoCodec.H264, 0, 2), new MediaTime(Frame + (31 * 90_000))));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Rejects_a_maximum_sample_duration_that_is_not_positive(int seconds)
    {
        CodecConfiguration configuration = CodecConfiguration.FromAnnexB(VideoCodec.H264, Key(VideoCodec.H264));

        Assert.ThrowsAny<ArgumentException>(() => new FragmentedMp4Writer(configuration, TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Derives_the_sync_flag_from_the_nal_units_not_from_the_callers_flag()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        List<AccessUnit> units = Units(VideoCodec.H264, 0, 3);
        units[1] = units[1] with { IsKeyframe = true }; // flagged, but only a non-IDR slice
        units[2] = units[2] with { IsKeyframe = false, Data = Key(VideoCodec.H264) }; // not flagged, but an IDR slice

        var inspected = FragmentInspector.Read(writer.WriteFragment(units));

        Assert.Equal([0x02000000u, 0x01010000u, 0x02000000u], inspected.Samples.Select(sample => sample.Flags));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void The_end_of_the_last_fragment_is_reported_on_the_timeline(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        Assert.Null(writer.End);

        writer.WriteFragment(Units(codec, 1_000_000, 25), new MediaTime(1_000_000 + (25L * Frame)));
        Assert.Equal(new MediaTime(1_000_000 + (25L * Frame)), writer.End);

        // Nothing follows: the last sample repeats the duration before it.
        writer.WriteFragment(Units(codec, 1_000_000 + (25L * Frame), 10));
        Assert.Equal(new MediaTime(1_000_000 + (35L * Frame)), writer.End);
    }

    [Fact]
    public void A_fragment_that_is_refused_leaves_the_end_where_it_was()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        writer.WriteFragment(Units(VideoCodec.H264, 0, 25));
        MediaTime? before = writer.End;

        Assert.Throws<ArgumentException>(() => writer.WriteFragment([]));

        Assert.Equal(before, writer.End);
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_fragment_may_start_with_a_delta_frame_when_the_caller_allows_it(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        ReadOnlyMemory<byte> first = writer.WriteFragment(Units(codec, 0, 1), new MediaTime(Frame));
        var delta = new AccessUnit(new MediaTime(Frame), false, Delta(codec));

        ReadOnlyMemory<byte> second = writer.WriteFragment([delta], new MediaTime(2L * Frame), allowDeltaStart: true);

        FragmentScan scan = Scan(writer, first, second);
        Assert.Equal([new Fragment(1, 0, Frame, 1), new Fragment(1, Frame, Frame, 1)], scan.Fragments);
        Assert.Equal(new MediaTime(2L * Frame), writer.End);
    }

    [Fact]
    public void A_delta_start_is_refused_without_permission_and_always_for_a_writers_first_fragment()
    {
        var delta = new AccessUnit(new MediaTime(Frame), false, Delta(VideoCodec.H264));
        FragmentedMp4Writer started = NewWriter(VideoCodec.H264);
        started.WriteFragment(Units(VideoCodec.H264, 0, 1), new MediaTime(Frame));

        Assert.Throws<ArgumentException>(() => started.WriteFragment([delta], new MediaTime(2L * Frame)));
        Assert.Throws<ArgumentException>(() => NewWriter(VideoCodec.H264).WriteFragment([delta], new MediaTime(2L * Frame), allowDeltaStart: true));
    }
}
