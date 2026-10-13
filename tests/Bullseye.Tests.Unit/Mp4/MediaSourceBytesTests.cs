using System.Buffers.Binary;
using System.Text;
using Bullseye.Media.Domain;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Mp4.TestStreams;

namespace Bullseye.Tests.Unit.Mp4;

/// <summary>
/// What a browser's Media Source Extensions demand of fragmented MP4, box by box, read back with
/// a reader that is not the production one. The demands are those of the ISO BMFF byte stream
/// format of Media Source Extensions: an init segment whose <c>moov</c> holds an <c>mvex</c> and
/// no samples, and media segments whose <c>moof</c> addresses its data relative to itself and
/// carries a <c>tfdt</c>. A file on disk and a live stream of one fragment per frame must both
/// meet them.
/// </summary>
public class MediaSourceBytesTests
{
    private const int Frame = 3_600;
    private const uint Sync = 0x02000000; // sample_depends_on 2: depends on no other sample
    private const uint NotSync = 0x01010000; // sample_depends_on 1, sample_is_non_sync_sample

    public static TheoryData<VideoCodec> Codecs => new() { VideoCodec.H264, VideoCodec.H265 };

    private static byte[] Key(VideoCodec codec) => codec == VideoCodec.H264 ? Keyframe264() : Keyframe265();

    private static byte[] Delta(VideoCodec codec, int size = 40) => codec == VideoCodec.H264 ? Delta264(size) : Delta265(size);

    private static FragmentedMp4Writer NewWriter(VideoCodec codec) => new(CodecConfiguration.FromAnnexB(codec, Key(codec)));

