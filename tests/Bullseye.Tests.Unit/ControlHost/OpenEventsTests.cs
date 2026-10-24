using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class OpenEventsTests
{
    private const string Source = EventSources.System;
    private const string Offline = SystemEventKinds.CameraOffline;

    [Fact]
    public void Ensure_starts_an_event_once_writes_it_and_announces_it()
    {
        using var harness = new LogsHarness();
        List<EventChange> heard = Listen(harness);

        BoxEvent first = harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "Gate stopped sending video.");
        BoxEvent again = harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "Gate stopped sending video.");

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Id, Assert.Single(harness.Events.OpenEvents()).Id);
        Assert.Equal("camera", first.Data["key"]);
        Assert.Equal(harness.Time.GetUtcNow(), first.StartUtc);
        Eventually(() => heard.Count == 1);
        Assert.Equal(EventPhase.Started, heard[0].Phase);
    }

    [Fact]
    public void Ensure_dates_the_event_from_the_start_it_is_given()
    {
        using var harness = new LogsHarness();
        DateTimeOffset seen = harness.Time.GetUtcNow().AddMinutes(-3);

        BoxEvent started = harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "m", startUtc: seen);

        Assert.Equal(seen, started.StartUtc);
        Assert.Equal(seen.ToUnixTimeMilliseconds().ToString("x12", System.Globalization.CultureInfo.InvariantCulture), started.Id[..12]);
    }

    [Fact]
    public void Ensure_on_an_open_event_updates_its_message_and_severity_and_keeps_its_start()
    {
        using var harness = new LogsHarness();
        List<EventChange> heard = Listen(harness);
        BoxEvent first = harness.Open.Ensure(Source, SystemEventKinds.StorageProblem, null, "disk-too-slow", EventSeverity.Warning, "The disk is slow.");
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        BoxEvent changed = harness.Open.Ensure(Source, SystemEventKinds.StorageProblem, null, "disk-too-slow", EventSeverity.Error, "The disk cannot keep up.");

        Assert.Equal((first.Id, first.StartUtc), (changed.Id, changed.StartUtc));
        BoxEvent stored = Assert.Single(harness.Events.OpenEvents());
        Assert.Equal((EventSeverity.Error, "The disk cannot keep up."), (stored.Severity, stored.Message));
        Eventually(() => heard.Count == 2);
        Assert.Equal([EventPhase.Started, EventPhase.Updated], heard.Select(change => change.Phase));
    }

    [Fact]
    public void Events_of_other_keys_cameras_or_kinds_are_different_events()
    {
        using var harness = new LogsHarness();

        harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "a");
        harness.Open.Ensure(Source, Offline, "yard", "camera", EventSeverity.Warning, "b");
        harness.Open.Ensure(Source, SystemEventKinds.StorageProblem, null, "a", EventSeverity.Warning, "c");
        harness.Open.Ensure(Source, SystemEventKinds.StorageProblem, null, "b", EventSeverity.Warning, "d");

        Assert.Equal(4, harness.Open.Open().Count);
    }

    [Fact]
    public void Close_ends_the_event_writes_its_end_and_announces_it_and_a_second_close_does_nothing()
    {
        using var harness = new LogsHarness();
        List<EventChange> heard = Listen(harness);
        harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "m");
        harness.Time.Advance(TimeSpan.FromMinutes(2));

        BoxEvent? ended = harness.Open.Close(Source, Offline, "gate", "camera");
        BoxEvent? again = harness.Open.Close(Source, Offline, "gate", "camera");

        Assert.Equal(harness.Time.GetUtcNow(), ended!.EndUtc);
        Assert.Null(again);
        Assert.Empty(harness.Open.Open());
        Assert.Empty(harness.Events.OpenEvents());
        Eventually(() => heard.Count == 2);
        Assert.Equal([EventPhase.Started, EventPhase.Ended], heard.Select(change => change.Phase));
    }

    [Fact]
    public void An_event_left_open_by_the_last_run_is_loaded_and_can_be_ended()
    {
        using var harness = new LogsHarness();
        harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "m");

        var afterRestart = new OpenEvents(harness.Events, harness.Bus, harness.Time, harness.Loggers);

        Assert.Equal("gate", Assert.Single(afterRestart.Open()).CameraId);
        Assert.NotNull(afterRestart.Close(Source, Offline, "gate", "camera"));
        Assert.Empty(harness.Events.OpenEvents());
    }

    private static List<EventChange> Listen(LogsHarness harness)
    {
        List<EventChange> heard = [];
        harness.Bus.Subscribe("test", (change, _) =>
        {
            lock (heard)
            {
                heard.Add(change);
            }

            return ValueTask.CompletedTask;
        });
        return heard;
    }

    private static void Eventually(Func<bool> condition)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < limit, "The condition did not come true in time.");
            Thread.Sleep(5);
        }
    }
}
