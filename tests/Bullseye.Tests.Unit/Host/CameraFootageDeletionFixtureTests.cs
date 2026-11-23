using System.Security.Cryptography;
using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// Deleting a deleted camera's footage on a real volume: files on disk under a recordings root, a real index beside it,
/// several cameras (live ones whose ids resemble the deleted one's, another deleted camera), clips of an open case, event
/// footage, a file in the root that is no segment and a file outside the root. Every byte that should stay is compared.
/// </summary>
public sealed class CameraFootageDeletionFixtureTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Live = ["nvt-30", "nvt", "nvt-3-gantry"];
    private static readonly string[] Staying = [.. Live, "old-cam"];

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly string _root;
    private readonly string _outside;
    private readonly FileSegmentStore _store;
    private readonly SegmentIndex _index;
    private int _seed;

    public CameraFootageDeletionFixtureTests()
    {
        _root = Path.Combine(_directory.Path, "recordings");
        _outside = Path.Combine(_directory.Path, "elsewhere");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        _store = new FileSegmentStore(_root);
        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, _time, out _);
    }

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    private SegmentId Recorded(string camera, StreamRole stream, double hoursAgo)
    {
        var id = new SegmentId(camera, stream, DateTimeOffset.FromUnixTimeMilliseconds(Now.AddHours(-hoursAgo).ToUnixTimeMilliseconds()));
        byte[] bytes = new byte[4_096 + (_seed * 7)];
        new Random(++_seed).NextBytes(bytes);
        using (ISegmentWriter writer = _store.Begin(id, bytes))
        {
            writer.Complete();
        }

        _index.Opened(id, bytes.Length);
        _index.Grown(id, bytes.Length, (long)(60 * MediaTime.ClockRate), new KeyframeEntry(0, 1));
        _index.Closed(id);
        return id;
    }

    /// <summary>Every file under the test's directory but the index, by path, with the SHA-256 of its bytes.</summary>
    private Dictionary<string, string> Hashes() => Directory
        .EnumerateFiles(_directory.Path, "*", SearchOption.AllDirectories)
        .Where(path => !Path.GetFileName(path).StartsWith(SegmentIndex.FileName, StringComparison.Ordinal))
        .ToDictionary(path => path, path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), StringComparer.Ordinal);

    private string FileOf(SegmentId id) => Path.GetFullPath(Path.Combine(_root, SegmentPath.For(id)));

    [Fact]
    public async Task Everything_that_should_stay_is_still_there_byte_for_byte()
    {
        // The deleted camera: regular footage, event footage, and footage clips of an open case hold.
        List<SegmentId> goes = [];
        for (int hour = 30; hour >= 2; hour--)
        {
            goes.Add(Recorded("nvt-3", StreamRole.Main, hour));
            goes.Add(Recorded("nvt-3", StreamRole.Sub, hour));
        }

        SegmentId caseMain = Recorded("nvt-3", StreamRole.Main, 40);
        SegmentId caseSub = Recorded("nvt-3", StreamRole.Sub, 40);
        goes.Remove(caseMain);
        goes.Remove(caseSub);

        // Cameras that stay: live ones whose ids start like the deleted one's or that it starts like, and another deleted camera.
        foreach (string camera in Staying)
        {
            for (int hour = 30; hour >= 20; hour -= 5)
            {
                Recorded(camera, StreamRole.Main, hour);
                Recorded(camera, StreamRole.Sub, hour);
            }
        }

        // Files that are no segment: one in the root, one in the deleted camera's own folder, one outside the root.
        await File.WriteAllTextAsync(Path.Combine(_root, "notes.txt"), "kept");
        await File.WriteAllTextAsync(Path.Combine(_root, "nvt-3", "readme.txt"), "kept");
        await File.WriteAllTextAsync(Path.Combine(_outside, "nvt-3.mp4"), "kept");

        // Event footage of the deleted camera: an event over hours 10 to 8, which retention would keep for the event days.
        var marks = new RetentionMarks(
            [new RecordedEvent("nvt-3", Now.AddHours(-10), Now.AddHours(-8), Counted: true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5))],
            []);
        CoreConfiguration configuration = CoreConfiguration.Empty with
        {
            Version = 3,
            Cameras = [.. Live.Select(id => new CoreCamera(id, null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.20/main"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention))],
        };
        using var executor = new RetentionExecutor(
            _index,
            _store,
            work =>
            {
                work();
                return true;
            },
            () => configuration,
            () => new VolumeFigures(1L << 40, 1L << 39),
            _time,
            new RecordedLog(),
            new RetentionExecutorOptions { MinReserveBytes = 0, ReserveShare = 0 },
            marks: () => marks);

        Dictionary<string, string> before = Hashes();
        HashSet<string> deleted = [.. goes.Select(FileOf)];
        Assert.Subset(before.Keys.ToHashSet(StringComparer.Ordinal), deleted);
        var caseKeeps = new LockedRange("nvt-3", Now.AddHours(-40).AddSeconds(10), Now.AddHours(-40).AddSeconds(20));

        CameraFootageDeletion would = await executor.DeleteCameraFootageAsync("nvt-3", [caseKeeps], dryRun: true, CancellationToken.None);
        Assert.Equal(before, Hashes());
        CameraFootageDeletion done = await executor.DeleteCameraFootageAsync("nvt-3", [caseKeeps], dryRun: false, CancellationToken.None);

        Assert.Equal((goes.Count, 2), (would.Segments, would.KeptSegments));
        Assert.Equal((goes.Count, 0, 2, 2), (done.Segments, done.Failures, done.KeptSegments, done.LeftSegments));
        Dictionary<string, string> after = Hashes();
        Dictionary<string, string> expected = before.Where(file => !deleted.Contains(file.Key)).ToDictionary(StringComparer.Ordinal);
        Assert.Equal(expected, after);
        Assert.True(File.Exists(FileOf(caseMain)) && File.Exists(FileOf(caseSub)));
        Assert.Equal(
            _store.List().Select(entry => entry.Id).ToHashSet(),
            _index.AllClosed().Select(segment => segment.Id).ToHashSet());
    }
}