    [Theory]
    [MemberData(nameof(Codecs))]
    public void The_init_segment_is_an_ftyp_and_a_moov_with_one_video_track_no_samples_and_an_mvex(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        string entry = codec == VideoCodec.H264 ? "avc1" : "hvc1";

        IReadOnlyList<Mp4Box> top = Mp4Box.Parse(writer.CreateInitSegment().Span);

        Assert.Equal(["ftyp", "moov"], top.Select(box => box.Type));
        Assert.Equal("isom", Encoding.ASCII.GetString(top[0].Body, 0, 4));
        Assert.Equal(["isom", "iso6", entry, "mp41"], Enumerable.Range(0, (top[0].Body.Length - 8) / 4).Select(i => Encoding.ASCII.GetString(top[0].Body, 8 + (4 * i), 4)));

        Mp4Box moov = top[1];
        Assert.Equal(["mvhd", "trak", "mvex"], moov.Children().Select(box => box.Type));
        Mp4Box mvhd = moov.Child("mvhd");
        Assert.Equal((0, 100), (mvhd.Version, mvhd.Body.Length));
        Assert.Equal(0u, mvhd.U32(16)); // duration: not known, the fragments carry it
        Assert.Equal(2u, mvhd.U32(96)); // next track id

        Mp4Box tkhd = moov.Descendant("trak", "tkhd");
        Assert.Equal((0, 3u, 84), (tkhd.Version, tkhd.Flags, tkhd.Body.Length)); // enabled and in the movie
        Assert.Equal(1u, tkhd.U32(12)); // track id
        Assert.Equal(0u, tkhd.U32(20)); // duration
        Assert.Equal(((uint)writer.Configuration.Width << 16, (uint)writer.Configuration.Height << 16), (tkhd.U32(76), tkhd.U32(80)));

        Mp4Box mdia = moov.Descendant("trak", "mdia");
        Assert.Equal(["mdhd", "hdlr", "minf"], mdia.Children().Select(box => box.Type));
        Assert.Equal((90_000u, 0u), (mdia.Child("mdhd").U32(12), mdia.Child("mdhd").U32(16)));
        Assert.Equal("vide", Encoding.ASCII.GetString(mdia.Child("hdlr").Body, 8, 4));

        // The media data is in the same file: one data reference, self-contained.
        Mp4Box dref = mdia.Descendant("minf", "dinf", "dref");
        Assert.Equal(1u, dref.U32(4));
        Assert.Equal(("url ", 1u), (dref.Child("url ", skip: 8).Type, dref.Child("url ", skip: 8).Flags));

        Mp4Box stbl = mdia.Descendant("minf", "stbl");
        Assert.Equal(["stsd", "stts", "stsc", "stco", "stsz"], stbl.Children().Select(box => box.Type));
        Mp4Box stsd = stbl.Child("stsd");
        Assert.Equal(1u, stsd.U32(4));
        Mp4Box sampleEntry = Assert.Single(stsd.Children(skip: 8));
        Assert.Equal(entry, sampleEntry.Type);
        Assert.Equal(1, BinaryPrimitives.ReadUInt16BigEndian(sampleEntry.Body.AsSpan(6))); // data reference index
        Assert.Equal(
            (writer.Configuration.Width, writer.Configuration.Height),
            (BinaryPrimitives.ReadUInt16BigEndian(sampleEntry.Body.AsSpan(24)), BinaryPrimitives.ReadUInt16BigEndian(sampleEntry.Body.AsSpan(26))));
        Mp4Box record = Assert.Single(sampleEntry.Children(skip: 78));
        Assert.Equal(codec == VideoCodec.H264 ? "avcC" : "hvcC", record.Type);
        Assert.Equal(writer.Configuration.ConfigurationRecord.ToArray(), record.Body);

        // A moov that holds samples is not an init segment.
        Assert.Equal((0u, 0u, 0u), (stbl.Child("stts").U32(4), stbl.Child("stsc").U32(4), stbl.Child("stco").U32(4)));
        Assert.Equal((0u, 0u), (stbl.Child("stsz").U32(4), stbl.Child("stsz").U32(8)));

        // mvex says the movie is fragmented; trex names the track and its sample description.
        Mp4Box trex = Assert.Single(moov.Child("mvex").Children());
        Assert.Equal(("trex", 24), (trex.Type, trex.Body.Length));
        Assert.Equal([0u, 1u, 1u, 0u, 0u, 0u], Enumerable.Range(0, 6).Select(i => trex.U32(4 * i)));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_fragment_is_a_moof_that_addresses_its_own_mdat_and_states_every_sample(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        long start = 77_000_000;
        List<AccessUnit> units =
        [
            new(new MediaTime(start), true, Key(codec)),
            new(new MediaTime(start + 3_500), false, Delta(codec, 11)),
            new(new MediaTime(start + 7_300), false, Delta(codec, 300)),
        ];
        writer.WriteFragment([new AccessUnit(new MediaTime(start - 9_000), true, Key(codec))], new MediaTime(start));

        Parts parts = Parts.Of(writer.WriteFragment(units, new MediaTime(start + 10_800)));

        Assert.Equal(2u, parts.Sequence);

        // tfhd: track 1, default-base-is-moof and nothing else: no base data offset, no defaults.
        Assert.Equal((0, 0x020000u, 8), (parts.Tfhd.Version, parts.Tfhd.Flags, parts.Tfhd.Body.Length));
        Assert.Equal(1u, parts.Tfhd.U32(4));

        // tfdt: 64-bit decode time of the first sample, counted from the writer's first sample.
        Assert.Equal((1, 0u, 12), (parts.Tfdt.Version, parts.Tfdt.Flags, parts.Tfdt.Body.Length));
        Assert.Equal(9_000ul, parts.Tfdt.U64(4));

        // trun: data offset, and duration, size and flags for every sample; no composition offsets.
        Assert.Equal((0, 0x000701u, 12 + (12 * 3)), (parts.Trun.Version, parts.Trun.Flags, parts.Trun.Body.Length));
        Assert.Equal(parts.Moof.Size + 8, parts.DataOffset);
        Assert.Equal([3_500u, 3_800u, 3_500u], parts.Samples.Select(sample => sample.Duration));
        Assert.Equal([Sync, NotSync, NotSync], parts.Samples.Select(sample => sample.Flags));

        // The samples fill the mdat exactly, each one the frame's NAL units behind 4-byte lengths
        // and without the parameter sets the init segment holds.
        Assert.Equal(parts.Mdat.Body.Length, parts.Samples.Sum(sample => (long)sample.Size));
        Assert.Equal(units.Select(unit => Slices(codec, unit)), Enumerable.Range(0, 3).Select(parts.NalUnitsOf));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_live_stream_of_one_fragment_per_frame_is_numbered_gapless_and_flags_only_keyframes_as_sync(VideoCodec codec)
    {
        // Two groups of five frames, at frame times that are not even, the way a camera sends them.
        long start = MediaTime.FromUtc(new DateTimeOffset(2026, 10, 13, 8, 0, 0, TimeSpan.Zero)).Ticks;
        long[] times = [.. Enumerable.Range(0, 10).Select(i => start + (i * (long)Frame) + ((i * 37) % 90))];
        List<AccessUnit> frames = [.. times.Select((time, i) => new AccessUnit(new MediaTime(time), i % 5 == 0, i % 5 == 0 ? Key(codec) : Delta(codec, 20 + i)))];
        FragmentedMp4Writer writer = NewWriter(codec);
        using var stream = new MemoryStream();
        stream.Write(writer.CreateInitSegment().Span);

        var parts = new List<Parts>();
        for (int i = 0; i < frames.Count; i++)
        {
            // Live view holds a frame until the next one arrives, so it knows where the frame ends.
            MediaTime? next = i + 1 < frames.Count ? frames[i + 1].Time : null;
            ReadOnlyMemory<byte> fragment = writer.WriteFragment([frames[i]], next, allowDeltaStart: true);
            stream.Write(fragment.Span);
            parts.Add(Parts.Of(fragment));
            Assert.Equal(new MediaTime(times[i] + parts[i].Samples[0].Duration), writer.End);
        }

        Assert.Equal(Enumerable.Range(1, 10).Select(i => (uint)i), parts.Select(part => part.Sequence));
        Assert.All(parts, part => Assert.Single(part.Samples));
        Assert.Equal(times.Select(time => (ulong)(time - start)), parts.Select(part => part.Tfdt.U64(4)));
        Assert.Equal(
            [Sync, NotSync, NotSync, NotSync, NotSync, Sync, NotSync, NotSync, NotSync, NotSync],
            parts.Select(part => part.Samples[0].Flags));

        // Each fragment ends where the next begins; the last repeats the duration before it.
        for (int i = 0; i + 1 < parts.Count; i++)
        {
            Assert.Equal(parts[i + 1].Tfdt.U64(4), parts[i].Tfdt.U64(4) + parts[i].Samples[0].Duration);
        }

        Assert.Equal(parts[^2].Samples[0].Duration, parts[^1].Samples[0].Duration);
        Assert.All(parts, part => Assert.NotEqual(0u, part.Samples[0].Duration));
        Assert.All(parts, part => Assert.Equal(part.Moof.Size + 8, part.DataOffset));
        Assert.Equal(frames.Select(frame => Slices(codec, frame)), parts.Select(part => part.NalUnitsOf(0)));

        // The production reader, which the index is rebuilt with, sees the same ten fragments.
        stream.Position = 0;
        FragmentScan scan = FragmentReader.Read(stream);
        Assert.False(scan.Truncated);
        Assert.Equal(times.Select(time => time - start), scan.Fragments.Select(fragment => fragment.BaseDecodeTime));
        Assert.Equal(10, scan.Fragments.Sum(fragment => fragment.SampleCount));
    }

    [Theory]
    [MemberData(nameof(Codecs))]
    public void A_fragment_that_starts_with_a_delta_frame_flags_it_as_not_sync_and_a_keyframe_inside_it_as_sync(VideoCodec codec)
    {
        FragmentedMp4Writer writer = NewWriter(codec);
        writer.WriteFragment([new AccessUnit(new MediaTime(0), true, Key(codec))], new MediaTime(Frame));
        List<AccessUnit> units =
        [
            new(new MediaTime(Frame), false, Delta(codec)),
            new(new MediaTime(2L * Frame), true, Key(codec)),
            new(new MediaTime(3L * Frame), false, Delta(codec)),
        ];

        Parts parts = Parts.Of(writer.WriteFragment(units, allowDeltaStart: true));

        Assert.Equal([NotSync, Sync, NotSync], parts.Samples.Select(sample => sample.Flags));
        Assert.Equal((ulong)Frame, parts.Tfdt.U64(4));
    }

    [Fact]
    public void A_keyframe_still_needs_its_keyframe_slice_when_delta_starts_are_allowed()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        writer.WriteFragment([new AccessUnit(new MediaTime(0), true, Keyframe264())], new MediaTime(Frame));
        var mislabelled = new AccessUnit(new MediaTime(Frame), true, Delta264());

        Assert.Throws<ArgumentException>(() => writer.WriteFragment([mislabelled], new MediaTime(2L * Frame), allowDeltaStart: true));
    }

    [Fact]
    public void A_live_frame_never_gets_a_duration_of_zero()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        writer.WriteFragment([new AccessUnit(new MediaTime(0), true, Keyframe264())], new MediaTime(Frame));
        var delta = new AccessUnit(new MediaTime(Frame), false, Delta264());

        // The next frame at the same time, or before it: refused, and the writer is where it was.
        Assert.Throws<ArgumentException>(() => writer.WriteFragment([delta], new MediaTime(Frame), allowDeltaStart: true));
        Assert.Throws<ArgumentException>(() => writer.WriteFragment([delta], new MediaTime(Frame - 1), allowDeltaStart: true));
        Assert.Equal(new MediaTime(Frame), writer.End);

        Parts parts = Parts.Of(writer.WriteFragment([delta], new MediaTime(Frame + 1), allowDeltaStart: true));
        Assert.Equal((2u, 1u), (parts.Sequence, parts.Samples[0].Duration));
    }

