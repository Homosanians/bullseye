using Bullseye.Media.Domain;
using Bullseye.Media.Host;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Recording;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.Logging;

namespace Bullseye.Tests.Unit.Host;

/// <summary>The run journal on the disk, and the service that keeps it: the outage at the start, the heartbeats, the stop mark.</summary>
public sealed class RunJournalFileTests : IDisposable
{
    private const string Version = "1.0.0+aaa";
    private const string BootId = "boot-a";

    private static readonly DateTimeOffset HeartbeatUtc = new(2026, 10, 30, 13, 2, 3, TimeSpan.Zero);
    private static readonly DateTimeOffset StartedUtc = new(2026, 10, 30, 13, 8, 44, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly RecordedLog _log = new();

    public void Dispose() => _directory.Dispose();

    private string JournalPath => Path.Combine(_directory.Path, RunJournalFile.FileName);

    private RunJournalService Service(ManualTimeProvider time) => new(JournalPath, time, Version, BootId, _log);

    private static Outage AnOutage(string id) =>
        new(id, HeartbeatUtc.AddHours(-2), HeartbeatUtc.AddHours(-1), OutageReason.LostPower, "1.0.0+old", Version);

    [Fact]
    public void A_journal_written_then_read_comes_back_equal()
    {
        var journal = new RunJournal(HeartbeatUtc, Version, BootId, StartedUtc, [AnOutage("0123456789abcdef"), AnOutage("fedcba9876543210")]);

        RunJournalFile.Write(JournalPath, journal);
        RunJournal? read = RunJournalFile.Read(JournalPath);

        Assert.NotNull(read);
        Assert.Equal(journal with { Pending = [] }, read with { Pending = [] });
        Assert.Equal(journal.Pending, read.Pending);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"HeartbeatUtc\":\"2026-10-30T13:02:03+00:00\",\"Vers")]
    [InlineData("{\"HeartbeatUtc\":\"2026-10-30T13:02:03+00:00\"}")]
    public void A_journal_that_cannot_be_read_counts_as_none(string content)
    {
        File.WriteAllText(JournalPath, content);

        Assert.Null(RunJournalFile.Read(JournalPath, out bool unreadable));
        Assert.True(unreadable);
    }

    [Fact]
    public void A_directory_in_place_of_the_journal_counts_as_none()
    {
        Directory.CreateDirectory(JournalPath);

        Assert.Null(RunJournalFile.Read(JournalPath, out bool unreadable));
        Assert.True(unreadable);
    }

    [Fact]
    public void No_journal_file_is_none_and_not_unreadable()
    {
        Assert.Null(RunJournalFile.Read(JournalPath, out bool unreadable));
        Assert.False(unreadable);
    }

