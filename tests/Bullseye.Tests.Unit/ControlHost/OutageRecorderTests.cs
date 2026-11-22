using System.Diagnostics.Metrics;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The outage recorder inside the system event watch, against a real media link on a <see cref="FakeMediaCore"/>, a clock the test moves,
/// the real stores on a temporary directory and a bus that keeps what is published. A pass is run by hand and waits for its acknowledgement.
/// </summary>
public sealed class OutageRecorderTests
{
    private static readonly DateTimeOffset Start = LogsHarness.Start;
    private static readonly TimeSpan Grace = SystemEventWatch.RecorderGrace;

    [Fact]
    public async Task An_outage_in_the_status_becomes_one_finished_bullseye_offline_event()
    {
        using var rig = new Rig();
        DateTimeOffset down = Start.AddMinutes(-6);
        DateTimeOffset up = Start;
        rig.Started(up);
        rig.Offer("a1", down, up, Wire.OutageReason.LostPower);

        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal(EventIds.Prefix(down) + "a1", e.Id);
        Assert.Equal((EventSources.System, SystemEventKinds.BullseyeOffline, (string?)null, EventSeverity.Error), (e.Source, e.Kind, e.CameraId, e.Severity));
        Assert.Equal((down, (DateTimeOffset?)up), (e.StartUtc, e.EndUtc));
        Assert.Equal($"Bullseye was down from {rig.Clock(down)} to {rig.Clock(up)}: lost power.", e.Message);
        Assert.Equal(OutageData.LostPower, e.Data[OutageData.Reason]);
        Assert.Equal("a1", e.Data[OpenEvents.KeyName]);
        EventChange started = Assert.Single(rig.Bus.Changes);
        Assert.Equal((EventPhase.Started, e.Id), (started.Phase, started.Event.Id));
        Assert.Equal(["a1"], rig.Media.OutagesAcknowledged);
        Assert.Empty(rig.Media.Status.Outages);
    }

    [Fact]
    public async Task An_update_names_the_version_it_went_to()
    {
        using var rig = new Rig();
        DateTimeOffset down = Start.AddMinutes(-2);
        rig.Started(Start);
        rig.Offer("u1", down, Start, Wire.OutageReason.Updated, from: "1.0.0+aaa", to: "1.0.0+bbb");

        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal(EventSeverity.Info, e.Severity);
        Assert.Equal(OutageData.Updated, e.Data[OutageData.Reason]);
        Assert.Equal($"Bullseye was down from {rig.Clock(down)} to {rig.Clock(Start)}: updated.", e.Message);
        Assert.Equal("1.0.0+bbb", e.Data[OutageData.ToVersion]);
    }

