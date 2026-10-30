using Bullseye.Media.Domain;

namespace Bullseye.Tests.Unit.Media;

/// <summary>What the journal of the run before tells about the time Bullseye was down, one row of the spec's table each.</summary>
public sealed class RunJournalTests
{
    private const string Id = "0123456789abcdef";
    private const string Version = "1.0.0+aaa";

    private static readonly DateTimeOffset StartedUtc = new(2026, 10, 30, 13, 8, 44, TimeSpan.Zero);
    private static readonly DateTimeOffset StoppedUtc = new(2026, 10, 30, 13, 2, 10, TimeSpan.Zero);
    private static readonly DateTimeOffset HeartbeatUtc = new(2026, 10, 30, 13, 2, 3, TimeSpan.Zero);

    private static RunJournal Previous(DateTimeOffset? stoppedUtc, string? bootId = "boot-a", string version = Version) =>
        new(HeartbeatUtc, version, bootId, stoppedUtc, []);

    [Fact]
    public void A_clean_stop_on_the_same_version_is_a_stopped_outage_from_the_stop_time()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(StoppedUtc), Version, "boot-a", StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.Stopped, outage.Reason);
        Assert.Equal(StoppedUtc, outage.StartUtc);
        Assert.Equal(StartedUtc, outage.EndUtc);
        Assert.Equal(Id, outage.Id);
    }

    [Fact]
    public void A_clean_stop_on_another_version_is_an_update()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(StoppedUtc, version: "1.0.0+aaa"), "1.0.0+bbb", "boot-a", StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.Updated, outage.Reason);
        Assert.Equal("1.0.0+aaa", outage.FromVersion);
        Assert.Equal("1.0.0+bbb", outage.ToVersion);
    }

    [Fact]
    public void No_stop_mark_and_another_boot_id_is_lost_power_from_the_last_heartbeat()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(null, "boot-a"), Version, "boot-b", StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.LostPower, outage.Reason);
        Assert.Equal(HeartbeatUtc, outage.StartUtc);
        Assert.Equal(StartedUtc, outage.EndUtc);
    }

    [Fact]
    public void No_stop_mark_and_the_same_boot_id_is_an_unexpected_stop()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(null, "boot-a"), Version, "boot-a", StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.StoppedUnexpectedly, outage.Reason);
        Assert.Equal(HeartbeatUtc, outage.StartUtc);
    }

    [Fact]
    public void No_boot_id_on_either_side_counts_as_the_same_boot()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(null, bootId: null), Version, null, StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.StoppedUnexpectedly, outage.Reason);
    }

    [Fact]
    public void A_boot_id_known_on_one_side_only_counts_as_the_same_boot()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(null, bootId: null), Version, "boot-b", StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.StoppedUnexpectedly, outage.Reason);
    }

    [Fact]
    public void A_stop_that_never_wrote_its_mark_reads_as_unexpected()
    {
        Outage? outage = OutageReckoning.Reckon(Previous(stoppedUtc: null, "boot-a"), Version, "boot-a", StartedUtc, Id);

        Assert.NotNull(outage);
        Assert.Equal(OutageReason.StoppedUnexpectedly, outage.Reason);
    }

    [Fact]
    public void No_previous_journal_is_no_outage()
    {
        Assert.Null(OutageReckoning.Reckon(null, Version, "boot-a", StartedUtc, Id));
    }

    [Fact]
    public void A_start_before_the_last_heartbeat_is_no_outage_yet()
    {
        Assert.Null(OutageReckoning.Reckon(Previous(null), Version, "boot-a", HeartbeatUtc.AddSeconds(-1), Id));
    }

    [Fact]
    public void A_start_before_the_stop_mark_is_no_outage_yet()
    {
        Assert.Null(OutageReckoning.Reckon(Previous(StoppedUtc), Version, "boot-a", StoppedUtc.AddSeconds(-1), Id));
    }
}
