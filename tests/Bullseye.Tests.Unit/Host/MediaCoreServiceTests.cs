using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>The start of a volume in the host process: the index first, which takes its lock, then the partial files.</summary>
public sealed class MediaCoreServiceTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly RecordedLog _log = new();

    public void Dispose() => _directory.Dispose();

    /// <summary>A partial file of a segment, with a header and no whole fragment: the recovery would remove it.</summary>
    private string PartialFile()
    {
        string file = Path.Combine(_directory.Path, SegmentPath.For(new SegmentId("gate", StreamRole.Main, RecorderHarness.StartUtc))) + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, [0, 0, 0, 8, (byte)'f', (byte)'t', (byte)'y', (byte)'p']);
        return file;
    }

    [Fact]
    public void A_second_process_on_the_same_volume_is_refused_before_it_touches_a_partial_file_the_first_may_be_writing()
    {
        var store = new FileSegmentStore(_directory.Path);
        using SegmentIndex first = MediaCoreService.OpenIndex(store, _log, TimeProvider.System);
        string partial = PartialFile();

        Assert.Throws<SegmentIndexException>(() => MediaCoreService.OpenIndex(new FileSegmentStore(_directory.Path), _log, TimeProvider.System));

        Assert.True(File.Exists(partial));
    }

    [Fact]
    public void A_volume_nobody_else_has_open_gets_its_partial_files_put_right_once_the_index_is_open()
    {
        string partial = PartialFile();

        using SegmentIndex index = MediaCoreService.OpenIndex(new FileSegmentStore(_directory.Path), _log, TimeProvider.System);

        Assert.False(File.Exists(partial));
        Assert.True(File.Exists(Path.Combine(_directory.Path, SegmentIndex.FileName)));
        Assert.Contains(_log.Lines, line => line.Message.Contains("Recovered the volume", StringComparison.Ordinal));
    }

    [Fact]
    public void An_index_file_the_process_may_not_open_is_moved_aside_once_and_a_new_one_is_made()
    {
        // The Docker case: the volume changed owner, the camera directories are writable, the old index file is not.
        // Unix only: Windows has no such mode bits, and root opens the file whatever they say.
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            return;
        }

        string path = Path.Combine(_directory.Path, SegmentIndex.FileName);
        MediaCoreService.OpenIndex(new FileSegmentStore(_directory.Path), _log, TimeProvider.System).Dispose();
        File.SetUnixFileMode(path, UnixFileMode.None);

        using SegmentIndex index = MediaCoreService.OpenIndex(new FileSegmentStore(_directory.Path), _log, TimeProvider.System, out string? setAside);

        Assert.NotNull(setAside);
        Assert.True(File.Exists(setAside));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path) & (UnixFileMode.UserRead | UnixFileMode.UserWrite));
        Assert.Equal(0, index.Totals().Segments);
        Assert.Contains(_log.Lines, line => line.Message.Contains("could not be used and was moved", StringComparison.Ordinal));
    }
}