    [Fact]
    public async Task Reporting_the_same_outage_twice_records_one_event()
    {
        using var rig = new Rig();
        rig.Started(Start);
        rig.Offer("a1", Start.AddMinutes(-3), Start, Wire.OutageReason.StoppedUnexpectedly);

        // The acknowledgement fails, and this process restarts before it is made again: the media core offers the outage again.
        await rig.Link.SyncOnceAsync(CancellationToken.None);
        rig.Media.Down = true;
        rig.Watch.Pass();
        await rig.Recorder.Acknowledging;
        rig.Media.Down = false;
        Assert.Single(rig.Media.Status.Outages);
        Assert.Empty(rig.Media.OutagesAcknowledged);

        rig.Restart();
        rig.Advance(TimeSpan.FromSeconds(5));
        await rig.PassAsync();

        Assert.Single(rig.Outages());
        Assert.Single(rig.Bus.Changes, change => change.Phase == EventPhase.Started);
        Assert.DoesNotContain(rig.Bus.Changes, change => change.Phase == EventPhase.Updated);
        Assert.Equal(["a1"], rig.Media.OutagesAcknowledged);
        Assert.Single(rig.Logs.Logs.Lines, line => line.Message.StartsWith("The recorder's outages could not be acknowledged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_outage_within_the_grace_of_the_last_one_extends_it()
    {
        using var rig = new Rig();
        DateTimeOffset a = Start.AddMinutes(-10);
        DateTimeOffset b = a.AddSeconds(90);
        DateTimeOffset end = a.AddMinutes(2);
        rig.Started(end);
        rig.Offer("a", a, a.AddMinutes(1), Wire.OutageReason.Stopped);
        rig.Offer("b", b, end, Wire.OutageReason.LostPower);

        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal((a, (DateTimeOffset?)end), (e.StartUtc, e.EndUtc));
        Assert.Equal(EventSeverity.Error, e.Severity);
        Assert.Equal(OutageData.LostPower, e.Data[OutageData.Reason]);
        Assert.Equal($"Bullseye was down from {rig.Clock(a)} to {rig.Clock(end)}: lost power.", e.Message);
        Assert.Equal([EventPhase.Started, EventPhase.Updated], rig.Bus.Changes.Where(change => change.Phase != EventPhase.Ended).Select(change => change.Phase));
        Assert.Equal(["a", "b"], rig.Media.OutagesAcknowledged);
    }

    [Fact]
    public async Task A_worse_reason_that_absorbs_an_update_drops_its_version()
    {
        using var rig = new Rig();
        DateTimeOffset a = Start.AddMinutes(-10);
        DateTimeOffset end = a.AddMinutes(2);
        rig.Started(end);
        rig.Offer("a", a, a.AddMinutes(1), Wire.OutageReason.Updated, from: "1.0.0+aaa", to: "1.0.0+bbb");
        rig.Offer("b", a.AddSeconds(90), end, Wire.OutageReason.LostPower);

        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal(OutageData.LostPower, e.Data[OutageData.Reason]);
        Assert.DoesNotContain(OutageData.ToVersion, e.Data.Keys);
    }

    [Fact]
    public async Task A_later_update_replaces_the_version_of_the_one_before()
    {
        using var rig = new Rig();
        DateTimeOffset a = Start.AddMinutes(-10);
        DateTimeOffset end = a.AddMinutes(2);
        rig.Started(end);
        rig.Offer("a", a, a.AddMinutes(1), Wire.OutageReason.Updated, from: "1.0.0+aaa", to: "1.0.0+bbb");
        rig.Offer("b", a.AddSeconds(90), end, Wire.OutageReason.Updated, from: "1.0.0+bbb", to: "1.0.0+ccc");

        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal("1.0.0+ccc", e.Data[OutageData.ToVersion]);
        Assert.EndsWith("updated.", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_merged_outage_offered_again_after_its_event_settled_records_nothing_more()
    {
        using var rig = new Rig();
        DateTimeOffset a = Start.AddMinutes(-10);
        DateTimeOffset end = a.AddMinutes(2);
        rig.Started(Start);
        rig.Offer("a", a, a.AddMinutes(1), Wire.OutageReason.Stopped);
        rig.Offer("b", a.AddSeconds(90), end, Wire.OutageReason.LostPower);

        // The acknowledgements fail until the merged event has settled; then both outages are offered again.
        await rig.PassFailingAcknowledgementAsync();
        rig.Advance(Grace);
        await rig.PassFailingAcknowledgementAsync();
        Assert.Single(rig.Bus.Changes, change => change.Phase == EventPhase.Ended);
        rig.Advance(TimeSpan.FromSeconds(5));
        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal((a, (DateTimeOffset?)end), (e.StartUtc, e.EndUtc));
        Assert.Equal([EventPhase.Started, EventPhase.Updated, EventPhase.Ended], rig.Bus.Changes.Select(change => change.Phase));
        Assert.Equal(["a", "b"], rig.Media.OutagesAcknowledged);
    }

    [Fact]
    public async Task An_acknowledgement_that_throws_anything_is_logged_and_made_again()
    {
        using var rig = new Rig();
        rig.Started(Start);
        rig.Offer("a1", Start.AddMinutes(-1), Start, Wire.OutageReason.Stopped);
        rig.Media.AcknowledgeFailure = new ObjectDisposedException("channel");

        await rig.PassAsync();
        Assert.True(rig.Recorder.Acknowledging.IsCompletedSuccessfully);
        Assert.Single(rig.Logs.Logs.Lines, line => line.Message.StartsWith("The recorder's outages could not be acknowledged (ObjectDisposedException)", StringComparison.Ordinal));

        rig.Media.AcknowledgeFailure = null;
        rig.Advance(TimeSpan.FromSeconds(5));
        await rig.PassAsync();

        Assert.Equal(["a1"], rig.Media.OutagesAcknowledged);
    }

    [Fact]
    public async Task An_outage_notifies_once_the_recorder_has_run_for_the_grace()
    {
        using var rig = new Rig();
        rig.Started(Start);
        rig.Offer("a1", Start.AddMinutes(-5), Start, Wire.OutageReason.LostPower);
        await rig.PassAsync();

        rig.Advance(Grace - TimeSpan.FromSeconds(1));
        await rig.PassAsync();
        Assert.DoesNotContain(rig.Bus.Changes, change => change.Phase == EventPhase.Ended);

        rig.Advance(TimeSpan.FromSeconds(1));
        await rig.PassAsync();
        rig.Advance(TimeSpan.FromSeconds(5));
        await rig.PassAsync();

        EventChange ended = Assert.Single(rig.Bus.Changes, change => change.Phase == EventPhase.Ended);
        Assert.Equal("true", ended.Event.Data[OutageData.Notified]);
        Assert.Equal("true", Assert.Single(rig.Outages()).Data[OutageData.Notified]);
    }

    [Fact]
    public async Task An_outage_does_not_notify_while_the_recorder_keeps_restarting()
    {
        using var rig = new Rig();
        rig.Started(Start);
        rig.Offer("a1", Start.AddMinutes(-5), Start, Wire.OutageReason.StoppedUnexpectedly);
        await rig.PassAsync();

        // Started again 50 s later, its outage not reported yet: its own run has not lasted the grace.
        rig.Advance(TimeSpan.FromSeconds(50));
        rig.Started(rig.Now);
        rig.Advance(TimeSpan.FromSeconds(15));
        await rig.PassAsync();

        Assert.DoesNotContain(rig.Bus.Changes, change => change.Phase == EventPhase.Ended);
    }

    [Fact]
    public async Task An_outage_left_unsettled_by_a_restart_notifies_after_the_next_start()
    {
        DateTimeOffset end = Start.AddSeconds(-30);
        using var rig = new Rig(logs => logs.Events.Insert(new BoxEvent(
            EventIds.Prefix(end.AddMinutes(-5)) + "a1",
            EventSources.System,
            SystemEventKinds.BullseyeOffline,
            null,
            EventSeverity.Error,
            end.AddMinutes(-5),
            end,
            "Bullseye was down.",
            new Dictionary<string, string> { [OpenEvents.KeyName] = "a1", [OutageData.Reason] = OutageData.LostPower })));
        rig.Started(end);

        await rig.PassAsync();
        Assert.Empty(rig.Bus.Changes);

        rig.Advance(TimeSpan.FromSeconds(30));
        await rig.PassAsync();
        rig.Advance(TimeSpan.FromSeconds(5));
        await rig.PassAsync();

        EventChange ended = Assert.Single(rig.Bus.Changes);
        Assert.Equal(EventPhase.Ended, ended.Phase);
        Assert.Equal("true", Assert.Single(rig.Outages()).Data[OutageData.Notified]);
    }

    [Fact]
    public async Task An_outage_that_overlaps_a_recorder_unreachable_is_quiet()
    {
        using var rig = new Rig();
        rig.Started(Start.AddDays(-1));
        await rig.PassAsync();

        rig.Media.Down = true;
        for (int pass = 0; pass < 14; pass++)
        {
            rig.Advance(TimeSpan.FromSeconds(5));
            await rig.PassAsync();
        }

        BoxEvent unreachable = Assert.Single(rig.Open.Open());
        Assert.Equal(SystemEventKinds.RecorderUnreachable, unreachable.Kind);

        rig.Advance(TimeSpan.FromSeconds(10));
        DateTimeOffset up = Start.AddSeconds(78);
        rig.Media.Down = false;
        rig.Started(up);
        rig.Offer("a1", Start.AddSeconds(2), up, Wire.OutageReason.StoppedUnexpectedly);
        await rig.PassAsync();

        BoxEvent outage = Assert.Single(rig.Outages());
        Assert.Equal("true", outage.Data[OutageData.Quiet]);
        Assert.Empty(rig.Open.Open());
        Assert.Equal(up, rig.Logs.Events.Find(unreachable.Id)!.EndUtc);
    }

    [Theory]
    [InlineData(Wire.OutageReason.StoppedUnexpectedly, false)]
    [InlineData(Wire.OutageReason.LostPower, false)]
    [InlineData(Wire.OutageReason.Updated, true)]
    public async Task A_quiet_unreachable_of_a_start_quiets_only_an_update_and_a_crash_or_power_loss_is_still_told(Wire.OutageReason reason, bool quiet)
    {
        // F3 review: a recorder silent since our own start is recorded quiet (a planned restart). It told no one, so it makes the outage quiet
        // only when the outage was an update; after a crash or a power loss that took over a minute to come back, the outage is told.
        using var rig = new Rig();
        rig.Media.Down = true;
        for (int pass = 0; pass < 14; pass++)
        {
            await rig.PassAsync();
            rig.Advance(TimeSpan.FromSeconds(5));
        }

        BoxEvent unreachable = Assert.Single(rig.Open.Open());
        Assert.Equal("true", unreachable.Data[OutageData.Quiet]);

        DateTimeOffset up = rig.Now;
        rig.Media.Down = false;
        rig.Started(up);
        rig.Offer("b1", Start.AddMinutes(-2), up, reason);
        await rig.PassAsync();

        BoxEvent outage = Assert.Single(rig.Outages());
        Assert.Equal(quiet, outage.Data.ContainsKey(OutageData.Quiet));
        Assert.Empty(rig.Open.Open());
        Assert.Equal(up, rig.Logs.Events.Find(unreachable.Id)!.EndUtc);
    }

    [Fact]
    public async Task A_clean_stop_is_still_recorded_and_notified()
    {
        using var rig = new Rig();
        rig.Started(Start);
        rig.Offer("s1", Start.AddMinutes(-1), Start, Wire.OutageReason.Stopped);

        await rig.PassAsync();
        rig.Advance(Grace);
        await rig.PassAsync();

        BoxEvent e = Assert.Single(rig.Outages());
        Assert.Equal(EventSeverity.Info, e.Severity);
        Assert.Equal(OutageData.Stopped, e.Data[OutageData.Reason]);
        Assert.Equal($"Bullseye was down from {rig.Clock(Start.AddMinutes(-1))} to {rig.Clock(Start)}: stopped.", e.Message);
        Assert.False(e.Data.ContainsKey(OutageData.Quiet));
        Assert.Equal([EventPhase.Started, EventPhase.Ended], rig.Bus.Changes.Select(change => change.Phase));
    }

    [Fact]
    public async Task Acknowledging_no_outage_makes_no_call()
    {
        using var rig = new Rig();
        rig.Media.Down = true;

        // A call would throw, the media core being away.
        await rig.Link.AcknowledgeOutagesAsync([], CancellationToken.None);

        Assert.Empty(rig.Media.OutagesAcknowledged);
    }

    [Fact]
    public async Task Acknowledging_outages_forwards_their_ids()
    {
        using var rig = new Rig();

        await rig.Link.AcknowledgeOutagesAsync(["x1", "y2"], CancellationToken.None);

        Assert.Equal(["x1", "y2"], rig.Media.OutagesAcknowledged);
    }

    private sealed class RecordingBus : IEventBus
    {
        private readonly Lock _gate = new();
        private readonly List<EventChange> _changes = [];

        public IReadOnlyList<EventChange> Changes
        {
            get
            {
                lock (_gate)
                {
                    return [.. _changes];
                }
            }
        }

        public void Publish(EventChange change)
        {
            lock (_gate)
            {
                _changes.Add(change);
            }
        }

        public IDisposable Subscribe(string name, Func<EventChange, CancellationToken, ValueTask> handler) => new Nothing();

        private sealed class Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class Rig : IDisposable
    {
        private readonly Meter _meter = new("Bullseye.Control");
        private readonly ControlDatabase _control;

        public Rig(Action<LogsHarness>? before = null)
        {
            Logs = new LogsHarness();
            before?.Invoke(Logs);
            _control = ControlDatabase.Open(Path.Combine(Logs.Directory.Path, ControlDatabase.FileName));
            Cameras = new CameraStore(_control, new SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], SecretPurposes.CameraCredential), Logs.Time);
            Settings = new SettingsStore(_control, Logs.Time, _meter);
            Media = new FakeMediaCore();
            Link = new MediaLink(Media, _control, Cameras, Settings, Logs.Time, Logs.Loggers, _meter);
            Restart();
        }

        public LogsHarness Logs { get; }

        public CameraStore Cameras { get; }

        public SettingsStore Settings { get; }

        public FakeMediaCore Media { get; }

        public MediaLink Link { get; }

        public RecordingBus Bus { get; } = new();

        public OpenEvents Open { get; private set; } = null!;

        public OutageRecorder Recorder { get; private set; } = null!;

        public SystemEventWatch Watch { get; private set; } = null!;

        public DateTimeOffset Now => Logs.Time.GetUtcNow();

        /// <summary>A new control process on the same files and media link: nothing carried over in memory.</summary>
        public void Restart()
        {
            Open = new OpenEvents(Logs.Events, Bus, Logs.Time, Logs.Loggers);
            Recorder = new OutageRecorder(Link, Logs.Events, Open, Logs.Time, Logs.Loggers);
            Watch = new SystemEventWatch(Link, Cameras, Settings, Open, Recorder, new Bullseye.Control.Host.Health.CameraHealthPass(new Bullseye.Control.Host.Health.StreamFactsTracker(Logs.Time), Open, Logs.Time, Logs.Loggers), Logs.Time, Logs.Loggers);
        }

        public void Started(DateTimeOffset at) => Media.Status.StartedUnixMs = at.ToUnixTimeMilliseconds();

        public void Offer(string id, DateTimeOffset start, DateTimeOffset end, Wire.OutageReason reason, string from = "", string to = "") =>
            Media.Status.Outages.Add(new Wire.Outage
            {
                Id = id,
                StartUnixMs = start.ToUnixTimeMilliseconds(),
                EndUnixMs = end.ToUnixTimeMilliseconds(),
                Reason = reason,
                FromVersion = from,
                ToVersion = to,
            });

        public string Clock(DateTimeOffset at) => NoticeTexts.Clock(at, Logs.Time.LocalTimeZone, ClockFormat.H24);

        public IReadOnlyList<BoxEvent> Outages() =>
            Logs.Events.List(new EventQuery(null, null, EventSources.System, SystemEventKinds.BullseyeOffline, null, null, 100));

        public void Advance(TimeSpan by) => Logs.Time.Advance(by);

        public async Task PassAsync()
        {
            await Link.SyncOnceAsync(CancellationToken.None);
            Watch.Pass();
            await Recorder.Acknowledging;
        }

        /// <summary>A pass whose acknowledgement finds the media core away.</summary>
        public async Task PassFailingAcknowledgementAsync()
        {
            await Link.SyncOnceAsync(CancellationToken.None);
            Media.Down = true;
            Watch.Pass();
            await Recorder.Acknowledging;
            Media.Down = false;
        }

        public void Dispose()
        {
            Link.Dispose();
            _control.Dispose();
            _meter.Dispose();
            Logs.Dispose();
        }
    }
}
