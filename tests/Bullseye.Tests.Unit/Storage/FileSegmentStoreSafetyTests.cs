using System.Diagnostics;
using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// What a delete, a read and a listing must never do on a real disk: reach outside the volume
/// root, remove anything that is not a finished segment's file, or hide that a file stayed.
/// </summary>
public sealed class FileSegmentStoreSafetyTests : IDisposable
{
    private static readonly SegmentId Id = new("gate", StreamRole.Sub, new DateTimeOffset(2026, 10, 12, 23, 59, 59, 999, TimeSpan.Zero));
    private static readonly byte[] Header = [1, 2, 3, 4];

    private readonly TempDirectory _directory = new();

    private string Root => Path.Combine(_directory.Path, "volume");

    private string Outside => Path.Combine(_directory.Path, "outside");

    private string HourDirectory => Path.Combine(Root, "gate", "sub", "2026-10-12", "23");

    private string SegmentFile => Path.Combine(HourDirectory, "20261012T235959999Z.mp4");

    public void Dispose() => _directory.Dispose();

    private FileSegmentStore StoreWith(SegmentId id)
    {
        var store = new FileSegmentStore(Root);
        using (ISegmentWriter writer = store.Begin(id, Header))
        {
            writer.Complete();
        }

        return store;
    }

    /// <summary>A directory outside the root that holds a file where the segment's own path would lead.</summary>
    private string OutsideWithSentinel()
    {
        string hour = Path.Combine(Outside, "sub", "2026-10-12", "23");
        Directory.CreateDirectory(hour);
        string file = Path.Combine(hour, "20261012T235959999Z.mp4");
        File.WriteAllBytes(file, [42, 42]);
        return file;
    }

    private static SegmentStoreException Refused(Action action) => Assert.Throws<SegmentStoreException>(action);

    [Fact]
    public void A_partial_file_is_never_deleted()
    {
        var store = new FileSegmentStore(Root);
        Directory.CreateDirectory(HourDirectory);
        string partial = SegmentFile + FileSegmentStore.PartialSuffix;
        File.WriteAllBytes(partial, [7]);

        store.Delete(Id);

        Assert.Equal([7], File.ReadAllBytes(partial));
    }

    [Fact]
    public void A_segment_is_deleted_and_the_partial_file_beside_it_stays_with_its_directory()
    {
        FileSegmentStore store = StoreWith(Id);
        string partial = Path.Combine(HourDirectory, "20261012T235958000Z.mp4.part");
        File.WriteAllBytes(partial, [7]);

        store.Delete(Id);

        Assert.False(File.Exists(SegmentFile));
        Assert.True(File.Exists(partial));
    }

    [Fact]
    public void A_directory_with_the_name_of_a_segment_is_refused_and_keeps_its_content()
    {
        var store = new FileSegmentStore(Root);
        Directory.CreateDirectory(SegmentFile);
        string inside = Path.Combine(SegmentFile, "keep.txt");
        File.WriteAllBytes(inside, [1]);

        SegmentStoreException error = Refused(() => store.Delete(Id));

        Assert.Contains("20261012T235959999Z.mp4", error.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(inside));
        Assert.Null(store.OpenRead(Id));
        Assert.Empty(store.List());
    }

    [Fact]
    public void An_hour_with_other_files_keeps_its_directory_and_a_day_with_other_hours_keeps_its_own()
    {
        FileSegmentStore store = StoreWith(Id);
        SegmentId sameHour = Id with { StartUtc = Id.StartUtc.AddSeconds(-1) };
        SegmentId otherHour = Id with { StartUtc = Id.StartUtc.AddHours(-1) };
        foreach (SegmentId other in (SegmentId[])[sameHour, otherHour])
        {
            using ISegmentWriter writer = store.Begin(other, Header);
            writer.Complete();
        }

        store.Delete(Id);

        Assert.True(Directory.Exists(HourDirectory));
        store.Delete(sameHour);
        Assert.False(Directory.Exists(HourDirectory));
        Assert.True(Directory.Exists(Path.GetDirectoryName(HourDirectory)));
        Assert.Equal(otherHour, Assert.Single(store.List()).Id);
    }

