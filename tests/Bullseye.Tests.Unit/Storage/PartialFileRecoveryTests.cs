using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// What the file store does at start with files still named <c>.mp4.part</c>: after a power loss
/// on a file system that does not keep renames in order, such a file can be a whole segment.
/// </summary>
public sealed class PartialFileRecoveryTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly byte[] HeaderOnly = Mp4Builder.Moov(1, 90_000);
    private static readonly byte[] TwoFragments = Mp4Builder.Segment((0, 25), (90_000, 25));

    private readonly TempDirectory _directory = new();

    private string Root => Path.Combine(_directory.Path, "volume");

    public void Dispose() => _directory.Dispose();

    private static string Name(string camera, double afterSeconds = 0) =>
        SegmentPath.For(new SegmentId(camera, StreamRole.Main, T0.AddSeconds(afterSeconds)));

    private string Write(string relative, byte[] content)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private string[] Files() =>
    [
        .. Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(Root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal),
    ];

    [Fact]
    public void A_partial_file_with_a_header_and_a_whole_fragment_gets_its_final_name()
    {
        Write(Name("gate") + ".part", TwoFragments);

        PartialFileRecovery recovery = new FileSegmentStore(Root).RecoverPartialFiles();

        Assert.Equal([Name("gate")], recovery.Restored);
        Assert.Empty(recovery.Removed);
        Assert.Empty(recovery.Failed);
        Assert.Equal([Name("gate")], Files());
        Assert.Equal(TwoFragments, File.ReadAllBytes(Path.Combine(Root, Name("gate"))));
    }

    [Fact]
    public void A_partial_file_cut_inside_its_second_fragment_is_kept_for_the_first()
    {
        Write(Name("gate") + ".part", TwoFragments[..^10]);

        PartialFileRecovery recovery = new FileSegmentStore(Root).RecoverPartialFiles();

        Assert.Equal([Name("gate")], recovery.Restored);
        Assert.Equal([Name("gate")], Files());
    }

    public static TheoryData<byte[]> NoFootage => new()
    {
        HeaderOnly,
        HeaderOnly[..^5],
        Array.Empty<byte>(),
        new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 },
        Mp4Builder.Segment((0, 25))[..^10],
    };

    [Theory]
    [MemberData(nameof(NoFootage))]
    public void A_partial_file_without_a_whole_fragment_is_removed(byte[] content)
    {
        Write(Name("gate") + ".part", content);

        PartialFileRecovery recovery = new FileSegmentStore(Root).RecoverPartialFiles();

        Assert.Equal([Name("gate") + ".part"], recovery.Removed);
        Assert.Empty(recovery.Restored);
        Assert.Empty(Files());
    }

    [Fact]
    public void A_partial_file_whose_final_name_is_taken_is_left_alone_and_reported()
    {
        Write(Name("gate"), HeaderOnly);
        Write(Name("gate") + ".part", TwoFragments);

        PartialFileRecovery recovery = new FileSegmentStore(Root).RecoverPartialFiles();

        Assert.Equal([Name("gate") + ".part"], recovery.Failed);
        Assert.Empty(recovery.Restored);
        Assert.Empty(recovery.Removed);
        Assert.Equal([Name("gate"), Name("gate") + ".part"], Files());
        Assert.Equal(HeaderOnly, File.ReadAllBytes(Path.Combine(Root, Name("gate"))));
    }

    [Fact]
    public void Every_partial_file_on_the_volume_is_looked_at_and_nothing_else_is_touched()
    {
        Write(Name("gate"), TwoFragments);
        Write(Name("gate", 60) + ".part", TwoFragments);
        Write(Name("yard", 60) + ".part", HeaderOnly);
        Write(Name("yard", 120) + ".part", TwoFragments);
        Write("notes.part", [1, 2, 3]);
        Write("yard/readme.txt", [1]);

        PartialFileRecovery recovery = new FileSegmentStore(Root).RecoverPartialFiles();

        Assert.Equal([Name("gate", 60), Name("yard", 120)], recovery.Restored);
        Assert.Equal([Name("yard", 60) + ".part"], recovery.Removed);
        Assert.Empty(recovery.Failed);
        Assert.Equal(
            new[] { Name("gate"), Name("gate", 60), "notes.part", "yard/readme.txt", Name("yard", 120) }.Order(StringComparer.Ordinal),
            Files());
    }

    [Fact]
    public void A_volume_that_is_not_there_yet_has_nothing_to_recover()
    {
        PartialFileRecovery recovery = new FileSegmentStore(Root).RecoverPartialFiles();

        Assert.Empty(recovery.Restored);
        Assert.Empty(recovery.Removed);
        Assert.Empty(recovery.Failed);
        Assert.False(Directory.Exists(Root));
    }

    [Fact]
    public void A_recovered_segment_is_refused_when_it_is_begun_again()
    {
        Write(Name("gate") + ".part", TwoFragments);
        var store = new FileSegmentStore(Root);
        store.RecoverPartialFiles();

        Assert.Throws<SegmentStoreException>(() => store.Begin(new SegmentId("gate", StreamRole.Main, T0), new byte[] { 1 }));
        Assert.Equal(TwoFragments, File.ReadAllBytes(Path.Combine(Root, Name("gate"))));
    }

    [Fact]
    public async Task A_partial_file_this_store_is_beginning_is_left_to_its_begin_while_the_recording_runs()
    {
        // The recovery runs beside the recording now: a Begin's header-only partial file, between its write and its rename,
        // must not be taken for a crash's trace and removed.
        using var atMove = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var store = new FileSegmentStore(Root)
        {
            BeforeMove = _ =>
            {
                atMove.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            },
        };
        Task<ISegmentWriter> beginning = Task.Run(() => store.Begin(new SegmentId("gate", StreamRole.Main, T0), HeaderOnly));
        Assert.True(atMove.Wait(TimeSpan.FromSeconds(30)));

        PartialFileRecovery recovery = store.RecoverPartialFiles();
        release.Set();
        using ISegmentWriter writer = await beginning;

        Assert.Empty(recovery.Restored);
        Assert.Empty(recovery.Removed);
        Assert.Empty(recovery.Failed);
        Assert.Equal([Name("gate")], Files());
    }

    [Fact]
    public void A_stop_ends_the_listing()
    {
        Write(Name("gate") + ".part", TwoFragments);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => new FileSegmentStore(Root).RecoverPartialFiles(stopped.Token));
        Assert.Equal([Name("gate") + ".part"], Files());
    }
}
