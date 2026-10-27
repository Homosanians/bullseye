using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Mp4;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Storage;
using static Bullseye.Tests.Unit.Host.StillFixtures;

namespace Bullseye.Tests.Unit.Host;

public sealed class StillSlicerTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly SegmentIndex _index;

    public StillSlicerTests()
    {
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, TimeProvider.System, out _, fill: false, verify: false);
    }

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task A_still_is_the_init_segment_and_one_fragment_and_nothing_else()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        StillPlace place = new(Segment(file), file.Init, file.Fragments[1], file.Fragments[2], T0.AddSeconds(2), FromFile: false, SegmentOpen: false);
        using var output = new MemoryStream();

        await StillSlicer.CopyAsync(new MemoryStream(file.Bytes), place, output, CancellationToken.None);

        byte[] expected = [.. file.Bytes.AsSpan(0, (int)file.Init), .. file.Bytes.AsSpan((int)file.Fragments[1], (int)(file.Fragments[2] - file.Fragments[1]))];
        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void The_still_is_the_keyframe_at_or_before_the_moment()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        Record(_index, _store, file);

        StillPlace? before = _index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(3.9));
        StillPlace? exactly = _index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(4));
        StillPlace? first = _index.KeyframeAt("gate", StreamRole.Sub, T0);

        Assert.NotNull(before);
        Assert.Equal(T0.AddSeconds(2), before.KeyframeUtc);
        Assert.Equal((file.Init, file.Fragments[1], file.Fragments[2]), (before.InitLength, before.FragmentStart, before.FragmentEnd));
        Assert.NotNull(exactly);
        Assert.Equal(T0.AddSeconds(4), exactly.KeyframeUtc);
        Assert.Equal((file.Fragments[2], file.Fragments[3]), (exactly.FragmentStart, exactly.FragmentEnd));
        Assert.Equal(T0, first?.KeyframeUtc);
        Assert.False(before.FromFile);
        Assert.False(before.SegmentOpen);
    }

    [Fact]
    public void A_moment_in_a_gap_or_past_the_footage_has_no_keyframe()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4));

        Assert.Null(_index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(-1)));
        Assert.Null(_index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(4)));
        Assert.Null(_index.KeyframeAt("gate", StreamRole.Main, T0.AddSeconds(1)));
        Assert.Null(_index.KeyframeAt("yard", StreamRole.Sub, T0.AddSeconds(1)));
    }

    [Fact]
    public void A_segment_still_being_written_says_so()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4), open: true);

        StillPlace? place = _index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(1));

        Assert.NotNull(place);
        Assert.True(place.SegmentOpen);
    }

    [Fact]
    public void A_moment_past_the_last_fragment_of_the_segment_being_written_is_not_yet_and_not_a_gap()
    {
        Record(_index, _store, File([0, 2], durationSeconds: 4), open: true);

        StillPlace? live = _index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(30));
        StillPlace? before = _index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(-1));
        StillPlace? otherStream = _index.KeyframeAt("gate", StreamRole.Main, T0.AddSeconds(30));

        Assert.True(live?.SegmentOpen);
        Assert.Null(before);
        Assert.Null(otherStream);
    }

    [Fact]
    public void A_row_made_from_the_file_has_no_offsets_until_the_file_is_walked()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        Store(_store, new SegmentId("gate", StreamRole.Sub, T0), file);
        _index.AddMissing(_store);

        StillPlace? place = _index.KeyframeAt("gate", StreamRole.Sub, T0.AddSeconds(3));

        Assert.NotNull(place);
        Assert.True(place.FromFile);
        Assert.NotNull(place.Segment);
    }

    [Fact]
    public void A_fragment_time_far_outside_the_segment_is_a_damaged_file_and_not_an_overflow()
    {
        StillFile file = File([0, 2_000_000_000], durationSeconds: 6);

        Assert.Throws<InvalidDataException>(() => StillSlicer.FromFile(new MemoryStream(file.Bytes), Segment(file), T0.AddSeconds(5), 90_000));
    }

    [Fact]
    public void A_row_without_keyframe_offsets_is_found_by_walking_box_headers_and_reads_no_sample_data()
    {
        const int Mdat = 200_000;
        StillFile file = File([0, 2, 4], durationSeconds: 6, mdatBytes: Mdat);
        using var counting = new CountingStream(new MemoryStream(file.Bytes));

        StillPlace? place = StillSlicer.FromFile(counting, Segment(file), T0.AddSeconds(3.9), 90_000);

        Assert.NotNull(place);
        Assert.Equal((file.Init, file.Fragments[1], file.Fragments[2]), (place.InitLength, place.FragmentStart, place.FragmentEnd));
        Assert.Equal(T0.AddSeconds(2), place.KeyframeUtc);
        Assert.True(place.FromFile);

        // The headers and the small moof boxes of three fragments, never a mdat's payload (200,000 bytes each).
        Assert.InRange(counting.BytesRead, 1, 3_000);
    }

    [Fact]
    public void A_walked_file_gives_the_last_fragment_for_a_moment_after_its_last_keyframe()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);

        StillPlace? last = StillSlicer.FromFile(new MemoryStream(file.Bytes), Segment(file), T0.AddSeconds(5.9), 90_000);
        StillPlace? exactly = StillSlicer.FromFile(new MemoryStream(file.Bytes), Segment(file), T0.AddSeconds(2), 90_000);

        Assert.Equal(T0.AddSeconds(4), last?.KeyframeUtc);
        Assert.Equal(file.Fragments[2], last?.FragmentStart);
        Assert.Equal(T0.AddSeconds(2), exactly?.KeyframeUtc);
    }

    [Fact]
    public void A_walked_file_stops_at_a_fragment_whose_media_data_is_not_whole()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        byte[] cut = file.Bytes[..(int)(file.Fragments[2] + 20)];

        StillPlace? place = StillSlicer.FromFile(new MemoryStream(cut), Segment(file) with { SizeBytes = cut.Length }, T0.AddSeconds(5), 90_000);

        Assert.Equal(T0.AddSeconds(2), place?.KeyframeUtc);
    }

    [Fact]
    public async Task A_fragment_over_four_mebibytes_is_refused()
    {
        StillFile file = File([0, 2], durationSeconds: 4, mdatBytes: (4 * 1024 * 1024) + 1);
        StillPlace place = new(Segment(file), file.Init, file.Fragments[0], file.Fragments[1], T0, FromFile: false, SegmentOpen: false);

        Assert.True(StillSlicer.TooLarge(place));
        await Assert.ThrowsAsync<InvalidDataException>(() => StillSlicer.CopyAsync(new MemoryStream(file.Bytes), place, new MemoryStream(), CancellationToken.None));
    }

    [Fact]
    public async Task The_slice_plays_as_a_file()
    {
        StillFile file = File([0, 2, 4], durationSeconds: 6);
        StillPlace place = new(Segment(file), file.Init, file.Fragments[1], file.Fragments[2], T0.AddSeconds(2), FromFile: false, SegmentOpen: false);
        using var output = new MemoryStream();
        await StillSlicer.CopyAsync(new MemoryStream(file.Bytes), place, output, CancellationToken.None);
        output.Position = 0;

        FragmentScan scan = FragmentReader.Read(output);

        Fragment fragment = Assert.Single(scan.Fragments);
        Assert.Equal(2L * 90_000, fragment.BaseDecodeTime);
        Assert.Equal(90_000u, scan.Timescales[1]);
        Assert.False(scan.Truncated);
    }

    /// <summary>A seekable stream that counts the bytes read from it.</summary>
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = inner.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            int read = inner.Read(buffer);
            BytesRead += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