    [Fact]
    public void Ids_that_try_to_leave_the_root_are_refused_and_nothing_outside_is_touched()
    {
        string sentinel = OutsideWithSentinel();
        var store = new FileSegmentStore(Root);
        Directory.CreateDirectory(Root);

        foreach (string camera in (string[])["../outside", "..", ".", "outside/..", "a/../../outside", "..\\outside", Path.GetFullPath(Outside)])
        {
            SegmentId hostile = Id with { CameraId = camera };
            Assert.Throws<ArgumentException>(() => store.Delete(hostile));
            Assert.Throws<ArgumentException>(() => store.OpenRead(hostile));
        }

        Assert.Equal([42, 42], File.ReadAllBytes(sentinel));
        Assert.True(Directory.Exists(Root));
    }

    [Fact]
    public void A_stream_that_is_neither_main_nor_sub_is_refused_by_read_and_delete()
    {
        var store = new FileSegmentStore(Root);
        SegmentId unknown = Id with { Stream = (StreamRole)42 };

        Assert.ThrowsAny<ArgumentException>(() => store.Delete(unknown));
        Assert.ThrowsAny<ArgumentException>(() => store.OpenRead(unknown));
    }

    [DirectoryLinkTheory]
    [InlineData("camera")]
    [InlineData("stream")]
    [InlineData("day")]
    [InlineData("hour")]
    public void A_link_in_the_path_that_leads_out_of_the_root_is_not_followed(string where)
    {
        string sentinel = OutsideWithSentinel();
        var store = new FileSegmentStore(Root);
        LinkOutOfTheRoot(where);

        SegmentStoreException error = Refused(() => store.Delete(Id));

        Assert.Equal(SegmentStoreFailure.Refused, error.Failure);
        Assert.Contains("link", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([42, 42], File.ReadAllBytes(sentinel));
        Assert.Null(store.OpenRead(Id));
        Assert.Empty(store.List());
    }

    [DirectoryLinkTheory]
    [InlineData("camera")]
    [InlineData("stream")]
    [InlineData("day")]
    [InlineData("hour")]
    public void Beginning_a_segment_through_a_link_in_the_path_is_refused_and_writes_nothing_outside_the_root(string where)
    {
        string sentinel = OutsideWithSentinel();
        string[] before = [.. Directory.EnumerateFileSystemEntries(Outside, "*", SearchOption.AllDirectories)];
        var store = new FileSegmentStore(Root);
        LinkOutOfTheRoot(where);

        SegmentStoreException error = Refused(() => store.Begin(Id with { StartUtc = Id.StartUtc.AddMinutes(-5) }, Header));

        Assert.Equal(SegmentStoreFailure.Refused, error.Failure);
        Assert.Contains("link", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([42, 42], File.ReadAllBytes(sentinel));
        Assert.Equal(before, Directory.EnumerateFileSystemEntries(Outside, "*", SearchOption.AllDirectories));
    }

    [RootLinkCreationFact]
    public void Beginning_a_segment_through_a_root_that_is_itself_a_link_is_allowed()
    {
        string real = Path.Combine(_directory.Path, "real");
        Directory.CreateDirectory(real);
        Assert.True(Links.TryCreateDirectoryLink(Root, real));
        var store = new FileSegmentStore(Root);

        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Append(new byte[] { 5 });
            writer.Complete();
        }

        Assert.Equal(new SegmentEntry(Id, 5), Assert.Single(new FileSegmentStore(real).List()));
        store.Delete(Id);
        Assert.Empty(new FileSegmentStore(real).List());
    }

    private void LinkOutOfTheRoot(string where)
    {
        string outsideStream = Path.Combine(Outside, "sub");
        string outsideDay = Path.Combine(outsideStream, "2026-10-12");
        string outsideHour = Path.Combine(outsideDay, "23");
        (string link, string target) = where switch
        {
            "camera" => (Path.Combine(Root, "gate"), Outside),
            "stream" => (Path.Combine(Root, "gate", "sub"), outsideStream),
            "day" => (Path.Combine(Root, "gate", "sub", "2026-10-12"), outsideDay),
            _ => (Path.Combine(Root, "gate", "sub", "2026-10-12", "23"), outsideHour),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Assert.True(Links.TryCreateDirectoryLink(link, target));
    }

    [FileLinkFact]
    public void A_segment_file_that_is_a_link_is_refused_and_neither_it_nor_its_target_is_removed()
    {
        string target = Path.Combine(_directory.Path, "target.bin");
        File.WriteAllBytes(target, [9, 9]);
        Directory.CreateDirectory(HourDirectory);
        Assert.True(Links.TryCreateFileLink(SegmentFile, target));

        var store = new FileSegmentStore(Root);

        Refused(() => store.Delete(Id));

        Assert.Equal([9, 9], File.ReadAllBytes(target));
        Assert.NotNull(new FileInfo(SegmentFile).LinkTarget);
        Assert.Null(store.OpenRead(Id));
        Assert.Empty(store.List());
    }

    [DirectoryLinkFact]
    public void A_volume_root_that_is_itself_a_link_works()
    {
        // The segment is made through the real directory, and only read and removed through the link:
        // creating through a junction misbehaves in some sandboxes, which is not what is tested here.
        string real = Path.Combine(_directory.Path, "real");
        using (ISegmentWriter writer = new FileSegmentStore(real).Begin(Id, Header))
        {
            writer.Complete();
        }

        Assert.True(Links.TryCreateDirectoryLink(Root, real));
        var store = new FileSegmentStore(Root);

        Assert.Equal(new SegmentEntry(Id, Header.Length), Assert.Single(store.List()));
        using (Stream stream = store.OpenRead(Id)!)
        {
            Assert.Equal(Header.Length, stream.Length);
        }

        store.Delete(Id);
        Assert.Empty(store.List());
        Assert.Empty(new FileSegmentStore(real).List());
    }

    [Fact]
    public void A_reader_that_is_open_does_not_stop_a_delete_and_goes_on_reading_what_it_had()
    {
        FileSegmentStore store = StoreWith(Id);
        using Stream reader = store.OpenRead(Id)!;

        store.Delete(Id);

        Assert.Null(store.OpenRead(Id));
        Assert.Empty(store.List());
        byte[] read = new byte[Header.Length];
        reader.ReadExactly(read);
        Assert.Equal(Header, read);
    }

    [Fact]
    public void A_file_another_program_holds_without_sharing_delete_is_reported_on_windows_and_removed_on_linux()
    {
        FileSegmentStore store = StoreWith(Id);
        var foreign = new FileStream(SegmentFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // An open file cannot be deleted: the failure is reported, the segment stays, and the call can be repeated.
                SegmentStoreException error = Refused(() => store.Delete(Id));
                Assert.Contains("20261012T235959999Z.mp4", error.Message, StringComparison.Ordinal);
                Assert.NotNull(error.InnerException);
                Assert.Single(store.List());
                foreign.Dispose();
                store.Delete(Id);
            }
            else
            {
                // The name goes at once; the holder keeps reading the file it opened.
                store.Delete(Id);
                byte[] read = new byte[Header.Length];
                foreign.ReadExactly(read);
                Assert.Equal(Header, read);
            }
        }
        finally
        {
            foreign.Dispose();
        }

        Assert.Empty(store.List());
        Assert.Null(store.OpenRead(Id));
    }

    [Fact]
    public void A_segment_that_is_being_written_cannot_be_deleted_and_the_writer_goes_on()
    {
        var store = new FileSegmentStore(Root);
        ISegmentWriter writer = store.Begin(Id, Header);
        writer.Append(new byte[] { 5 });

        SegmentStoreException error = Refused(() => store.Delete(Id));

        Assert.Equal(SegmentStoreFailure.InUse, error.Failure);
        Assert.Contains("20261012T235959999Z.mp4", error.Message, StringComparison.Ordinal);
        writer.Append(new byte[] { 6 });
        Assert.Equal([1, 2, 3, 4, 5, 6], TempDirectory.ReadShared(SegmentFile));
        writer.Complete();
        store.Delete(Id);
        Assert.Empty(store.List());
    }

    [Fact]
    public void An_abandoned_or_failed_segment_can_be_deleted_once_its_writer_is_disposed()
    {
        var store = new FileSegmentStore(Root);
        ISegmentWriter writer = store.Begin(Id, Header);
        Refused(() => store.Delete(Id));

        writer.Dispose();
        store.Delete(Id);

        Assert.Empty(store.List());
    }

    [Fact]
    public void A_segment_that_failed_to_begin_is_not_left_marked_as_open()
    {
        var store = new FileSegmentStore(Root);
        Directory.CreateDirectory(Path.GetDirectoryName(SegmentFile)!);
        File.WriteAllBytes(SegmentFile, [9]);
        Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        store.Delete(Id);

        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Many_threads_beginning_deleting_and_completing_never_delete_an_open_segment()
    {
        var store = new FileSegmentStore(Root);
        SegmentId[] ids = [.. Enumerable.Range(0, 40).Select(i => new SegmentId("gate", StreamRole.Main, Id.StartUtc.AddMinutes(-i)))];

        await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 8 }, (id, _) =>
        {
            ISegmentWriter writer = store.Begin(id, Header);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                Assert.Equal(SegmentStoreFailure.InUse, Refused(() => store.Delete(id)).Failure);
            }

            writer.Append(new byte[] { 5 });
            writer.Complete();
            store.Delete(id);
            Assert.Null(store.OpenRead(id));
            return ValueTask.CompletedTask;
        });

