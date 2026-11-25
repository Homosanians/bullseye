using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A camera clock that runs at the wrong rate: Bullseye corrects it itself, so it is one information entry per camera and
/// stream in the log, written when the correction is first seen, never an open problem with a duration.
/// </summary>
public sealed class ClockRateEntriesTests
{
    private const string Kind = "camera_clock_rate_corrected";

    private static Wire.StreamStatus Corrected(string camera, Wire.StreamRole role, double rate) =>
        new() { CameraId = camera, Role = role, State = Wire.StreamStatusState.Receiving, ClockCorrection = Wire.StreamClockCorrection.RateCorrected, ClockMediaSecondsPerSecond = rate };

    private static Wire.StreamStatus Arrival(string camera, Wire.StreamRole role) =>
        new() { CameraId = camera, Role = role, State = Wire.StreamStatusState.Receiving, ClockCorrection = Wire.StreamClockCorrection.ArrivalStamped };

    private static string? Name(string camera) => camera switch { "gate" => "Gate", "yard" => "Yard", _ => null };

    private static ClockRateEntries Entries(LogsHarness logs, OpenEvents events, Func<IReadOnlyList<Wire.StreamStatus>> streams) =>
        new(streams, Name, logs.Events, events, logs.Time);

    private static HealthAlertEvents Watch(LogsHarness logs, OpenEvents events, Func<IReadOnlyList<HealthAlertModel>> alerts, ClockRateEntries entries) =>
        new(alerts, () => true, events, (_, _) => true, logs.Time, logs.Loggers, entries);

    private static void Settle(LogsHarness logs, HealthAlertEvents watch)
    {
        watch.Pass();
        logs.Time.Advance(HealthAlertEvents.SettleTime);
        watch.Pass();
    }

    private static List<BoxEvent> Written(LogsHarness logs) =>
        [.. logs.Events.List(new EventQuery(null, null, EventSources.System, Kind, null, null, 100))];

    private static HealthAlertModel Alert(LogsHarness logs, string camera) =>
        new(AlertKinds.CameraClockRateCorrected, "info", $"{camera}/main: the camera's clock runs at 0.50x real time.", camera, logs.Time.GetUtcNow());

