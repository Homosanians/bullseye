using Bullseye.Media.Domain;
using Bullseye.Media.Storage;
using Bullseye.Tests.Unit.Mp4;

namespace Bullseye.Tests.Unit.Storage;

/// <summary>
/// A listing that does not show a file is no proof that the file is gone. Each test here takes footage
/// out of the store's sight without deleting it, on a real directory tree, and reconciles: the index
/// must still hold every row, or its totals would stop counting footage that is on the disk.
/// </summary>
public sealed class SegmentIndexListingTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 10, 12, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] CameraIds = ["gate", "yard", "dock"];

    private readonly TempDirectory _directory = new();
    private readonly FileSegmentStore _store;
    private readonly SegmentIndex _index;

    public SegmentIndexListingTests()
    {
        _store = new FileSegmentStore(Path.Combine(_directory.Path, "recordings"));
        foreach (string camera in CameraIds)
        {
            for (int minute = 0; minute < 5; minute++)
            {
                using ISegmentWriter writer = _store.Begin(new SegmentId(camera, StreamRole.Sub, T0.AddMinutes(minute)), Mp4Builder.Segment((0, 25)));
                writer.Complete();
            }
        }

        _index = SegmentIndex.OpenOrRebuild(Path.Combine(_directory.Path, SegmentIndex.FileName), _store, TimeProvider.System, out IndexRecovery recovery);
        Assert.Equal(15, recovery.Added);
    }

    public void Dispose()
    {
        _index.Dispose();
        _directory.Dispose();
    }

    private string CameraDirectory(string camera) => Path.Combine(_store.Root, camera);

    private void AssertEveryRowIsStillThere()
    {
        IndexTotals before = _index.Totals();

        IndexRecovery recovery = _index.AddMissing(_store);

        Assert.Equal(0, recovery.Removed);
        Assert.Null(recovery.ListingFailure);
        Assert.Equal(15, _index.AllClosed().Count);
        Assert.Equal(before, _index.Totals());
    }

    [Fact]
    public void Camera_directories_that_were_moved_away_cost_no_row()
    {
        string elsewhere = Path.Combine(_directory.Path, "elsewhere");
        Directory.CreateDirectory(elsewhere);
        foreach (string camera in CameraIds)
        {
            Directory.Move(CameraDirectory(camera), Path.Combine(elsewhere, camera));
        }

        Assert.Empty(_store.List());
        AssertEveryRowIsStillThere();
    }

    [Fact]
    public void A_camera_directory_that_was_renamed_to_another_spelling_costs_no_row()
    {
        // In two steps, because a file system that ignores case does not rename "gate" to "Gate" in one.
        Directory.Move(CameraDirectory("gate"), CameraDirectory("gate-moving"));
        Directory.Move(CameraDirectory("gate-moving"), CameraDirectory("Gate"));

        Assert.Equal(10, _store.List().Count());
        AssertEveryRowIsStillThere();
    }

    [DirectoryLinkFact]
    public void A_camera_directory_that_became_a_link_costs_no_row()
    {
        string real = Path.Combine(_directory.Path, "moved-to-another-disk");
        Directory.Move(CameraDirectory("gate"), real);
        Assert.True(Links.TryCreateDirectoryLink(CameraDirectory("gate"), real));

        Assert.Equal(10, _store.List().Count());
        AssertEveryRowIsStillThere();
    }
}