        Assert.Empty(store.List());
    }

    [Fact]
    public void The_name_of_a_deleted_segment_is_free_at_once_even_while_a_reader_holds_the_old_file()
    {
        // Observed on Linux and on Windows 11 with NTFS: the name goes immediately and the holders keep a file
        // nobody can reach. On a file system that lacks this (FAT, exFAT, a share, an older Windows) the name may
        // stay taken until the last handle closes and Begin would fail; this test would then fail there.
        FileSegmentStore store = StoreWith(Id);
        using Stream reader = store.OpenRead(Id)!;
        store.Delete(Id);

        using ISegmentWriter again = store.Begin(Id, Header);

        Assert.Single(store.List());
    }

    [Fact]
    public void Listing_sizes_a_segment_that_is_open_by_the_bytes_appended_so_far()
    {
        var store = new FileSegmentStore(Root);
        using ISegmentWriter writer = store.Begin(Id, Header);

        writer.Append(new byte[100_000]);

        Assert.Equal(new SegmentEntry(Id, 100_004), Assert.Single(store.List()));
    }

    [Fact]
    public void Listing_skips_what_does_not_fit_the_layout()
    {
        FileSegmentStore store = StoreWith(Id);
        string hour = Path.Combine(Root, "Not A Camera", "sub", "2026-10-12", "23");
        Directory.CreateDirectory(hour);
        File.WriteAllBytes(Path.Combine(hour, "20261012T235959999Z.mp4"), [1]);
        File.WriteAllBytes(Path.Combine(Root, "gate", "20261012T235959999Z.mp4"), [1]);

        Assert.Equal([new SegmentEntry(Id, Header.Length)], store.List());
    }

    [DirectoryLinkFact]
    public void Listing_does_not_follow_a_link_out_of_the_root()
    {
        FileSegmentStore store = StoreWith(Id);
        OutsideWithSentinel();
        Assert.True(Links.TryCreateDirectoryLink(Path.Combine(Root, "yard"), Outside));

        Assert.Equal([new SegmentEntry(Id, Header.Length)], store.List());
    }

    [Fact]
    public async Task Beginning_segments_in_an_hour_that_is_being_emptied_never_fails()
    {
        // The retention pass removes the hour directory the moment its last file goes; the recorder
        // may be creating the next segment of that same hour.
        var store = new FileSegmentStore(Root);
        using var stop = new CancellationTokenSource();
        var deleted = new System.Collections.Concurrent.ConcurrentQueue<SegmentId>();
        int begun = 0;
        Exception? failure = null;

        Task remover = Task.Run(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested || !deleted.IsEmpty)
                {
                    if (deleted.TryDequeue(out SegmentId id))
                    {
                        store.Delete(id);
                    }
                }
            }
            catch (Exception error)
            {
                failure = error;
            }
        });

        try
        {
            for (int i = 0; i < 200; i++)
            {
                var id = new SegmentId("gate", StreamRole.Main, Id.StartUtc.AddMilliseconds(-i));
                using ISegmentWriter writer = store.Begin(id, Header);
                writer.Complete();
                deleted.Enqueue(id);
                begun++;
            }
        }
        finally
        {
            stop.Cancel();
            await remover;
        }

        Assert.Null(failure);
        Assert.Equal(200, begun);
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Listing_while_segments_are_removed_never_fails()
    {
        var store = new FileSegmentStore(Root);
        SegmentId[] ids = [.. Enumerable.Range(0, 100).Select(i => new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddSeconds(-i * 70)))];
        foreach (SegmentId id in ids)
        {
            using ISegmentWriter writer = store.Begin(id, Header);
            writer.Complete();
        }

        Task remover = Task.Run(() =>
        {
            foreach (SegmentId id in ids)
            {
                store.Delete(id);
            }
        });

        while (!remover.IsCompleted)
        {
            Assert.True(store.List().Count() <= ids.Length);
        }

        await remover;
        Assert.Empty(store.List());
    }

    [Fact]
    public async Task Beginning_and_listing_while_another_thread_tidies_the_directories_never_fails()
    {
        // The tidy of Delete done by hand, as fast as it can, against begins in the same hour. On Windows a
        // directory being removed answers with UnauthorizedAccessException, not DirectoryNotFoundException.
        var store = new FileSegmentStore(Root);
        string day = Path.Combine(Root, "gate", "main", "2026-10-12");
        string hour = Path.Combine(day, "23");
        using var stop = new CancellationTokenSource();
        Task remover = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    Directory.Delete(hour);
                    Directory.Delete(day);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Not there, or not empty: as Delete's tidy would find it.
                    Thread.SpinWait(30000);
                }
            }
        });
        var failures = new List<string>();
        try
        {
            for (int i = 0; i < 300; i++)
            {
                var id = new SegmentId("gate", StreamRole.Main, Id.StartUtc.AddMilliseconds(-i));
                try
                {
                    using ISegmentWriter writer = store.Begin(id, Header);
                    writer.Complete();
                    _ = store.List().Count();
                    store.Delete(id);
                }
                catch (Exception error)
                {
                    failures.Add(error.GetType().Name + "/" + error.InnerException?.GetType().Name + ": " + error.Message);
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await remover;
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failed, first: {failures.FirstOrDefault()}");
    }

    [Fact]
    public void A_day_directory_that_answers_element_not_found_as_it_is_removed_is_made_again_and_the_segment_begins()
    {
        // Windows can answer ERROR_NOT_FOUND (1168) to a read of a directory that Delete's tidy removes at that moment.
        var earlier = new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddMilliseconds(-1));
        FileSegmentStore retention = StoreWith(earlier);
        string day = Path.GetDirectoryName(HourDirectory)!;
        int answered = 0;
        var store = new FileSegmentStore(Root)
        {
            ReadingDirectory = directory =>
            {
                if (directory == day && answered++ == 0)
                {
                    retention.Delete(earlier);
                    throw ElementNotFound(directory);
                }
            },
        };

        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Append(new byte[] { 5 });
            writer.Complete();
        }

        Assert.True(answered > 0);
        Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(SegmentFile));
        Assert.Equal([new SegmentEntry(Id, Header.Length + 1)], store.List());
    }

    [Fact]
    public void A_directory_that_answers_element_not_found_for_a_moment_and_is_still_there_is_read_again()
    {
        FileSegmentStore earlier = StoreWith(new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddMilliseconds(-1)));
        string day = Path.GetDirectoryName(HourDirectory)!;
        int answered = 0;
        var store = new FileSegmentStore(Root)
        {
            ReadingDirectory = directory =>
            {
                if (directory == day && answered++ < 3)
                {
                    throw ElementNotFound(directory);
                }
            },
        };

        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Complete();
        }

        Assert.Equal(2, earlier.List().Count());
    }

    [Fact]
    public void A_directory_that_keeps_answering_element_not_found_fails_the_segment_without_leaving_a_file()
    {
        _ = StoreWith(new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddMilliseconds(-1)));
        string day = Path.GetDirectoryName(HourDirectory)!;
        var store = new FileSegmentStore(Root)
        {
            ReadingDirectory = directory =>
            {
                if (directory == day)
                {
                    throw ElementNotFound(directory);
                }
            },
        };

        Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        Assert.False(store.IsWriting(Id));
        Assert.False(File.Exists(SegmentFile));
        Assert.False(File.Exists(SegmentFile + FileSegmentStore.PartialSuffix));
    }

    [Fact]
    public void An_hour_that_goes_between_making_it_and_checking_it_is_made_again_and_the_segment_begins()
    {
        // On Linux mkdir answers EEXIST for the hour, Delete's tidy removes it, and .NET, finding no directory when it
        // checks, reports the hour as an existing file (errno 17).
        var earlier = new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddMilliseconds(-1));
        FileSegmentStore retention = StoreWith(earlier);
        int answered = 0;
        var store = new FileSegmentStore(Root)
        {
            MakingDirectory = directory =>
            {
                if (directory == HourDirectory && answered++ == 0)
                {
                    retention.Delete(earlier);
                    throw ExistsAlready(directory);
                }
            },
        };

        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Append(new byte[] { 5 });
            writer.Complete();
        }

        Assert.Equal(2, answered);
        Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(SegmentFile));
        Assert.Equal([new SegmentEntry(Id, Header.Length + 1)], store.List());
    }

    [Fact]
    public void An_hour_that_keeps_going_as_it_is_made_fails_the_segment_without_leaving_a_file()
    {
        var store = new FileSegmentStore(Root)
        {
            MakingDirectory = directory => throw ExistsAlready(directory),
        };

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        Assert.Equal(SegmentStoreFailure.Io, error.Failure);
        Assert.False(store.IsWriting(Id));
        Assert.False(File.Exists(SegmentFile));
        Assert.False(File.Exists(SegmentFile + FileSegmentStore.PartialSuffix));
    }

    [Fact]
    public void A_file_where_the_hour_directory_belongs_fails_the_segment_and_stays_as_it_is()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(HourDirectory)!);
        File.WriteAllBytes(HourDirectory, [42]);
        var store = new FileSegmentStore(Root);

        Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        Assert.False(store.IsWriting(Id));
        Assert.Equal([42], File.ReadAllBytes(HourDirectory));
        Assert.Empty(store.List());
    }

    private static IOException ExistsAlready(string path) => new($"The file '{path}' already exists.", 17);

    [Fact]
    public void The_last_other_segment_of_the_hour_deleted_before_the_move_or_the_reopen_leaves_the_directories_for_the_new_one()
    {
        // Between closing the header and opening the file again the hour holds the partial file, then the final one,
        // so Delete's tidy never finds it empty and Begin needs no retry there.
        var first = new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddMilliseconds(-1));
        var second = new SegmentId("gate", StreamRole.Sub, Id.StartUtc.AddMilliseconds(-2));
        FileSegmentStore retention = StoreWith(first);
        using (ISegmentWriter writer = retention.Begin(second, Header))
        {
            writer.Complete();
        }

        var store = new FileSegmentStore(Root)
        {
            BeforeMove = _ => retention.Delete(first),
            BeforeReopen = _ => retention.Delete(second),
        };

        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Append(new byte[] { 5 });
            writer.Complete();
        }

        Assert.Equal([new SegmentEntry(Id, Header.Length + 1)], store.List());
    }

    /// <summary>The exception .NET makes of ERROR_NOT_FOUND on Windows.</summary>
    private static IOException ElementNotFound(string path) => new($"Element not found. : '{path}'", unchecked((int)0x80070490));

    [Fact]
    public void A_segment_is_deleted_and_the_partial_file_of_the_same_name_is_not()
    {
        FileSegmentStore store = StoreWith(Id);
        string partial = SegmentFile + FileSegmentStore.PartialSuffix;
        File.WriteAllBytes(partial, [7]);

        store.Delete(Id);

        Assert.False(File.Exists(SegmentFile));
        Assert.Equal([7], File.ReadAllBytes(partial));
        Assert.True(Directory.Exists(HourDirectory));
    }

    [Fact]
    public void Delete_on_the_common_path_raises_no_exception_inside_the_store()
    {
        FileSegmentStore store = StoreWith(Id);
        SegmentId other = Id with { StartUtc = Id.StartUtc.AddSeconds(-1) };
        using (ISegmentWriter writer = store.Begin(other, Header))
        {
            writer.Complete();
        }

        int thread = Environment.CurrentManagedThreadId;
        int thrown = 0;
        void Count(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (Environment.CurrentManagedThreadId == thread)
            {
                Interlocked.Increment(ref thrown);
            }
        }

        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            store.Delete(Id); // the hour still holds another segment: the tidy finds it not empty
            store.Delete(Id); // already gone
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.Equal(0, thrown);
    }

    [Fact]
    public void Listing_tens_of_thousands_of_files_takes_seconds_not_minutes()
    {
        var store = new FileSegmentStore(Root);
        Directory.CreateDirectory(HourDirectory);
        DateTimeOffset hourStart = new(2026, 10, 12, 23, 0, 0, TimeSpan.Zero);
        const int count = 15_000;
        for (int i = 0; i < count; i++)
        {
            using FileStream empty = File.Create(Path.Combine(HourDirectory, Path.GetFileName(SegmentPath.For(new SegmentId("gate", StreamRole.Sub, hourStart.AddMilliseconds(i * 100))))));
        }

        // What one plain read of the directory costs on this machine now, as a measure of how fast it is at the moment:
        // a loaded machine slows the baseline and the listing alike, where a fixed number of seconds is judged by neither.
        var baseline = System.Diagnostics.Stopwatch.StartNew();
        int plain = new DirectoryInfo(HourDirectory).GetFileSystemInfos().Length;
        baseline.Stop();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int listed = store.List().Count();
        clock.Stop();

        Assert.Equal(count, plain);
        Assert.Equal(count, listed);
        // About five times the plain read when written (measured: 4 to 6), and seconds when each entry cost a refresh and a link lookup.
        Assert.True(clock.Elapsed < baseline.Elapsed * 20 + TimeSpan.FromMilliseconds(250), $"Listing {count} files took {clock.Elapsed}, where reading the directory once took {baseline.Elapsed}.");
    }

    [UnreadableDirectoryFact]
    public void An_unreadable_directory_does_not_hide_the_cameras_after_it_and_is_reported_at_the_end()
    {
        var store = new FileSegmentStore(Root);
        SegmentId first = new("aaa", StreamRole.Main, Id.StartUtc);
        SegmentId second = new("zzz", StreamRole.Main, Id.StartUtc);
        foreach (SegmentId id in (SegmentId[])[first, second])
        {
            using ISegmentWriter writer = store.Begin(id, Header);
            writer.Complete();
        }

        using IDisposable? denied = Links.TryDenyListing(Path.Combine(Root, "aaa", "main", "2026-10-12", "23"));
        Assert.NotNull(denied);
        var seen = new List<SegmentId>();

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() =>
        {
            foreach (SegmentEntry entry in store.List())
            {
                seen.Add(entry.Id);
            }
        });

        Assert.Equal([second], seen);
        Assert.Contains("aaa", error.Message, StringComparison.Ordinal);
        AggregateException all = Assert.IsType<AggregateException>(error.InnerException);
        Assert.Single(all.InnerExceptions);
    }

    [CaseInsensitiveFileSystemFact]
    public void A_file_whose_name_differs_only_in_case_is_not_a_segment_for_list_read_or_delete()
    {
        var store = new FileSegmentStore(Root);
        Directory.CreateDirectory(HourDirectory);
        string shouting = Path.Combine(HourDirectory, "20261012T235959999Z.MP4");
        File.WriteAllBytes(shouting, [8]);

        Assert.Empty(store.List());
        Assert.Null(store.OpenRead(Id));
        SegmentStoreException error = Refused(() => store.Delete(Id));
        Assert.Equal(SegmentStoreFailure.Refused, error.Failure);
        Assert.Equal([8], File.ReadAllBytes(shouting));
    }

    [CaseInsensitiveFileSystemFact]
    public void A_directory_whose_name_differs_only_in_case_is_not_a_segments_directory_for_read_delete_or_begin()
    {
        var store = new FileSegmentStore(Root);
        string shouting = Path.Combine(Root, "GATE", "sub", "2026-10-12", "23");
        Directory.CreateDirectory(shouting);
        string file = Path.Combine(shouting, "20261012T235959999Z.mp4");
        File.WriteAllBytes(file, [8]);

        Assert.Empty(store.List());
        Assert.Null(store.OpenRead(Id));
        Assert.Equal(SegmentStoreFailure.Refused, Refused(() => store.Delete(Id)).Failure);
        Assert.Equal(SegmentStoreFailure.Refused, Refused(() => store.Begin(Id, Header)).Failure);
        Assert.Equal([8], File.ReadAllBytes(file));
    }
}

