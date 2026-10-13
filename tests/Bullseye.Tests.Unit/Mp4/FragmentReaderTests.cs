using System.Text;
using Bullseye.Media.Mp4;
using static Bullseye.Tests.Unit.Mp4.Mp4Builder;

namespace Bullseye.Tests.Unit.Mp4;

public class FragmentReaderTests
{
    private static FragmentScan Read(params byte[][] parts) => FragmentReader.Read(new MemoryStream(Concat(parts)));

    [Fact]
    public void Reads_the_timescale_and_each_fragment()
    {
        FragmentScan scan = Read(Moov(1, 90_000), Fragment(0, 25), Fragment(90_000, 25));

        Assert.Equal(90_000u, scan.Timescales[1]);
        Assert.Equal([new Fragment(1, 0, 90_000, 25), new Fragment(1, 90_000, 90_000, 25)], scan.Fragments);
        Assert.False(scan.Truncated);
    }

    [Fact]
    public void Sums_per_sample_durations_from_trun()
    {
        // trun flags: data offset (0x1), per-sample duration (0x100) and per-sample size (0x200).
        byte[] trun = FullBox(
            "trun",
            0,
            0x301,
            U32(3),
            U32(0),
            U32(3_000),
            U32(100),
            U32(3_600),
            U32(100),
            U32(4_200),
            U32(100));
        byte[] traf = Box("traf", FullBox("tfhd", 0, 0, U32(1)), FullBox("tfdt", 1, 0, U64(500)), trun);

        FragmentScan scan = Read(Moov(1, 90_000), Moof(traf), Mdat());

        Assert.Equal([new Fragment(1, 500, 10_800, 3)], scan.Fragments);
    }

    [Fact]
    public void Falls_back_to_the_trex_default_duration()
    {
        FragmentScan scan = Read(Moov(1, 90_000, trexDefaultDuration: 3_600), Moof(Traf(1, 0, 25, null)), Mdat());

        Assert.Equal([new Fragment(1, 0, 90_000, 25)], scan.Fragments);
    }

    [Fact]
    public void Reads_a_32_bit_decode_time()
    {
        byte[] traf = Box(
            "traf",
            FullBox("tfhd", 0, 0x8, U32(1), U32(3_600)),
            FullBox("tfdt", 0, 0, U32(450_000)),
            FullBox("trun", 0, 0, U32(25)));

        FragmentScan scan = Read(Moov(1, 90_000), Moof(traf), Mdat());

        Assert.Equal(450_000, scan.Fragments[0].BaseDecodeTime);
    }

    [Fact]
    public void Reads_every_track_in_a_fragment()
    {
        FragmentScan scan = Read(Moov(1, 90_000), Moof(Traf(1, 0, 25, 3_600), Traf(2, 0, 50, 160)), Mdat());

        Assert.Equal([new Fragment(1, 0, 90_000, 25), new Fragment(2, 0, 8_000, 50)], scan.Fragments);
    }

    [Fact]
    public void Skips_an_mdat_with_a_64_bit_size()
    {
        byte[] bigMdat = Concat(U32(1), Encoding.ASCII.GetBytes("mdat"), U64(16 + 32), new byte[32]);

        FragmentScan scan = Read(Moov(1, 90_000), Moof(Traf(1, 0, 25, 3_600)), bigMdat, Fragment(90_000, 25));

        Assert.Equal(2, scan.Fragments.Count);
        Assert.False(scan.Truncated);
    }

    [Fact]
    public void A_file_cut_inside_mdat_keeps_the_earlier_fragments()
    {
        byte[] file = Concat(Moov(1, 90_000), Fragment(0, 25), Fragment(90_000, 25));

        FragmentScan scan = FragmentReader.Read(new MemoryStream(file[..^5]));

        Assert.Equal([new Fragment(1, 0, 90_000, 25)], scan.Fragments);
        Assert.True(scan.Truncated);
    }

    [Fact]
    public void A_file_cut_inside_moof_keeps_the_earlier_fragments()
    {
        byte[] moof = Moof(Traf(1, 90_000, 25, 3_600));

        FragmentScan scan = Read(Moov(1, 90_000), Fragment(0, 25), moof[..10]);

        Assert.Single(scan.Fragments);
        Assert.True(scan.Truncated);
    }

    [Fact]
    public void A_moof_whose_mdat_never_arrived_is_not_counted()
    {
        FragmentScan scan = Read(Moov(1, 90_000), Fragment(0, 25), Moof(Traf(1, 90_000, 25, 3_600)));

        Assert.Single(scan.Fragments);
        Assert.True(scan.Truncated);
    }

