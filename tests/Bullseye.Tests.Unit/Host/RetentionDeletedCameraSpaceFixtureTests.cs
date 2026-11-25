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
/// Space retention with a deleted camera on a real volume: files on disk under a recordings root and a real index beside it, live
/// cameras (one whose id starts like the deleted one's), clips of cases on the deleted camera and on a live one, a file in the root
/// that is no segment, one in the deleted camera's folder and one outside the root. Space needs exactly what the deleted camera holds
/// outside the cases: that goes, and every other byte is compared.
/// </summary>
public sealed class RetentionDeletedCameraSpaceFixtureTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly string[] Live = ["gate", "nvt-30"];

    private readonly TempDirectory _directory = new();
    private readonly ManualTimeProvider _time = new(Now);
    private readonly string _root;
    private readonly string _outside;
    private readonly FileSegmentStore _store;
    private readonly SegmentIndex _index;
    private int _seed;

    public RetentionDeletedCameraSpaceFixtureTests()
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

    /// <summary>A one-minute segment of random bytes that started <paramref name="hoursAgo"/>, on disk and in the index.</summary>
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

    private long SizeOf(SegmentId id) => new FileInfo(FileOf(id)).Length;

    private static LockedRange LockOn(SegmentId id) => new(id.CameraId, id.StartUtc.AddSeconds(10), id.StartUtc.AddSeconds(20));

    [Fact]
    public async Task Space_takes_exactly_the_deleted_cameras_footage_outside_the_cases_and_every_other_byte_stays()
    {
        // nvt-3, deleted 29 days ago: both streams over its last hours, the newest a sub segment alone in its last hour.
        List<SegmentId> goes = [];
        foreach (double hour in (double[])[700, 699, 698, 697.5])
        {
            goes.Add(Recorded("nvt-3", StreamRole.Main, hour));
            goes.Add(Recorded("nvt-3", StreamRole.Sub, hour));
        }

        goes.Add(Recorded("nvt-3", StreamRole.Sub, 697));
        // A clip of a case holds an instant of nvt-3, both its streams. The control plane sends no such lock for a deleted camera today
        // (removing a camera releases its clips); the core keeps any lock it is given, and that is what this pins.
        SegmentId caseOnDeleted = goes[2];
        SegmentId[] heldOnDeleted = [goes[2], goes[3]];
        goes.RemoveAll(heldOnDeleted.Contains);

        // Live cameras, younger than nvt-3 but nowhere near their newest hour, and a clip of a case on one of them.
        foreach (string camera in Live)
        {
            for (int hour = 300; hour >= 250; hour -= 10)
            {
                Recorded(camera, StreamRole.Main, hour);
                Recorded(camera, StreamRole.Sub, hour);
            }
        }

        SegmentId caseOnLive = Recorded("gate", StreamRole.Main, 320);

        await File.WriteAllTextAsync(Path.Combine(_root, "notes.txt"), "kept");
        await File.WriteAllTextAsync(Path.Combine(_root, "nvt-3", "readme.txt"), "kept");
        await File.WriteAllTextAsync(Path.Combine(_outside, "nvt-3.mp4"), "kept");

        long total = _index.Totals().ClosedBytes;
        long goesBytes = goes.Sum(SizeOf);
        CoreConfiguration configuration = CoreConfiguration.Empty with
        {
            Version = 3,
            RetentionStrategy = RetentionStrategy.Space,
            SpaceLimitBytes = total - goesBytes,
            Cameras = [.. Live.Select(id => new CoreCamera(id, null, null, [new CoreStream(StreamRole.Main, new Uri("rtsp://192.0.2.20/main"), TimeSpan.FromSeconds(20), Recorded: true), new CoreStream(StreamRole.Sub, new Uri("rtsp://192.0.2.20/sub"), TimeSpan.FromSeconds(20), Recorded: true)], CoreConfiguration.DefaultRetention))],
            Locked = [LockOn(caseOnDeleted), LockOn(caseOnLive)],
        };
        var marks = new RetentionMarks([], configuration.Locked);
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

        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal((goes.Count, goesBytes, 0), (report.Deleted, report.DeletedBytes, report.DeleteFailures));
        Dictionary<string, string> expected = before.Where(file => !deleted.Contains(file.Key)).ToDictionary(StringComparer.Ordinal);
        Assert.Equal(expected, Hashes());
        Assert.Equal(total - goesBytes, _index.Totals().ClosedBytes);
        Assert.Equal(heldOnDeleted.ToHashSet(), _index.AllClosed().Where(segment => segment.Id.CameraId == "nvt-3").Select(segment => segment.Id).ToHashSet());
        Assert.Equal(
            _store.List().Select(entry => entry.Id).ToHashSet(),
            _index.AllClosed().Select(segment => segment.Id).ToHashSet());

        // A repeat deletes nothing more.
        Assert.Equal(0, (await executor.RunOnceAsync(CancellationToken.None)).Deleted);
        Assert.Equal(expected, Hashes());
    }
}