internal sealed class RootLinkCreationFactAttribute : FactAttribute
{
    public RootLinkCreationFactAttribute()
    {
        Skip = Links.RootLinkCreationSkipReason;
    }
}

internal sealed class UnreadableDirectoryFactAttribute : FactAttribute
{
    public UnreadableDirectoryFactAttribute()
    {
        Skip = Links.UnreadableDirectorySkipReason;
    }
}

internal sealed class CaseInsensitiveFileSystemFactAttribute : FactAttribute
{
    public CaseInsensitiveFileSystemFactAttribute()
    {
        Skip = Links.CaseInsensitiveSkipReason;
    }
}

/// <summary>A test that needs a directory link (a symbolic link, or a junction on Windows). Skipped, with the reason, where none can be made.</summary>
internal sealed class DirectoryLinkFactAttribute : FactAttribute
{
    public DirectoryLinkFactAttribute()
    {
        Skip = Links.DirectoryLinkSkipReason;
    }
}

/// <summary><see cref="DirectoryLinkFactAttribute"/> for a theory.</summary>
internal sealed class DirectoryLinkTheoryAttribute : TheoryAttribute
{
    public DirectoryLinkTheoryAttribute()
    {
        Skip = Links.DirectoryLinkSkipReason;
    }
}

/// <summary>A test that needs a symbolic link to a file, which Windows allows only with a privilege or in developer mode.</summary>
internal sealed class FileLinkFactAttribute : FactAttribute
{
    public FileLinkFactAttribute()
    {
        Skip = Links.FileLinkSkipReason;
    }
}