    [Fact]
    public async Task The_pending_outage_is_saved_before_the_first_heartbeat()
    {
        RunJournalFile.Write(JournalPath, new RunJournal(HeartbeatUtc, Version, BootId, null, []));
        var time = new ManualTimeProvider(HeartbeatUtc.AddHours(-1));
        using RunJournalService service = Service(time);

        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        time.Advance(OutageReckoning.HeartbeatInterval);
        await time.NextDelayAsync();

        Assert.Equal(HeartbeatUtc, RunJournalFile.Read(JournalPath)!.HeartbeatUtc);
        Assert.Empty(RunJournalFile.Read(JournalPath)!.Pending);
        Assert.Empty(service.Pending);

        time.StepWallClock(TimeSpan.FromHours(2));
        time.Advance(OutageReckoning.HeartbeatInterval);
        await time.NextDelayAsync();

        RunJournal written = RunJournalFile.Read(JournalPath)!;
        Outage outage = Assert.Single(written.Pending);
        Assert.Equal(OutageReason.StoppedUnexpectedly, outage.Reason);
        Assert.Equal(HeartbeatUtc, outage.StartUtc);
        Assert.Equal(time.GetUtcNow(), outage.EndUtc);
        Assert.Equal(time.GetUtcNow(), written.HeartbeatUtc);
        Assert.Equal(outage, Assert.Single(service.Pending));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_heartbeat_is_written_every_ten_seconds()
    {
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);

        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        Assert.Equal(StartedUtc, RunJournalFile.Read(JournalPath)!.HeartbeatUtc);
        for (int beat = 1; beat <= 3; beat++)
        {
            time.Advance(OutageReckoning.HeartbeatInterval);
            await time.NextDelayAsync();
            Assert.Equal(StartedUtc + (OutageReckoning.HeartbeatInterval * beat), RunJournalFile.Read(JournalPath)!.HeartbeatUtc);
        }

        Assert.Empty(service.Pending);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Marking_the_stop_writes_the_stop_time_and_no_later_heartbeat_moves_it()
    {
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);
        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        time.Advance(TimeSpan.FromSeconds(3));

        service.MarkStopped();
        DateTimeOffset stoppedAt = time.GetUtcNow();
        Assert.Equal(stoppedAt, RunJournalFile.Read(JournalPath)!.StoppedUtc);

        time.Advance(OutageReckoning.HeartbeatInterval);
        await time.NextDelayAsync();
        RunJournal written = RunJournalFile.Read(JournalPath)!;
        Assert.Equal(stoppedAt, written.StoppedUtc);
        Assert.Equal(StartedUtc, written.HeartbeatUtc);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Acknowledged_outages_leave_the_journal()
    {
        Outage carried = AnOutage("0123456789abcdef");
        RunJournalFile.Write(JournalPath, new RunJournal(HeartbeatUtc, Version, BootId, HeartbeatUtc, [carried]));
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);
        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        Assert.Equal(2, service.Pending.Count);
        Outage reckoned = service.Pending[1];
        Assert.Equal(OutageReason.Stopped, reckoned.Reason);
        Assert.Matches("^[0-9a-f]{16}$", reckoned.Id);

        service.Acknowledge([reckoned.Id]);

        Assert.Equal(carried, Assert.Single(service.Pending));
        Assert.Equal(carried, Assert.Single(RunJournalFile.Read(JournalPath)!.Pending));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_carried_outage_acknowledged_while_the_clock_is_behind_does_not_come_back_once_the_clock_passes_the_old_heartbeat()
    {
        Outage carried = AnOutage("0123456789abcdef");
        RunJournalFile.Write(JournalPath, new RunJournal(HeartbeatUtc, Version, BootId, null, [carried]));
        var time = new ManualTimeProvider(HeartbeatUtc.AddHours(-1));
        using RunJournalService service = Service(time);
        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        Assert.Equal(carried, Assert.Single(service.Pending));

        service.Acknowledge([carried.Id]);
        time.StepWallClock(TimeSpan.FromHours(2));
        time.Advance(OutageReckoning.HeartbeatInterval);
        await time.NextDelayAsync();

        Outage reckoned = Assert.Single(service.Pending);
        Assert.NotEqual(carried.Id, reckoned.Id);
        Assert.Equal(OutageReason.StoppedUnexpectedly, reckoned.Reason);
        Assert.Equal(reckoned, Assert.Single(RunJournalFile.Read(JournalPath)!.Pending));
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Past_fifty_pending_outages_the_oldest_is_dropped()
    {
        List<Outage> carried = [.. Enumerable.Range(0, OutageReckoning.MaxPending).Select(index => AnOutage($"{index:x16}"))];
        RunJournalFile.Write(JournalPath, new RunJournal(HeartbeatUtc, Version, BootId, HeartbeatUtc, carried));
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);

        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();

        IReadOnlyList<Outage> pending = service.Pending;
        Assert.Equal(50, pending.Count);
        Assert.Equal(carried[1], pending[0]);
        Assert.Equal(OutageReason.Stopped, pending[^1].Reason);
        Assert.DoesNotContain(carried[0], pending);
        Assert.Equal(pending, RunJournalFile.Read(JournalPath)!.Pending);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_clock_behind_the_last_heartbeat_is_said_once()
    {
        RunJournalFile.Write(JournalPath, new RunJournal(HeartbeatUtc, Version, BootId, null, []));
        var time = new ManualTimeProvider(HeartbeatUtc.AddHours(-1));
        using RunJournalService service = Service(time);

        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        for (int beat = 0; beat < 3; beat++)
        {
            time.Advance(OutageReckoning.HeartbeatInterval);
            await time.NextDelayAsync();
        }

        LoggedLine said = Assert.Single(_log.At(LogLevel.Warning), line => line.Message.Contains("clock is behind", StringComparison.Ordinal));
        Assert.Equal(HeartbeatUtc, said.Properties["Heartbeat"]);
        Assert.Empty(service.Pending);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Acknowledgements_from_many_threads_leave_the_file_as_the_last_state()
    {
        List<Outage> carried = [.. Enumerable.Range(0, 40).Select(index => AnOutage($"{index:x16}"))];
        RunJournalFile.Write(JournalPath, new RunJournal(HeartbeatUtc, Version, BootId, HeartbeatUtc, carried));
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);
        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();

        await Task.WhenAll(carried.Take(30).Select(outage => Task.Run(() => service.Acknowledge([outage.Id]))));

        Assert.Equal(11, service.Pending.Count);
        Assert.Equal(service.Pending, RunJournalFile.Read(JournalPath)!.Pending);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_unreadable_journal_is_said_and_replaced_by_a_new_one()
    {
        File.WriteAllText(JournalPath, "{ cut sh");
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);

        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();

        Assert.Contains(_log.At(LogLevel.Warning), line => line.Message.Contains("could not be read", StringComparison.Ordinal));
        Assert.Equal(StartedUtc, RunJournalFile.Read(JournalPath)!.HeartbeatUtc);
        Assert.Empty(service.Pending);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_journal_that_cannot_be_written_does_not_stop_the_service()
    {
        Directory.CreateDirectory(JournalPath);
        var time = new ManualTimeProvider(StartedUtc);
        using RunJournalService service = Service(time);

        await service.StartAsync(CancellationToken.None);
        await time.NextDelayAsync();
        time.Advance(OutageReckoning.HeartbeatInterval);
        await time.NextDelayAsync();
        service.MarkStopped();

        Assert.Single(_log.At(LogLevel.Warning), line => line.Message.Contains("could not be written", StringComparison.Ordinal));
        await service.StopAsync(CancellationToken.None);
    }
}
