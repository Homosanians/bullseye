using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Events;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class OpenEventsTests
{
    private const string Source = EventSources.System;
    private const string Offline = SystemEventKinds.CameraOffline;

    [Fact]
    public async Task Ensure_starts_an_event_once_writes_it_and_announces_it()
    {
        using var harness = new LogsHarness();
        Heard heard = Listen(harness);

        BoxEvent first = harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "Gate stopped sending video.");
        BoxEvent again = harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "Gate stopped sending video.");

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(first.Id, Assert.Single(harness.Events.OpenEvents()).Id);
        Assert.Equal("camera", first.Data["key"]);
        Assert.Equal(harness.Time.GetUtcNow(), first.StartUtc);
        await heard.ReachAsync(1);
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
    public void Ensure_keeps_the_data_it_is_given_beside_the_key_and_the_key_cannot_be_replaced()
    {
        using var harness = new LogsHarness();

        BoxEvent started = harness.Open.Ensure(
            "onvif_profile_m",
            "person",
            "gate",
            "k1",
            EventSeverity.Info,
            "Gate: person",
            data: new Dictionary<string, string> { ["objectClass"] = "person", ["confidence"] = "0.9", ["key"] = "not this" });

        Assert.Equal(["0.9", "k1", "person"], started.Data.Values.Order(StringComparer.Ordinal));
        Assert.Equal("k1", Assert.Single(harness.Events.OpenEvents()).Data["key"]);
        Assert.Equal("person", harness.Events.OpenEvents()[0].Data["objectClass"]);
    }

    [Fact]
    public void Close_ends_the_event_at_the_time_it_is_given_but_never_before_its_start_or_after_now()
    {
        using var harness = new LogsHarness();
        DateTimeOffset start = harness.Time.GetUtcNow();
        harness.Open.Ensure(Source, Offline, "gate", "a", EventSeverity.Info, "m", start);
        harness.Open.Ensure(Source, Offline, "gate", "b", EventSeverity.Info, "m", start);
        harness.Open.Ensure(Source, Offline, "gate", "c", EventSeverity.Info, "m", start);
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        BoxEvent inside = harness.Open.Close(Source, Offline, "gate", "a", start + TimeSpan.FromSeconds(20))!;
        BoxEvent before = harness.Open.Close(Source, Offline, "gate", "b", start - TimeSpan.FromSeconds(20))!;
        BoxEvent after = harness.Open.Close(Source, Offline, "gate", "c", start + TimeSpan.FromHours(1))!;

        Assert.Equal(start + TimeSpan.FromSeconds(20), inside.EndUtc);
        Assert.Equal(start, before.EndUtc);
        Assert.Equal(start + TimeSpan.FromMinutes(1), after.EndUtc);
    }

    [Fact]
    public async Task Ensure_on_an_open_event_updates_its_message_and_severity_and_keeps_its_start()
    {
        using var harness = new LogsHarness();
        Heard heard = Listen(harness);
        BoxEvent first = harness.Open.Ensure(Source, SystemEventKinds.StorageProblem, null, "disk-too-slow", EventSeverity.Warning, "The disk is slow.");
        harness.Time.Advance(TimeSpan.FromMinutes(1));

        BoxEvent changed = harness.Open.Ensure(Source, SystemEventKinds.StorageProblem, null, "disk-too-slow", EventSeverity.Error, "The disk cannot keep up.");

        Assert.Equal((first.Id, first.StartUtc), (changed.Id, changed.StartUtc));
        BoxEvent stored = Assert.Single(harness.Events.OpenEvents());
        Assert.Equal((EventSeverity.Error, "The disk cannot keep up."), (stored.Severity, stored.Message));
        await heard.ReachAsync(2);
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
    public async Task Close_ends_the_event_writes_its_end_and_announces_it_and_a_second_close_does_nothing()
    {
        using var harness = new LogsHarness();
        Heard heard = Listen(harness);
        harness.Open.Ensure(Source, Offline, "gate", "camera", EventSeverity.Warning, "m");
        harness.Time.Advance(TimeSpan.FromMinutes(2));

        BoxEvent? ended = harness.Open.Close(Source, Offline, "gate", "camera");
        BoxEvent? again = harness.Open.Close(Source, Offline, "gate", "camera");

        Assert.Equal(harness.Time.GetUtcNow(), ended!.EndUtc);
        Assert.Null(again);
        Assert.Empty(harness.Open.Open());
        Assert.Empty(harness.Events.OpenEvents());
        await heard.ReachAsync(2);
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

    private static Heard Listen(LogsHarness harness)
    {
        var heard = new Heard();
        harness.Bus.Subscribe("test", (change, _) =>
        {
            heard.Add(change);
            return ValueTask.CompletedTask;
        });
        return heard;
    }

    /// <summary>The changes a subscriber was handed, with a way to wait for a number of them without polling.</summary>
    private sealed class Heard : List<EventChange>
    {
        private readonly Lock _gate = new();
        private readonly List<(int Count, TaskCompletionSource Done)> _waiters = [];

        public new void Add(EventChange change)
        {
            lock (_gate)
            {
                base.Add(change);
                foreach ((int count, TaskCompletionSource done) in _waiters.Where(waiter => Count >= waiter.Count))
                {
                    done.TrySetResult();
                }
            }
        }

        public Task ReachAsync(int count)
        {
            lock (_gate)
            {
                if (Count >= count)
                {
                    return Task.CompletedTask;
                }

                var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((count, done));
                return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
    }
}
