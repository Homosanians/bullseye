using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Mp4;
using Microsoft.Data.Sqlite;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// What the index does when it and the files disagree, or when its own file cannot be used: the cases a
/// crash or a power failure leaves behind. The files are the truth in every one of them.
/// </summary>
public sealed class SegmentIndexRecoveryTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly InMemorySegmentStore _store = new();

    private string IndexPath => Path.Combine(_directory.Path, SegmentIndex.FileName);

    public void Dispose() => _directory.Dispose();

    private static SegmentId Id(double minutes) => new("gate", StreamRole.Sub, T0.AddMinutes(minutes));

    /// <summary>Puts a segment file into the store: a header and one fragment per entry, 25 fps.</summary>
    private SegmentId Stored(double minutes, params (ulong BaseTime, uint Samples)[] fragments) =>
        Stored(_store, minutes, Mp4Builder.Segment(fragments));

    private static SegmentId Stored(InMemorySegmentStore store, double minutes, byte[] file)
    {
        SegmentId id = Id(minutes);
        using ISegmentWriter writer = store.Begin(id, file);
        writer.Complete();
        return id;
    }

    private SegmentIndex Open(ISegmentStore store, out IndexRecovery recovery, bool fill = true, bool verify = true) =>
        SegmentIndex.OpenOrRebuild(IndexPath, store, TimeProvider.System, out recovery, fill, verify);

    private string[] FilesBesideTheIndex() =>
        [.. Directory.GetFiles(_directory.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    private static void Execute(string path, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        command.ExecuteNonQuery();
    }

    [Fact]
    public void A_file_still_being_written_gets_no_row_from_a_reconcile_and_its_row_after_a_crash_is_the_whole_file()
    {
        byte[] header = Mp4Builder.Segment();
        byte[] whole = Mp4Builder.Segment((0, 25));
        Assert.Equal(header, whole.AsSpan(0, header.Length).ToArray());
        SegmentId id = Id(0);

        // The recorder has begun the file (it has its final name) and its report of it has not arrived yet.
        ISegmentWriter writer = _store.Begin(id, header);
        using (SegmentIndex first = Open(_store, out _, fill: false))
        {
            IndexRecovery scan = first.AddMissing(_store);
            Assert.Null(first.Find(id));
            Assert.Equal(0, scan.Added);
            Assert.True(first.IsComplete);

            // The report arrives, a fragment is written and reported, and the process ends before the segment closes.
            first.Opened(id, header.Length);
            writer.Append(whole.AsMemory(header.Length));
            first.Grown(id, whole.Length, 90_000, new KeyframeEntry(0, (uint)header.Length));
        }

        writer.Dispose();

        // The next start reads the whole file.
        using SegmentIndex next = Open(_store, out _, fill: false);
        next.AddMissing(_store);
        IndexedSegment row = next.Find(id)!;
        Assert.Equal((false, (long)whole.Length, 90_000L), (row.Open, row.SizeBytes, row.DurationTicks));
    }

    [Fact]
    public void Rebuilding_finds_every_segment_on_the_volume()
    {
        SegmentId first = Stored(0, (0, 25), (90_000, 25));   // two seconds
        SegmentId second = Stored(1, (0, 50));                // two seconds in one fragment

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.Equal(new IndexRecovery(Rebuilt: true, Added: 2, Removed: 0, SetAside: null), recovery);
        IReadOnlyList<IndexedSegment> all = index.AllClosed();
        Assert.Equal([first, second], all.Select(segment => segment.Id));
        Assert.All(all, segment => Assert.Equal(180_000, segment.DurationTicks));
        Assert.Equal(_store.Segments[0].Bytes.Length, all[0].SizeBytes);
        Assert.Equal(new IndexTotals(2, _store.Segments.Sum(segment => segment.Bytes.Length), 0), index.Totals());
        // Keyframe offsets are the one thing the files do not give back: a rebuilt row has none.
        Assert.Null(index.Keyframes(first));
    }

    [Fact]
    public void A_corrupt_index_file_is_set_aside_and_rebuilt()
    {
        SegmentId stored = Stored(0, (0, 25));
        const string Garbage = "this is not a database, it is a text file that is longer than a page header";
        File.WriteAllText(IndexPath, Garbage);

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.True(recovery.Rebuilt);
        Assert.NotNull(recovery.SetAside);
        Assert.Equal(Garbage, File.ReadAllText(recovery.SetAside));
        Assert.Equal([stored], index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void A_file_set_aside_takes_its_log_files_with_it_and_nothing_is_deleted()
    {
        Stored(0, (0, 25));
        File.WriteAllText(IndexPath, "this is not a database, it is a text file that is longer than a page header");
        File.WriteAllText(IndexPath + "-wal", "the log of the file that cannot be used");
        File.WriteAllText(IndexPath + "-shm", "its shared memory");

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.Equal("the log of the file that cannot be used", File.ReadAllText(recovery.SetAside + "-wal"));
        // The shared-memory file is a cache that SQLite writes afresh when it looks at the database; it is moved, whatever it holds.
        Assert.True(File.Exists(recovery.SetAside + "-shm"));
        Assert.Equal(7, Directory.GetFiles(_directory.Path).Length); // The new index, its two log files and its lock; the old three.
        Assert.Single(index.AllClosed());
    }

    [Fact]
    public void An_index_whose_pages_were_written_over_is_set_aside_and_rebuilt()
    {
        var known = new List<SegmentId>();
        using (SegmentIndex first = Open(_store, out _))
        {
            for (int i = 0; i < 2_000; i++)
            {
                known.Add(Stored(i, (0, 25)));
            }

            Assert.Equal(2_000, first.AddMissing(_store).Added);
        }

        // Still a database by its first page; everything after it is noise.
        byte[] bytes = File.ReadAllBytes(IndexPath);
        Assert.True(bytes.Length > 3 * 4_096, "The index is too small for the test to damage a page of rows.");
        new Random(7).NextBytes(bytes.AsSpan(4_096));
        File.WriteAllBytes(IndexPath, bytes);

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.True(recovery.Rebuilt);
        Assert.Equal(2_000, recovery.Added);
        Assert.Equal(bytes, File.ReadAllBytes(recovery.SetAside!));
        Assert.Equal(known, index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void An_empty_index_file_is_filled_like_a_new_one()
    {
        SegmentId stored = Stored(0, (0, 25));
        File.WriteAllBytes(IndexPath, []);

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.Equal(new IndexRecovery(Rebuilt: true, Added: 1, Removed: 0, SetAside: null), recovery);
        Assert.Equal([stored], index.AllClosed().Select(segment => segment.Id));
        Assert.Equal([SegmentIndex.FileName, SegmentIndex.FileName + "-shm", SegmentIndex.FileName + "-wal", SegmentIndex.FileName + ".lock"], FilesBesideTheIndex());
    }

    [Theory]
    [InlineData(SegmentIndexSchema.Version + 1)]
    [InlineData(0)]
    public void An_index_of_a_version_this_release_does_not_know_is_refused_and_left_as_it_is(int version)
    {
        Stored(0, (0, 25));
        Open(_store, out _).Dispose();
        Execute(IndexPath, "UPDATE meta SET value = $version WHERE key = 'schema_version';", ("$version", version.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        byte[] before = File.ReadAllBytes(IndexPath);

        SegmentIndexException refused = Assert.Throws<SegmentIndexException>(() => Open(_store, out _));

        Assert.Contains(IndexPath, refused.Message, StringComparison.Ordinal);
        Assert.Contains($"version {version}", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"version {SegmentIndexSchema.Version}", refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(IndexPath));
        Assert.Equal([SegmentIndex.FileName], FilesBesideTheIndex());
    }

    [Fact]
    public void A_database_that_is_not_a_segment_index_is_refused_and_left_as_it_is()
    {
        Execute(IndexPath, "CREATE TABLE somebody_elses (id INTEGER PRIMARY KEY, note TEXT);");
        byte[] before = File.ReadAllBytes(IndexPath);

        SegmentIndexException refused = Assert.Throws<SegmentIndexException>(() => Open(_store, out _));

        Assert.Contains(IndexPath, refused.Message, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(IndexPath));
        Assert.Equal([SegmentIndex.FileName], FilesBesideTheIndex());
    }

    [Fact]
    public void Segments_written_while_the_index_was_not_looking_are_added_and_known_ones_are_left_alone()
    {
        SegmentId known = Stored(0, (0, 25));
        using SegmentIndex index = Open(_store, out _);
        SegmentId late = Stored(1, (0, 25));

        IndexRecovery recovery = index.AddMissing(_store);

        Assert.Equal(new IndexRecovery(Rebuilt: false, Added: 1, Removed: 0, SetAside: null), recovery);
        Assert.Equal([known, late], index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(0, index.AddMissing(_store).Added);
    }

    [Fact]
    public void A_file_with_a_header_and_no_whole_fragment_gets_a_row_of_no_length()
    {
        var id = new SegmentId("gate", StreamRole.Sub, T0);
        using (ISegmentWriter writer = _store.Begin(id, Mp4Builder.Moov(1, 90_000)))
        {
            writer.Append(Mp4Builder.Moof(Mp4Builder.Traf(1, 0, 25, 3_600)));
        }

        using SegmentIndex index = Open(_store, out _);

        Assert.Equal(0, Assert.Single(index.AllClosed()).DurationTicks);
    }

    [Fact]
    public void A_segment_that_is_open_in_the_index_is_not_added_a_second_time()
    {
        SegmentId id = Stored(0, (0, 25));
        using SegmentIndex index = Open(new InMemorySegmentStore(), out _);
        index.Opened(id, 100);

        Assert.Equal(0, index.AddMissing(_store).Added);
        Assert.Empty(index.AllClosed());
    }

    [Fact]
    public void A_segment_that_was_open_when_the_process_died_gets_its_row_at_the_next_start()
    {
        SegmentId closed = Stored(0, (0, 25));
        SegmentId open = Id(1);
        using (SegmentIndex before = Open(_store, out _))
        {
            // The recorder wrote two seconds and reported them; the row is written only when a segment closes.
            using ISegmentWriter writer = _store.Begin(open, Mp4Builder.Moov(1, 90_000));
            before.Opened(open, 100);
            writer.Append(Mp4Builder.Fragment(0, 50));
            before.Grown(open, 300, 180_000, new KeyframeEntry(0, 100));
        }

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.Equal(new IndexRecovery(Rebuilt: false, Added: 1, Removed: 0, SetAside: null), recovery);
        Assert.Equal([closed, open], index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(new IndexedSegment(open, 180_000, _store.Read(open)!.Length, Open: false), index.Find(open));
    }

    [Fact]
    public void A_row_whose_file_is_gone_stays_until_whoever_looked_for_the_file_says_so()
    {
        SegmentId kept = Stored(0, (0, 25));
        SegmentId gone = Stored(1, (0, 25));
        Open(_store, out _).Dispose();

        // Retention deleted the file, and the power failed before the index had the removal on disk.
        _store.Delete(gone);

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        // Not listed is not proof of gone: the reconcile leaves the row.
        Assert.Equal(new IndexRecovery(Rebuilt: false, Added: 0, Removed: 0, SetAside: null), recovery);
        Assert.Equal([kept, gone], index.AllClosed().Select(segment => segment.Id));

        // Playback goes to open it, the store has no such segment, and that is proof.
        Assert.Null(_store.OpenRead(gone));
        index.Forget(gone);

        Assert.Equal([kept], index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(1, index.Totals().Segments);
    }

    [Fact]
    public void A_pass_adds_the_row_a_file_lacks_and_leaves_the_row_whose_file_it_did_not_see()
    {
        SegmentId stays = Stored(0, (0, 25));
        SegmentId fileOnly = Stored(1, (0, 25));
        SegmentId rowOnly = Stored(2, (0, 25));
        using SegmentIndex index = Open(_store, out _);
        index.Removed([fileOnly]);
        _store.Delete(rowOnly);

        IndexRecovery recovery = index.AddMissing(_store);

        Assert.Equal(new IndexRecovery(Rebuilt: false, Added: 1, Removed: 0, SetAside: null), recovery);
        Assert.Equal([stays, fileOnly, rowOnly], index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void Opening_filling_and_reconciling_only_ever_list_and_read_the_store()
    {
        var store = new FaultInjectingSegmentStore();
        Stored(store.Inner, 0, Mp4Builder.Segment((0, 25)));
        SegmentId gone = Stored(store.Inner, 1, Mp4Builder.Segment((0, 25)));
        File.WriteAllText(IndexPath, "this is not a database, it is a text file that is longer than a page header");
        using (SegmentIndex first = Open(store, out _))
        {
            store.Inner.Delete(gone);
            Assert.Equal(0, first.AddMissing(store).Removed);
            Assert.True(first.Verify());
        }

        Open(store, out _).Dispose();

        Assert.All(store.Operations, operation => Assert.True(operation is "list" or "read", $"The index asked the store to '{operation}'."));
        Assert.Contains("list", store.Operations);
        Assert.Contains("read", store.Operations);
        Assert.Single(store.Inner.Segments);
    }

    [Fact]
    public void A_listing_that_fails_part_way_still_fills_the_index_and_is_reported()
    {
        SegmentId listed = Stored(0, (0, 25));
        Stored(1, (0, 25));
        var failure = new SegmentStoreException(SegmentStoreFailure.Io, "Listing the segments failed in 1 place(s).");
        var store = new ScriptedStore(_store) { Listing = entries => entries.Take(1).Concat(Throwing(failure)) };

        using SegmentIndex index = Open(store, out IndexRecovery recovery);

        Assert.True(recovery.Rebuilt);
        Assert.Equal(1, recovery.Added);
        Assert.Same(failure, recovery.ListingFailure);
        Assert.Equal([listed], index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void A_listing_that_fails_before_its_first_segment_is_reported_too()
    {
        Stored(0, (0, 25));
        var store = new FaultInjectingSegmentStore { FailWhen = operation => operation == "list", Failure = SegmentStoreFailure.Io };

        using SegmentIndex index = Open(store, out IndexRecovery recovery);

        Assert.Equal(SegmentStoreFailure.Io, recovery.ListingFailure?.Failure);
        Assert.Empty(index.AllClosed());
    }

    [Fact]
    public void No_row_is_dropped_when_the_listing_failed_for_its_file_may_be_where_the_listing_could_not_look()
    {
        SegmentId listed = Stored(0, (0, 25));
        SegmentId unseen = Stored(1, (0, 25));
        SegmentId gone = Stored(2, (0, 25));
        using SegmentIndex index = Open(_store, out _);
        _store.Delete(gone);
        var failure = new SegmentStoreException(SegmentStoreFailure.Io, "Listing the segments failed in 1 place(s).");
        var store = new ScriptedStore(_store) { Listing = entries => entries.Take(1).Concat(Throwing(failure)) };

        IndexRecovery recovery = index.AddMissing(store);

        Assert.Equal(0, recovery.Removed);
        Assert.Same(failure, recovery.ListingFailure);
        Assert.False(index.IsComplete);
        Assert.Equal([listed, unseen, gone], index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void A_segment_that_closed_after_the_listing_passed_it_keeps_its_row()
    {
        Stored(0, (0, 25));
        using SegmentIndex index = Open(_store, out _);
        SegmentId late = Id(1);
        var store = new ScriptedStore(_store)
        {
            // The walk has passed the directory; then the recorder begins, writes and closes a segment there.
            Listing = entries => entries.Concat(Doing(() =>
            {
                Stored(_store, 1, Mp4Builder.Segment((0, 25)));
                index.Opened(late, 100);
                index.Grown(late, 300, 90_000, new KeyframeEntry(0, 100));
                index.Closed(late);
            })),
        };

        IndexRecovery recovery = index.AddMissing(store);

        Assert.Equal(0, recovery.Removed);
        Assert.Equal(new IndexedSegment(late, 90_000, 300, Open: false), index.Find(late));
    }

    [Fact]
    public void A_segment_that_retention_removed_while_the_scan_was_reading_it_is_not_put_back()
    {
        SegmentId stays = Stored(0, (0, 25));
        SegmentId removed = Stored(1, (0, 25));
        using SegmentIndex index = Open(new InMemorySegmentStore(), out _);
        var store = new ScriptedStore(_store)
        {
            // The scan has the file open and has read its length; before the row is written, retention deletes it.
            AfterRead = id =>
            {
                if (id == removed)
                {
                    _store.Delete(removed);
                    index.Removed([removed]);
                }
            },
        };

        IndexRecovery recovery = index.AddMissing(store);

        Assert.Equal(1, recovery.Added);
        Assert.Equal([stays], index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void A_file_the_recorder_is_only_now_reporting_gets_no_row_from_the_scan_and_its_row_comes_from_the_recorder()
    {
        // The store has the file from the moment it is begun; the recorder reports it a moment later.
        SegmentId id = Id(0);
        using ISegmentWriter writer = _store.Begin(id, Mp4Builder.Moov(1, 90_000));
        using SegmentIndex index = Open(_store, out IndexRecovery recovery);
        Assert.Equal(0, recovery.Added); // it has a live writer: a row made from it now would be short for good

        index.Opened(id, 100);
        index.Grown(id, 300, 90_000, new KeyframeEntry(0, 100));

        Assert.Equal([new IndexedSegment(id, 90_000, 300, Open: true)], index.Segments("gate", StreamRole.Sub, T0, T0.AddHours(1)));
        Assert.Empty(index.AllClosed());

        index.Closed(id);

        Assert.Equal([new IndexedSegment(id, 90_000, 300, Open: false)], index.AllClosed());
        Assert.Equal(new IndexTotals(1, 300, 0), index.Totals());
    }

    [Fact]
    public void The_length_of_a_file_whose_fragments_carry_no_decode_time_is_what_its_samples_add_up_to()
    {
        // The reader gives such a fragment the base time 0, so "where the last one ends" would say one second.
        byte[] withoutTfdt = Mp4Builder.Concat(
            Mp4Builder.Moof(Mp4Builder.Box(
                "traf",
                Mp4Builder.FullBox("tfhd", 0, 0x8, Mp4Builder.U32(1), Mp4Builder.U32(3_600)),
                Mp4Builder.FullBox("trun", 0, 0, Mp4Builder.U32(25)))),
            Mp4Builder.Mdat());
        Stored(_store, 0, Mp4Builder.Concat(Mp4Builder.Moov(1, 90_000), withoutTfdt, withoutTfdt));

        using SegmentIndex index = Open(_store, out _);

        Assert.Equal(180_000, Assert.Single(index.AllClosed()).DurationTicks);
    }

    [Fact]
    public void A_file_with_impossible_times_does_not_claim_more_than_its_samples()
    {
        Stored(0, (0, 25), (ulong.MaxValue / 4, 25), (90_000_000_000_000, 25));

        using SegmentIndex index = Open(_store, out _);

        Assert.Equal(3 * 90_000, Assert.Single(index.AllClosed()).DurationTicks);
    }

    [Fact]
    public void A_length_in_another_timescale_is_kept_in_the_products_ticks()
    {
        byte[] file = Mp4Builder.Concat(
            Mp4Builder.Moov(1, 1_000),
            Mp4Builder.Moof(Mp4Builder.Traf(1, 5_000, 50, 40)), Mp4Builder.Mdat(),
            Mp4Builder.Moof(Mp4Builder.Traf(1, 7_000, 25, 40)), Mp4Builder.Mdat());
        Stored(_store, 0, file);

        using SegmentIndex index = Open(_store, out _);

        // Three seconds, counted from the first fragment's own time, not from zero.
        Assert.Equal(270_000, Assert.Single(index.AllClosed()).DurationTicks);
    }

    [Fact]
    public void A_file_that_cannot_be_read_gets_a_row_of_no_length_so_that_retention_still_removes_it()
    {
        SegmentId id = Stored(0, (0, 25));
        var store = new ScriptedStore(_store) { FailRead = _ => true };

        using SegmentIndex index = Open(store, out IndexRecovery recovery);

        Assert.Equal(1, recovery.Added);
        Assert.Equal(new IndexedSegment(id, 0, _store.Read(id)!.Length, Open: false), Assert.Single(index.AllClosed()));
    }

    [Fact]
    public void What_was_committed_is_there_when_the_process_is_killed_before_the_log_reaches_the_database_file()
    {
        // A kill leaves the database file and its write-ahead log as they are at that moment: copy both while the index is open.
        string killed = Path.Combine(_directory.Path, "killed");
        Directory.CreateDirectory(killed);
        using (SegmentIndex live = Open(new InMemorySegmentStore(), out _))
        {
            for (int i = 0; i < 50; i++)
            {
                live.Opened(Id(i), 100);
                live.Grown(Id(i), 1_000, 90_000, new KeyframeEntry(0, 100));
                live.Closed(Id(i));
            }

            foreach (string suffix in (string[])[string.Empty, "-wal"])
            {
                File.WriteAllBytes(Path.Combine(killed, SegmentIndex.FileName + suffix), TempDirectory.ReadShared(IndexPath + suffix)!);
            }
        }

        using SegmentIndex index = SegmentIndex.OpenOrRebuild(Path.Combine(killed, SegmentIndex.FileName), new InMemorySegmentStore(), TimeProvider.System, out IndexRecovery recovery, fill: false);

        Assert.Equal(new IndexRecovery(Rebuilt: false, Added: 0, Removed: 0, SetAside: null), recovery);
        Assert.Equal(50, index.AllClosed().Count);
        Assert.Equal(new IndexTotals(50, 50_000, 0), index.Totals());
    }

    [Fact]
    public void A_log_cut_off_in_the_middle_of_a_row_loses_that_row_only_and_the_next_start_reads_its_file_back()
    {
        // Power fails: with synchronous = NORMAL the tail of the write-ahead log may not have reached the disk.
        string failed = Path.Combine(_directory.Path, "failed");
        Directory.CreateDirectory(failed);
        using (SegmentIndex live = Open(new InMemorySegmentStore(), out _))
        {
            for (int i = 0; i < 50; i++)
            {
                Stored(i, (0, 25));
                live.Opened(Id(i), 100);
                live.Grown(Id(i), 1_000, 90_000, new KeyframeEntry(0, 100));
                live.Closed(Id(i));
            }

            File.WriteAllBytes(Path.Combine(failed, SegmentIndex.FileName), TempDirectory.ReadShared(IndexPath)!);
            byte[] log = TempDirectory.ReadShared(IndexPath + "-wal")!;
            File.WriteAllBytes(Path.Combine(failed, SegmentIndex.FileName + "-wal"), log[..(log.Length - 6_000)]);
        }

        using SegmentIndex index = SegmentIndex.OpenOrRebuild(Path.Combine(failed, SegmentIndex.FileName), _store, TimeProvider.System, out IndexRecovery recovery);

        Assert.False(recovery.Rebuilt);
        Assert.InRange(recovery.Added, 1, 49);
        Assert.Equal(0, recovery.Removed);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => Id(i)), index.AllClosed().Select(segment => segment.Id));
        Assert.Equal(50, index.Totals().Segments);
    }

    private static IEnumerable<SegmentEntry> Throwing(SegmentStoreException failure)
    {
        if (failure is not null)
        {
            throw failure;
        }

        yield break;
    }

    /// <summary>Yields nothing; does something when the enumeration gets there.</summary>
    private static IEnumerable<SegmentEntry> Doing(Action action)
    {
        action();
        yield break;
    }

    /// <summary>A store over another, in which a test changes what a listing gives, fails chosen reads, or acts just after one.</summary>
    private sealed class ScriptedStore(ISegmentStore inner) : ISegmentStore
    {
        public Func<IEnumerable<SegmentEntry>, IEnumerable<SegmentEntry>> Listing { get; init; } = static entries => entries;

        public Func<SegmentId, bool> FailRead { get; init; } = static _ => false;

        public Action<SegmentId> AfterRead { get; init; } = static _ => { };

        public ISegmentWriter Begin(SegmentId id, ReadOnlyMemory<byte> header) => inner.Begin(id, header);

        public IEnumerable<SegmentEntry> List() => Listing(inner.List());

        public Stream? OpenRead(SegmentId id)
        {
            if (FailRead(id))
            {
                throw new SegmentStoreException(SegmentStoreFailure.Io, "Opening the segment failed (Io).");
            }

            Stream? stream = inner.OpenRead(id);
            AfterRead(id);
            return stream;
        }

        public bool IsWriting(SegmentId id) => inner.IsWriting(id);

        public void Delete(SegmentId id) => inner.Delete(id);
    }

    [Fact]
    public void The_index_is_complete_only_after_a_reconcile_whose_listing_did_not_fail()
    {
        Stored(0, (0, 25));
        var failing = new ScriptedStore(_store) { Listing = entries => entries.Concat(Throwing(new SegmentStoreException(SegmentStoreFailure.Io, "Listing failed."))) };

        // A rebuild that has not been filled yet.
        using (SegmentIndex index = Open(_store, out _, fill: false))
        {
            Assert.False(index.IsComplete);

            index.AddMissing(_store);
            Assert.True(index.IsComplete);

            // A later pass could not look everywhere: files may have appeared where it could not.
            index.AddMissing(failing);
            Assert.False(index.IsComplete);

            index.AddMissing(_store);
            Assert.True(index.IsComplete);
        }

        // An index that was complete when it closed is not known to be complete when it opens: files may have been written since.
        using (SegmentIndex again = Open(_store, out _, fill: false))
        {
            Assert.False(again.IsComplete);
        }

        using (SegmentIndex filled = Open(_store, out _))
        {
            Assert.True(filled.IsComplete);
        }

        using SegmentIndex partly = Open(failing, out IndexRecovery recovery);
        Assert.NotNull(recovery.ListingFailure);
        Assert.False(partly.IsComplete);
    }

    [Fact]
    public void A_log_left_without_its_database_is_moved_aside_and_said_so()
    {
        SegmentId stored = Stored(0, (0, 25));
        File.WriteAllText(IndexPath + "-wal", "the log of a database that is gone");

        using SegmentIndex index = Open(_store, out IndexRecovery recovery);

        Assert.True(recovery.Rebuilt);
        Assert.NotNull(recovery.SetAside);
        Assert.Equal("the log of a database that is gone", File.ReadAllText(recovery.SetAside + "-wal"));
        Assert.Equal([stored], index.AllClosed().Select(segment => segment.Id));
    }

    [Fact]
    public void An_index_opened_without_the_check_is_checked_later_and_replaced_at_the_next_start_not_under_the_recorder()
    {
        var known = new List<SegmentId>();
        for (int i = 0; i < 2_000; i++)
        {
            known.Add(Stored(i, (0, 25)));
        }

        using (SegmentIndex sound = Open(_store, out _))
        {
            Assert.True(sound.Verify());
        }

        Assert.Equal([SegmentIndex.FileName], FilesBesideTheIndex());
        // The first half, with the schema and the version, is whole; the damage is further in.
        byte[] bytes = File.ReadAllBytes(IndexPath);
        new Random(7).NextBytes(bytes.AsSpan(bytes.Length / 2));
        File.WriteAllBytes(IndexPath, bytes);

        // The start path does not read the whole file, so it does not see the damage and does not wait for it.
        using (SegmentIndex damaged = Open(_store, out IndexRecovery opened, fill: false, verify: false))
        {
            Assert.Equal(new IndexRecovery(Rebuilt: false, Added: 0, Removed: 0, SetAside: null), opened);

            Assert.False(damaged.Verify());

            // Marked, and left in place: the recorder goes on with it.
            Assert.True(File.Exists(IndexPath + ".damaged"));
            Assert.Equal(bytes, TempDirectory.ReadShared(IndexPath));
        }

        using SegmentIndex index = Open(_store, out IndexRecovery recovery, verify: false);

        Assert.True(recovery.Rebuilt);
        Assert.Equal(2_000, recovery.Added);
        Assert.Equal(bytes, File.ReadAllBytes(recovery.SetAside!));
        Assert.True(File.Exists(recovery.SetAside + ".damaged"));
        Assert.False(File.Exists(IndexPath + ".damaged"));
        Assert.Equal(known, index.AllClosed().Select(segment => segment.Id));
        Assert.True(index.Verify());
    }

    [Fact]
    public void A_file_that_is_not_a_database_is_found_without_the_check_too()
    {
        Stored(0, (0, 25));
        File.WriteAllText(IndexPath, "this is not a database, it is a text file that is longer than a page header");

        using SegmentIndex index = Open(_store, out IndexRecovery recovery, verify: false);

        Assert.True(recovery.Rebuilt);
        Assert.NotNull(recovery.SetAside);
        Assert.Single(index.AllClosed());
    }
}