    [Fact]
    public void An_empty_file_has_no_fragments_and_is_not_truncated()
    {
        FragmentScan scan = Read();

        Assert.Empty(scan.Fragments);
        Assert.False(scan.Truncated);
    }

    [Fact]
    public void Bytes_that_are_not_mp4_do_not_throw()
    {
        byte[] noise = new byte[4_096];
        for (int i = 0; i < noise.Length; i++)
        {
            noise[i] = (byte)((i * 31) + 7);
        }

        FragmentScan scan = Read(noise);

        Assert.Empty(scan.Fragments);
    }

    [Fact]
    public void A_box_that_claims_more_samples_than_it_holds_does_not_throw()
    {
        // trun says a million samples with per-sample durations, but carries only two.
        byte[] trun = FullBox("trun", 0, 0x100, U32(1_000_000), U32(3_600), U32(3_600));
        byte[] traf = Box("traf", FullBox("tfhd", 0, 0, U32(1)), FullBox("tfdt", 1, 0, U64(0)), trun);

        FragmentScan scan = Read(Moov(1, 90_000), Moof(traf), Mdat());

        Assert.Equal([new Fragment(1, 0, 7_200, 2)], scan.Fragments);
    }

    [Fact]
    public void Reports_the_longest_sample_and_where_it_starts_for_per_sample_durations()
    {
        FragmentScan scan = Read(Moov(1, 90_000), FragmentWithDurations(1_000, 3_600, 3_600, 36_000, 3_600));

        FragmentSampleStats stats = Assert.Single(scan.SampleStats);
        Assert.Equal(1u, stats.TrackId);
        Assert.Equal(1_000, stats.BaseDecodeTime);
        Assert.Equal(36_000, stats.LongestDuration);
        Assert.Equal(1_000 + 7_200, stats.LongestStart);
        Assert.Equal([new DurationCount(3_600, 3), new DurationCount(36_000, 1)], stats.DurationCounts);
    }

    [Fact]
    public void Reports_the_default_duration_as_the_longest_sample_of_a_default_duration_fragment()
    {
        FragmentScan scan = Read(Moov(1, 90_000), Fragment(90_000, 25));

        FragmentSampleStats stats = Assert.Single(scan.SampleStats);
        Assert.Equal(3_600, stats.LongestDuration);
        Assert.Equal(90_000, stats.LongestStart);
        Assert.Equal([new DurationCount(3_600, 25)], stats.DurationCounts);
    }

    [Fact]
    public void Keeps_the_sample_stats_aligned_with_the_fragments_and_drops_an_incomplete_one()
    {
        FragmentScan scan = Read(
            Moov(1, 90_000),
            Fragment(0, 25),
            FragmentWithDurations(90_000, 3_600, 7_200),
            Moof(TrafWithDurations(1, 180_000, 3_600)));

        Assert.Equal(2, scan.Fragments.Count);
        Assert.Equal([0L, 90_000L], scan.SampleStats.Select(stats => stats.BaseDecodeTime));
        Assert.True(scan.Truncated);
    }

    [Fact]
    public void Caps_the_distinct_durations_it_remembers_but_still_finds_the_longest()
    {
        uint[] durations = [.. Enumerable.Range(1, 500).Select(i => (uint)i)];

        FragmentScan scan = Read(Moov(1, 90_000), FragmentWithDurations(0, durations));

        FragmentSampleStats stats = Assert.Single(scan.SampleStats);
        Assert.Equal(500, stats.LongestDuration);
        Assert.True(stats.DurationCounts.Count <= 64);
    }

    [Fact]
    public void A_moof_followed_by_another_moof_is_dropped_and_the_one_with_data_counts()
    {
        // The first moof never got its mdat (the writer died and a new header followed). The index
        // rebuild relies on this: such a fragment adds nothing to a segment's length.
        FragmentScan scan = Read(Moov(1, 90_000), Moof(Traf(1, 0, 25, 3_600)), Fragment(90_000, 25));

        Fragment only = Assert.Single(scan.Fragments);
        Assert.Equal(90_000, only.BaseDecodeTime);
        Assert.False(scan.Truncated);
    }

    [Fact]
    public void A_fragment_without_a_tfdt_starts_at_zero()
    {
        byte[] traf = Box("traf", FullBox("tfhd", 0, 0x8, U32(1), U32(3_600)), FullBox("trun", 0, 0, U32(25)));

        FragmentScan scan = Read(Moov(1, 90_000), Moof(traf), Mdat());

        Fragment only = Assert.Single(scan.Fragments);
        Assert.Equal(0, only.BaseDecodeTime);
        Assert.Equal(90_000, only.Duration);
    }
}