/// <summary>Makes links for the tests; false when this system, or this user, cannot.</summary>
internal static class Links
{
    private static readonly Lazy<string?> DirectoryReason = new(() => Probe(directory: true));
    private static readonly Lazy<string?> FileReason = new(() => Probe(directory: false));

    public static string? DirectoryLinkSkipReason => DirectoryReason.Value;

    public static string? FileLinkSkipReason => FileReason.Value;

    public static string? RootLinkCreationSkipReason => RootCreation.Value;

    public static string? UnreadableDirectorySkipReason => Unreadable.Value;

    public static string? CaseInsensitiveSkipReason => CaseReason.Value;

    private static readonly Lazy<string?> RootCreation = new(ProbeRootCreation);
    private static readonly Lazy<string?> Unreadable = new(ProbeUnreadable);
    private static readonly Lazy<string?> CaseReason = new(ProbeCase);

    private static string? ProbeRootCreation()
    {
        using var temp = new TempDirectory();
        string real = Path.Combine(temp.Path, "real");
        Directory.CreateDirectory(real);
        string link = Path.Combine(temp.Path, "link");
        if (!TryCreateDirectoryLink(link, real))
        {
            return "A directory link cannot be made here.";
        }

        try
        {
            Directory.CreateDirectory(Path.Combine(link, "a", "b"));
            using var file = new FileStream(Path.Combine(link, "a", "b", "f"), FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 0);
            return Directory.Exists(Path.Combine(real, "a", "b")) ? null : "Directories made through a link do not arrive in this sandbox.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "Files cannot be created through a link in this sandbox: " + error.Message;
        }
    }

