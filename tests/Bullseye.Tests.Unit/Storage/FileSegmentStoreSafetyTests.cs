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
        string outsideCamera = Outside;
        string outsideStream = Path.Combine(Outside, "sub");
        string outsideDay = Path.Combine(outsideStream, "2026-10-12");
        string outsideHour = Path.Combine(outsideDay, "23");
        (string Link, string Target) = where switch
        {
            "camera" => (Path.Combine(Root, "gate"), outsideCamera),
            "stream" => (Path.Combine(Root, "gate", "sub"), outsideStream),
            "day" => (Path.Combine(Root, "gate", "sub", "2026-10-12"), outsideDay),
            _ => (Path.Combine(Root, "gate", "sub", "2026-10-12", "23"), outsideHour),
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Link)!);
        Assert.True(Links.TryCreateDirectoryLink(Link, Target));

        SegmentStoreException error = Refused(() => store.Delete(Id));

        Assert.Contains("link", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([42, 42], File.ReadAllBytes(sentinel));
        Assert.Null(store.OpenRead(Id));
        Assert.Empty(store.List());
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
    public void A_segment_deleted_while_it_is_written_does_not_stop_the_writer_and_can_be_begun_again_afterwards()
    {
        var store = new FileSegmentStore(Root);
        ISegmentWriter writer = store.Begin(Id, Header);
        writer.Append(new byte[] { 5 });

        store.Delete(Id);

        Assert.Null(store.OpenRead(Id));
        Assert.Empty(store.List());
        writer.Append(new byte[] { 6 }); // On Linux the bytes go to a file nobody can reach; on Windows to one waiting to be removed.
        writer.Dispose();
        using ISegmentWriter again = store.Begin(Id, Header);
        Assert.Equal(Header, TempDirectory.ReadShared(SegmentFile));
    }

    [Fact]
    public void The_name_of_a_deleted_segment_is_free_at_once_even_while_the_old_file_is_held_open()
    {
        // Observed on Linux and on Windows 11 with NTFS: the name goes immediately and the holders keep a file
        // nobody can reach. On a file system that lacks this (FAT, exFAT, a share, an older Windows) the name may
        // stay taken until the last handle closes and Begin would fail; this test would then fail there.
        var store = new FileSegmentStore(Root);
        using ISegmentWriter writer = store.Begin(Id, Header);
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
