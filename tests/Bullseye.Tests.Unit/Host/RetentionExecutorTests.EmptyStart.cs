using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Media.Retention;
using Bullseye.Media.Storage;

namespace Bullseye.Tests.Unit.Host;

/// <summary>
/// A media core with no configuration yet (none saved, none sent: <see cref="CoreConfiguration.Empty"/>) knows no camera, no lock, no event
/// and no one's days. Retention deletes nothing on its word, by age or for space, under either strategy; nor does it delete a camera's
/// footage as that of a deleted camera. Once a configuration is known, retention runs as usual.
/// </summary>
public sealed partial class RetentionExecutorTests
{
    /// <summary>The empty start configuration, and the same with the limits and strategy that would delete most: still no configuration.</summary>
    public static TheoryData<string> EmptyStarts => ["as it is", "tiny limit, days", "tiny limit, space"];

    private static CoreConfiguration EmptyStart(string shape) => shape switch
    {
        "tiny limit, days" => CoreConfiguration.Empty with { SpaceLimitBytes = 1 * U },
        "tiny limit, space" => CoreConfiguration.Empty with { SpaceLimitBytes = 1 * U, RetentionStrategy = RetentionStrategy.Space },
        _ => CoreConfiguration.Empty,
    };

    [Theory]
    [MemberData(nameof(EmptyStarts))]
    public async Task With_no_configuration_known_nothing_is_ever_deleted_whatever_its_age_lock_event_or_the_space(string shape)
    {
        _configuration = EmptyStart(shape);
        _volume = new VolumeFigures(100 * U, 0);
        // Locks and events come with the configuration: a case's lock on the yard and an event on the drive are unknown to this core yet.
        SegmentId expired = Recorded(daysAgo: 400, units: 30);
        SegmentId locked = Recorded(daysAgo: 45, units: 30, camera: "yard");
        SegmentId evented = Recorded(daysAgo: 35, units: 30, camera: "drive", stream: StreamRole.Main);
        SegmentId young = Recorded(daysAgo: 0.01, units: 30);
        SegmentId[] all = [expired, locked, evented, young];

        RetentionReport report = await Executor().RunOnceAsync(CancellationToken.None);
        RetentionReport again = await Executor().RunOnceAsync(CancellationToken.None);

        Assert.Equal((0, 0L, 0), (report.Deleted, report.DeletedBytes, report.DeleteFailures));
        Assert.Equal(0, again.Deleted);
        Assert.Equal(all.ToHashSet(), OnDisk.ToHashSet());
        Assert.Equal(all.ToHashSet(), Rows.ToHashSet());
    }

    [Fact]
    public async Task Once_a_configuration_is_known_footage_past_its_days_goes_as_usual()
    {
        // The other side of the rule above: the guard is the missing configuration, not the footage.
        _configuration = CoreConfiguration.Empty;
        SegmentId expired = Recorded(daysAgo: 400);
        SegmentId young = Recorded(daysAgo: 1);
        RetentionExecutor executor = Executor();
        Assert.Equal(0, (await executor.RunOnceAsync(CancellationToken.None)).Deleted);

        _configuration = CoreConfiguration.Empty with { Version = 1 };
        RetentionReport report = await executor.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, report.Deleted);
        Assert.Equal([young], OnDisk);
        Assert.DoesNotContain(expired, Rows);
    }

    [Fact]
    public async Task With_no_configuration_known_no_camera_is_taken_for_a_deleted_one_and_its_footage_stays()
    {
        _configuration = CoreConfiguration.Empty;
        SegmentId footage = Recorded(daysAgo: 2, camera: "gate");

        await Assert.ThrowsAsync<MediaCoreNotReadyException>(() => Executor().DeleteCameraFootageAsync("gate", [], dryRun: false, CancellationToken.None));
        await Assert.ThrowsAsync<MediaCoreNotReadyException>(() => Executor().DeleteCameraFootageAsync("gate", [], dryRun: true, CancellationToken.None));

        Assert.Equal([footage], OnDisk);
        Assert.Equal([footage], Rows);
    }
}