    [Fact]
    public void A_parameter_set_repeated_in_a_live_delta_frame_stays_out_of_the_sample()
    {
        FragmentedMp4Writer writer = NewWriter(VideoCodec.H264);
        writer.WriteFragment([new AccessUnit(new MediaTime(0), true, Keyframe264())], new MediaTime(Frame));
        var delta = new AccessUnit(new MediaTime(Frame), false, AnnexB(Pps264, Slice264(idr: false)));

        Parts parts = Parts.Of(writer.WriteFragment([delta], new MediaTime(2L * Frame), allowDeltaStart: true));

        Assert.Equal([Slice264(idr: false)], parts.NalUnitsOf(0));
    }

    /// <summary>The NAL units of a frame that belong in its sample: all but the parameter sets.</summary>
    private static byte[][] Slices(VideoCodec codec, AccessUnit unit) =>
    [
        .. NalUnits.Split(unit.Data).Select(nal => nal.ToArray()).Where(nal => !NalUnits.IsParameterSet(codec, NalUnits.TypeOf(codec, nal))),
    ];

    /// <summary>One fragment taken apart, with the layout a browser relies on asserted on the way.</summary>
    private sealed record Parts(Mp4Box Moof, Mp4Box Mdat, Mp4Box Tfhd, Mp4Box Tfdt, Mp4Box Trun)
    {
        public uint Sequence => Moof.Child("mfhd").U32(4);

