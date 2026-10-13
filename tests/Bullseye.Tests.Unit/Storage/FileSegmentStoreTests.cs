using Bullseye.Media.Domain;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Storage;

public sealed class FileSegmentStoreTests : IDisposable
{
    private static readonly SegmentId Id = new("gate", StreamRole.Sub, new DateTimeOffset(2026, 10, 12, 23, 59, 59, 999, TimeSpan.Zero));
    private static readonly byte[] Header = [1, 2, 3, 4];

    private readonly TempDirectory _directory = new();

    private string Root => Path.Combine(_directory.Path, "volume");

    private string SegmentFile => Path.Combine(Root, "gate", "sub", "2026-10-12", "23", "20261012T235959999Z.mp4");

    public void Dispose() => _directory.Dispose();

    private string[] FilesUnderRoot() =>
        Directory.Exists(Root) ? [.. Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)] : [];

    [Fact]
    public void A_segment_is_one_file_at_the_segment_path_under_the_root_and_the_directories_are_made()
    {
        var store = new FileSegmentStore(Root);

        using ISegmentWriter writer = store.Begin(Id, Header);

        Assert.Equal([SegmentFile], FilesUnderRoot());
        Assert.Equal(Path.GetFullPath(Root), store.Root);
    }

    [Fact]
    public void A_file_has_its_final_name_while_it_is_written_and_no_partial_file_stays_behind()
    {
        var store = new FileSegmentStore(Root);

        using ISegmentWriter writer = store.Begin(Id, Header);
        writer.Append(new byte[] { 5 });

        Assert.Equal([SegmentFile], FilesUnderRoot());
        Assert.Equal([1, 2, 3, 4, 5], TempDirectory.ReadShared(SegmentFile));
    }

    [Fact]
    public void An_appended_fragment_is_in_the_file_when_append_returns()
    {
        var store = new FileSegmentStore(Root);
        using ISegmentWriter writer = store.Begin(Id, Header);

        writer.Append(new byte[100_000]);

        // Another handle sees what the operating system has, not what a buffer in this process holds.
        Assert.Equal(100_004, TempDirectory.ReadShared(SegmentFile)!.Length);
    }

    [Fact]
    public void Deleting_the_last_segment_of_an_hour_removes_the_empty_hour_and_day_directories()
    {
        var store = new FileSegmentStore(Root);
        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Complete();
        }

        store.Delete(Id);

        Assert.False(Directory.Exists(Path.Combine(Root, "gate", "sub", "2026-10-12")));
        Assert.True(Directory.Exists(Path.Combine(Root, "gate", "sub")));
    }

    [Fact]
    public void Listing_skips_partial_files_and_files_that_are_not_at_a_segments_path()
    {
        var store = new FileSegmentStore(Root);
        using (ISegmentWriter writer = store.Begin(Id, Header))
        {
            writer.Complete();
        }

        string hour = Path.GetDirectoryName(SegmentFile)!;
        File.WriteAllBytes(Path.Combine(hour, "20261012T235958000Z.mp4.part"), [1]);
        File.WriteAllBytes(Path.Combine(hour, "notes.mp4"), [1]);
        File.WriteAllBytes(Path.Combine(Root, "index.sqlite"), [1]);

        Assert.Equal([new SegmentEntry(Id, Header.Length)], store.List());
    }

    [Fact]
    public void A_store_whose_root_does_not_exist_yet_lists_nothing()
    {
        Assert.Empty(new FileSegmentStore(Root).List());
    }

    [Fact]
    public void A_completed_segment_is_closed_so_the_file_can_be_opened_for_itself_alone()
    {
        var store = new FileSegmentStore(Root);
        ISegmentWriter writer = store.Begin(Id, Header);
        writer.Complete();

        using var alone = new FileStream(SegmentFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(4, alone.Length);
        writer.Dispose();
    }

    [Fact]
    public void An_abandoned_segment_is_closed_too()
    {
        var store = new FileSegmentStore(Root);
        store.Begin(Id, Header).Dispose();

        using var alone = new FileStream(SegmentFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(4, alone.Length);
    }

    [Fact]
    public void A_partial_file_with_the_segments_name_is_never_written_over()
    {
        // After a power loss it may be a whole segment whose rename did not reach the disk.
        string partial = SegmentFile + FileSegmentStore.PartialSuffix;
        Directory.CreateDirectory(Path.GetDirectoryName(SegmentFile)!);
        File.WriteAllBytes(partial, [7, 7, 7, 7, 7, 7, 7, 7]);
        var store = new FileSegmentStore(Root);

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        Assert.Equal(SegmentStoreFailure.Io, error.Failure);
        Assert.Equal([partial], FilesUnderRoot());
        Assert.Equal([7, 7, 7, 7, 7, 7, 7, 7], File.ReadAllBytes(partial));
    }

    [Fact]
    public void A_root_that_cannot_be_a_directory_is_a_storage_failure_and_leaves_nothing_behind()
    {
        File.WriteAllText(Root, "a file where the volume should be");
        var store = new FileSegmentStore(Root);

        SegmentStoreException error = Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        Assert.NotNull(error.InnerException);
        Assert.StartsWith("Beginning segment gate/sub/2026-10-12/23/20261012T235959999Z.mp4 failed", error.Message, StringComparison.Ordinal);
        Assert.Equal([Root], Directory.EnumerateFileSystemEntries(_directory.Path));
    }

    [Fact]
    public void A_segment_whose_file_exists_is_refused_without_a_partial_file_left_behind()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SegmentFile)!);
        File.WriteAllBytes(SegmentFile, [9]);
        var store = new FileSegmentStore(Root);

        Assert.Throws<SegmentStoreException>(() => store.Begin(Id, Header));

        Assert.Equal([SegmentFile], FilesUnderRoot());
        Assert.Equal([9], File.ReadAllBytes(SegmentFile));
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), true, SegmentStoreFailure.DiskFull)] // ERROR_DISK_FULL
    [InlineData(unchecked((int)0x80070027), true, SegmentStoreFailure.DiskFull)] // ERROR_HANDLE_DISK_FULL
    [InlineData(unchecked((int)0x8007050F), true, SegmentStoreFailure.DiskFull)] // ERROR_DISK_QUOTA_EXCEEDED
    [InlineData(unchecked((int)0x80070013), true, SegmentStoreFailure.ReadOnly)] // ERROR_WRITE_PROTECT
    [InlineData(unchecked((int)0x80070020), true, SegmentStoreFailure.Io)] // ERROR_SHARING_VIOLATION
    [InlineData(unchecked((int)0x80131620), true, SegmentStoreFailure.Io)] // COR_E_IO, no Win32 code in it
    [InlineData(28, true, SegmentStoreFailure.Io)] // an errno means nothing on Windows
    [InlineData(28, false, SegmentStoreFailure.DiskFull)] // ENOSPC
    [InlineData(122, false, SegmentStoreFailure.DiskFull)] // EDQUOT on Linux
    [InlineData(30, false, SegmentStoreFailure.ReadOnly)] // EROFS
    [InlineData(5, false, SegmentStoreFailure.Io)] // EIO
    [InlineData(unchecked((int)0x80070070), false, SegmentStoreFailure.Io)] // a Windows code means nothing elsewhere
    public void An_io_error_is_sorted_by_the_code_the_operating_system_gave(int hresult, bool windows, SegmentStoreFailure expected)
    {
        var error = new IOException("failed", hresult);

        Assert.Equal(expected, SegmentStoreException.Classify(error, windows));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_refused_write_counts_as_read_only_on_every_system(bool windows)
    {
        Assert.Equal(SegmentStoreFailure.ReadOnly, SegmentStoreException.Classify(new UnauthorizedAccessException("denied"), windows));
    }

    [Fact]
    public void A_wrapped_error_keeps_the_cause_and_says_what_was_being_done()
    {
        var cause = new UnauthorizedAccessException("Access to the path is denied.");

        SegmentStoreException error = SegmentStoreException.From(cause, "Appending to segment x");

        Assert.Same(cause, error.InnerException);
        Assert.Equal(SegmentStoreFailure.ReadOnly, error.Failure);
        Assert.Equal("Appending to segment x failed (ReadOnly): Access to the path is denied.", error.Message);
    }

    [Fact]
    public void Only_file_system_exceptions_are_storage_failures()
    {
        Assert.True(SegmentStoreException.IsFileSystemError(new IOException()));
        Assert.True(SegmentStoreException.IsFileSystemError(new DirectoryNotFoundException()));
        Assert.True(SegmentStoreException.IsFileSystemError(new UnauthorizedAccessException()));
        Assert.False(SegmentStoreException.IsFileSystemError(new InvalidOperationException()));
    }
}