    private static string? ProbeUnreadable()
    {
        using var temp = new TempDirectory();
        string directory = Path.Combine(temp.Path, "closed");
        Directory.CreateDirectory(directory);
        using IDisposable? denied = TryDenyListing(directory);
        return denied is null ? "A directory cannot be made unreadable for this user here (running as root, or no ACL rights)." : null;
    }

    private static string? ProbeCase()
    {
        using var temp = new TempDirectory();
        File.WriteAllBytes(Path.Combine(temp.Path, "a"), [1]);
        return File.Exists(Path.Combine(temp.Path, "A")) ? null : "The file system is case sensitive.";
    }

    /// <summary>Makes a directory unreadable for this user until the result is disposed; null when that cannot be done.</summary>
    public static IDisposable? TryDenyListing(string directory)
    {
        try
        {
            IDisposable? restore = OperatingSystem.IsWindows() ? DenyOnWindows(directory) : DenyOnUnix(directory);
            if (restore is null)
            {
                return null;
            }

            try
            {
                _ = Directory.EnumerateFileSystemEntries(directory).FirstOrDefault();
            }
            catch (UnauthorizedAccessException)
            {
                return restore;
            }

            restore.Dispose();
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Restore DenyOnWindows(string directory)
    {
        var info = new DirectoryInfo(directory);
        var rule = new System.Security.AccessControl.FileSystemAccessRule(
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.ListDirectory,
            System.Security.AccessControl.AccessControlType.Deny);
        System.Security.AccessControl.DirectorySecurity security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        return new Restore(() =>
        {
            System.Security.AccessControl.DirectorySecurity back = info.GetAccessControl();
            back.RemoveAccessRule(rule);
            info.SetAccessControl(back);
        });
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static Restore? DenyOnUnix(string directory)
    {
        UnixFileMode before = File.GetUnixFileMode(directory);
        File.SetUnixFileMode(directory, UnixFileMode.None);
        return new Restore(() => File.SetUnixFileMode(directory, before));
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    private static string? Probe(bool directory)
    {
        using var temp = new TempDirectory();
        string target = Path.Combine(temp.Path, "target");
        string link = Path.Combine(temp.Path, "link");
        if (directory)
        {
            Directory.CreateDirectory(target);
            return TryCreateDirectoryLink(link, target) ? null : "A directory link (symbolic link or junction) cannot be made here.";
        }

        File.WriteAllBytes(target, [0]);
        return TryCreateFileLink(link, target) ? null : "A symbolic link to a file cannot be made here (no privilege or developer mode).";
    }

    public static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return OperatingSystem.IsWindows() && TryCreateJunction(link, target);
        }
    }

    public static bool TryCreateFileLink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>A junction needs no privilege on Windows; the command shell makes it.</summary>
    private static bool TryCreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        using Process? process = Process.Start(start);
        if (process is null)
        {
            return false;
        }

        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 && Directory.Exists(link);
    }
}
