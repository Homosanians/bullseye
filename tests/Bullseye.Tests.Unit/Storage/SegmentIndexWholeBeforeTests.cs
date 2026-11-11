using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// The moment before which the index lacks no segment (<see cref="SegmentIndex.WholeBefore"/>): kept in the index file,
/// read back at the next open, and believed only of a file that is checked and was not made new.
/// </summary>
public sealed class SegmentIndexWholeBeforeTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();
    private readonly ManualTimeProvider _time = new(T0.AddHours(1));

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose() => _directory.Dispose();

    private static SegmentId Id(double minutes, StreamRole stream = StreamRole.Main) => new("gate", stream, T0.AddMinutes(minutes));

    private SegmentIndex Open(bool verify = true) =>
        SegmentIndex.OpenOrRebuild(IndexPath, _store, _time, out _, fill: false, verify: verify);

    private SegmentId Stored(double minutes)
    {
        SegmentId id = Id(minutes);
        using ISegmentWriter writer = _store.Begin(id, Mp4Builder.Segment((0, 25)));
        writer.Complete();
        return id;
    }

    [Fact]
    public void A_moment_kept_is_read_back_at_the_next_open_of_a_checked_file()
    {
        using (SegmentIndex first = Open())
        {
            Assert.Null(first.WholeBefore);
            Assert.True(first.Verify());
            Assert.Equal(T0.AddMinutes(30), first.MarkWholeBefore(T0.AddMinutes(30)));
            Assert.Equal(T0.AddMinutes(30), first.WholeBefore);
        }

        using SegmentIndex second = Open();
        Assert.False(second.IsComplete);
        Assert.Equal(T0.AddMinutes(30), second.WholeBefore);
    }

    [Fact]
    public void A_file_opened_without_its_check_vouches_for_nothing_until_the_check_passes()
    {
        using (SegmentIndex first = Open())
        {
            first.MarkWholeBefore(T0.AddMinutes(30));
        }

        using SegmentIndex second = Open(verify: false);
        Assert.Null(second.WholeBefore);

        Assert.True(second.Verify());
        Assert.Equal(T0.AddMinutes(30), second.WholeBefore);
    }

    [Fact]
    public void A_new_index_knows_no_moment()
    {
        using SegmentIndex index = Open();

        Assert.Null(index.WholeBefore);
        Assert.True(index.Verify());
        Assert.Null(index.WholeBefore);
    }

    [Fact]
    public void A_moment_later_than_the_clock_at_the_open_is_not_taken()
    {
        // The clock was set back since the moment was kept: what this run records may be stamped before it.
        using (SegmentIndex first = Open())
        {
            first.MarkWholeBefore(T0.AddHours(2));
        }

        using SegmentIndex second = Open();
        Assert.Null(second.WholeBefore);
    }

    [Fact]
    public void A_moment_later_than_the_clock_is_removed_and_vouches_for_nothing_once_the_clock_is_put_right()
    {
        using (SegmentIndex first = Open())
        {
            first.MarkWholeBefore(T0.AddHours(2));
        }

        // The clock was set back an hour or more: this run records under it.
        using (SegmentIndex setBack = Open())
        {
            Assert.Null(setBack.WholeBefore);
        }

        // Put right again, the moment would cover what was recorded under the wrong clock: it is gone.
        _time.Advance(TimeSpan.FromHours(3));
        using SegmentIndex putRight = Open();
        Assert.Null(putRight.WholeBefore);
    }

    [Fact]
    public void A_check_that_finds_the_file_damaged_takes_back_a_moment_it_vouched_for()
    {
        for (int i = 0; i < 2_000; i++)
        {
            Stored(i);
        }

        using (SegmentIndex first = SegmentIndex.OpenOrRebuild(IndexPath, _store, _time, out _, fill: true, verify: true))
        {
            first.MarkWholeBefore(T0.AddMinutes(30));
        }

        using SegmentIndex index = Open();
        Assert.Equal(T0.AddMinutes(30), index.WholeBefore);

        // The file goes bad under the running index (the first half, with the schema and the moment, stays whole).
        using (var file = new FileStream(IndexPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            byte[] noise = new byte[file.Length / 2];
            new Random(7).NextBytes(noise);
            file.Position = file.Length - noise.Length;
            file.Write(noise);
        }

        // A write, so that the readers read the file again rather than what they hold.
        index.MarkWholeBefore(T0.AddMinutes(30));
        Assert.False(index.Verify());

        Assert.Null(index.WholeBefore);
    }

    [Fact]
    public void A_segment_retention_is_removing_is_said_so_until_its_row_goes_or_its_delete_fails_and_stays_in_the_shared_list()
    {
        SegmentId gone = Stored(0);
        SegmentId kept = Stored(5);
        using SegmentIndex index = SegmentIndex.OpenOrRebuild(IndexPath, _store, _time, out _, fill: true, verify: true);

        index.Removing(gone);
        index.Removing(kept);
        Assert.True(index.IsRemoving(gone));
        Assert.True(index.IsRemoving(kept));

        // Retention and the release of an id read this list: every row that stays is in it.
        Assert.Equal([gone, kept], index.Segments("gate", StreamRole.Main, T0, T0.AddMinutes(10)).Select(segment => segment.Id));

        index.NotRemoving(kept);
        index.Removed([gone]);
        Assert.False(index.IsRemoving(gone));
        Assert.False(index.IsRemoving(kept));
        Assert.Equal([kept], index.Segments("gate", StreamRole.Main, T0, T0.AddMinutes(10)).Select(segment => segment.Id));
    }

    [Fact]
    public void A_moment_later_than_the_clock_that_cannot_be_removed_costs_the_trust_and_not_the_index()
    {
        Stored(0);
        using (SegmentIndex first = SegmentIndex.OpenOrRebuild(IndexPath, _store, _time, out _, fill: true, verify: true))
        {
            first.MarkWholeBefore(T0.AddHours(2));
        }

        // The removal is refused, as for a database another program holds.
        SegmentIndex.BeforeForgetWholeBefore.Value = static () => throw new Microsoft.Data.Sqlite.SqliteException("Injected: database is locked.", 5);
        SegmentIndex index;
        IndexRecovery recovery;
        try
        {
            index = SegmentIndex.OpenOrRebuild(IndexPath, _store, _time, out recovery, fill: false, verify: true);
        }
        finally
        {
            SegmentIndex.BeforeForgetWholeBefore.Value = null;
        }

        using SegmentIndex opened = index;

        Assert.NotNull(recovery.WholeBeforeFailure);
        Assert.False(recovery.Rebuilt);
        Assert.Null(recovery.SetAside);
        Assert.Null(index.WholeBefore);
        Assert.NotNull(index.Find(Id(0)));
    }

    [Fact]
    public void The_moment_kept_goes_back_to_the_oldest_segment_held_in_memory_which_has_no_row()
    {
        using SegmentIndex index = Open();
        Assert.True(index.Verify());
        index.Opened(Id(10), 100);
        index.Opened(Id(12, StreamRole.Sub), 100);

        Assert.Equal(T0.AddMinutes(10), index.MarkWholeBefore(T0.AddMinutes(30)));
        Assert.Equal(T0.AddMinutes(10), index.WholeBefore);
    }

    [Fact]
    public void A_reconcile_tells_the_oldest_segment_it_left_without_a_row_to_its_writer()
    {
        Stored(0);
        Stored(5);

        // A file the recorder has begun and not reported yet, and an older one the index holds open.
        using ISegmentWriter live = _store.Begin(Id(20), Mp4Builder.Segment());
        using SegmentIndex index = Open();
        IndexRecovery whole = index.AddMissing(_store);
        Assert.Equal(T0.AddMinutes(20), whole.OldestLeftToWriters);
        Assert.Null(index.Find(Id(20)));
        Assert.NotNull(index.Find(Id(5)));

        index.Opened(Id(15), 100);
        Assert.Equal(T0.AddMinutes(15), index.AddMissing(_store).OldestLeftToWriters);
    }

    [Fact]
    public void A_reconcile_that_left_nothing_to_a_writer_says_none()
    {
        Stored(0);
        using SegmentIndex index = Open();

        Assert.Null(index.AddMissing(_store).OldestLeftToWriters);
    }
}