    [Fact]
    public void No_span_is_opened_for_a_corrected_clock()
    {
        using var logs = new LogsHarness();
        var events = new OpenEvents(logs.Events, new EventBus(logs.Loggers, logs.Meter), logs.Time, logs.Loggers);
        IReadOnlyList<Wire.StreamStatus> streams = [Corrected("gate", Wire.StreamRole.Main, 0.5)];
        HealthAlertEvents watch = Watch(logs, events, () => [Alert(logs, "gate")], Entries(logs, events, () => streams));

        Settle(logs, watch);
        logs.Time.Advance(TimeSpan.FromMinutes(53));
        watch.Pass();

        Assert.DoesNotContain(events.Open(), e => e.Kind == Kind);
        BoxEvent entry = Assert.Single(Written(logs));
        Assert.Equal(entry.StartUtc, entry.EndUtc);
        Assert.Equal(("gate", EventSeverity.Info), (entry.CameraId, entry.Severity));
        Assert.Contains("Gate", entry.Message, StringComparison.Ordinal);
        Assert.Contains("0.50", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("·", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void One_entry_per_camera_and_stream_through_passes_reconnects_and_restarts()
    {
        using var logs = new LogsHarness();
        var events = new OpenEvents(logs.Events, new EventBus(logs.Loggers, logs.Meter), logs.Time, logs.Loggers);
        IReadOnlyList<Wire.StreamStatus> streams =
            [Corrected("gate", Wire.StreamRole.Main, 0.5), Corrected("gate", Wire.StreamRole.Sub, 0.5), Arrival("yard", Wire.StreamRole.Main)];
        HealthAlertEvents watch = Watch(logs, events, () => [], Entries(logs, events, () => streams));
        Settle(logs, watch);
        watch.Pass();
        Assert.Equal(3, Written(logs).Count);
        Assert.Equal(
            ["gate main", "gate sub", "yard main"],
            Written(logs).Select(e => $"{e.CameraId} {e.Data["role"]}").Order(StringComparer.Ordinal));

        // A reconnect: the correction is gone until the rate is measured again, and comes back a hair off.
        IReadOnlyList<Wire.StreamStatus> measured = streams;
        streams = [];
        watch.Pass();
        streams = [Corrected("gate", Wire.StreamRole.Main, 0.503), measured[1], measured[2]];
        watch.Pass();
        Assert.Equal(3, Written(logs).Count);

        // A restart of the control host: a new watch over the same log writes nothing again.
        var after = new OpenEvents(logs.Events, new EventBus(logs.Loggers, logs.Meter), logs.Time, logs.Loggers);
        HealthAlertEvents again = Watch(logs, after, () => [], Entries(logs, after, () => streams));
        Settle(logs, again);
        again.Pass();
        Assert.Equal(3, Written(logs).Count);
    }

    [Fact]
    public void A_material_change_of_the_rate_writes_one_more_entry()
    {
        using var logs = new LogsHarness();
        var events = new OpenEvents(logs.Events, new EventBus(logs.Loggers, logs.Meter), logs.Time, logs.Loggers);
        IReadOnlyList<Wire.StreamStatus> streams = [Corrected("gate", Wire.StreamRole.Main, 1.01)];
        HealthAlertEvents watch = Watch(logs, events, () => [], Entries(logs, events, () => streams));
        Settle(logs, watch);
        Assert.Single(Written(logs));

        // Slow drift: each step is small, but measured against what was written the last one is material.
        streams = [Corrected("gate", Wire.StreamRole.Main, 1.02)];
        watch.Pass();
        Assert.Single(Written(logs));
        logs.Time.Advance(TimeSpan.FromMinutes(1));
        streams = [Corrected("gate", Wire.StreamRole.Main, 1.05)];
        watch.Pass();
        watch.Pass();
        Assert.Equal(2, Written(logs).Count);
        Assert.Equal("1.05", Written(logs)[0].Data["rate"]);

        // The rate keeps changing and the frames are stamped by their arrival: one more.
        logs.Time.Advance(TimeSpan.FromMinutes(1));
        streams = [Arrival("gate", Wire.StreamRole.Main)];
        watch.Pass();
        watch.Pass();
        Assert.Equal(3, Written(logs).Count);
        Assert.Equal("arrival_stamped", Written(logs)[0].Data["correction"]);
    }

    [Fact]
    public void An_open_event_from_before_the_upgrade_ends_where_it_began()
    {
        using var logs = new LogsHarness();
        var events = new OpenEvents(logs.Events, new EventBus(logs.Loggers, logs.Meter), logs.Time, logs.Loggers);
        DateTimeOffset began = logs.Time.GetUtcNow();
        events.Ensure(EventSources.System, Kind, "gate", AlertKinds.CameraClockRateCorrected, EventSeverity.Info, "gate/main: the camera's clock runs at 0.50x real time.",
            data: new Dictionary<string, string> { ["from_alert"] = AlertKinds.CameraClockRateCorrected });
        logs.Time.Advance(TimeSpan.FromMinutes(53));

        // The alert still holds, and the source is not even known again yet: the old span ends all the same.
        var watch = new HealthAlertEvents(() => [Alert(logs, "gate")], () => true, events, (_, _) => false, logs.Time, logs.Loggers);
        Settle(logs, watch);

        Assert.DoesNotContain(events.Open(), e => e.Kind == Kind);
        BoxEvent ended = Assert.Single(Written(logs));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(began.ToUnixTimeMilliseconds()), ended.StartUtc);
        Assert.Equal(ended.StartUtc, ended.EndUtc);
    }
}