        public int DataOffset => (int)Trun.U32(8);

        public IReadOnlyList<(uint Duration, uint Size, uint Flags)> Samples =>
            [.. Enumerable.Range(0, (int)Trun.U32(4)).Select(i => (Trun.U32(12 + (12 * i)), Trun.U32(16 + (12 * i)), Trun.U32(20 + (12 * i))))];

        public static Parts Of(ReadOnlyMemory<byte> fragment)
        {
            IReadOnlyList<Mp4Box> top = Mp4Box.Parse(fragment.Span);
            Assert.Equal(["moof", "mdat"], top.Select(box => box.Type));
            Assert.Equal(["mfhd", "traf"], top[0].Children().Select(box => box.Type));
            Mp4Box mfhd = top[0].Child("mfhd");
            Assert.Equal((0, 0u, 8), (mfhd.Version, mfhd.Flags, mfhd.Body.Length));
            Mp4Box traf = top[0].Child("traf");
            Assert.Equal(["tfhd", "tfdt", "trun"], traf.Children().Select(box => box.Type));
            return new Parts(top[0], top[1], traf.Child("tfhd"), traf.Child("tfdt"), traf.Child("trun"));
        }

        /// <summary>The NAL units of one sample, found through the data offset and the sample sizes.</summary>
        public byte[][] NalUnitsOf(int index)
        {
            // The data offset counts from the first byte of the moof; the mdat body starts 8 bytes after the moof.
            int at = DataOffset - Moof.Size - 8 + Samples.Take(index).Sum(sample => (int)sample.Size);
            int end = at + (int)Samples[index].Size;
            var nals = new List<byte[]>();
            while (at < end)
            {
                int length = (int)BinaryPrimitives.ReadUInt32BigEndian(Mdat.Body.AsSpan(at));
                nals.Add(Mdat.Body[(at + 4)..(at + 4 + length)]);
                at += 4 + length;
            }

            Assert.Equal(end, at);
            return [.. nals];
        }
    }
}
