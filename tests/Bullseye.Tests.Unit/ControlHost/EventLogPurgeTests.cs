using System.Net.Http.Json;
using System.Security.Cryptography;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class EventLogPurgeTests
{
    private static void Insert(ControlHostFixture host, string camera, string source, string kind, int endedDaysAgo)
    {
        DateTimeOffset end = host.Time.GetUtcNow() - TimeSpan.FromDays(endedDaysAgo);
        DateTimeOffset start = end - TimeSpan.FromMinutes(1);
        host.Events.Insert(new BoxEvent(EventIds.New(start, RandomNumberGenerator.Create()), source, kind, camera, EventSeverity.Info, start, end, "A message.", new Dictionary<string, string>()));
    }

    private static int[] EndedDaysAgo(ControlHostFixture host) =>
        [.. host.Events.List(new EventQuery(null, null, null, null, "gate", null, 100)).Select(e => (int)Math.Round((host.Time.GetUtcNow() - e.EndUtc!.Value).TotalDays))];

    [Fact]
    public async Task A_counted_event_outlives_the_event_log_days_while_the_event_days_protect_its_footage()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        var values = new Dictionary<string, object>
        {
            [SettingPaths.LogsEventDays] = 30,
            [SettingPaths.RetentionEventMode] = "days",
            [SettingPaths.RetentionEventHqDays] = 120,
            [SettingPaths.RetentionEventLqDays] = 120,
        };
        using (HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values }))
        {
            saved.EnsureSuccessStatusCode();
        }

        // What the retired events.counted held: these events are from before the camera alarms conversion, and keep as it counted them.
        CountedBox.Set(host.Services, [new CountedEvent(EventSource.OnvifProfileM, "person")]);

        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 60);
        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 200);
        Insert(host, "gate", CameraEventSources.ProfileT, "motion", endedDaysAgo: 60);

        host.Services.GetRequiredService<EventLogPurge>().PurgeNow();

        // The counted one within the event days stays past the 30 log days; the one past them and the uncounted one go.
        Assert.Equal([60], EndedDaysAgo(host));
    }

    [Fact]
    public async Task On_the_built_in_defaults_with_no_age_limit_a_counted_events_row_follows_the_event_log_days()
    {
        // The defaults keep event footage by its share under Automatic, with no age limit. The rows still follow
        // logs.event_days, as they did while the default mode was off: a share with no age has no bound of its own.
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        var values = new Dictionary<string, object> { [SettingPaths.LogsEventDays] = 30 };
        using (HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values }))
        {
            saved.EnsureSuccessStatusCode();
        }

        CountedBox.Set(host.Services, [new CountedEvent(EventSource.OnvifProfileM, "person")]);
        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 20);
        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 60);

        host.Services.GetRequiredService<EventLogPurge>().PurgeNow();

        Assert.Equal([20], EndedDaysAgo(host));
    }

    [Fact]
    public void In_events_only_with_no_age_limit_a_kept_events_row_lives_as_long_as_the_oldest_footage_of_its_camera()
    {
        DateTimeOffset now = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
        EffectiveSettings unbounded = BuiltInDefaults.Settings with
        {
            Mode = RecordingMode.EventsOnly,
            RetentionStrategy = RetentionStrategy.Space,
            RetentionMaxDays = null,
            PostRoll = TimeSpan.FromSeconds(10),
        };
        DateTimeOffset oldest = now - TimeSpan.FromDays(400);

        // The oldest footage bounds the rows; not known, every row stays; a camera that is not in Events only keeps its own rule: a
        // share with no age limit protects nothing past the event log days.
        Assert.Equal(oldest - TimeSpan.FromSeconds(10) - EventFootage.WindowSlack, EventLogPurge.KeptSince(unbounded, now, oldest));
        Assert.Equal(DateTimeOffset.MinValue, EventLogPurge.KeptSince(unbounded, now, null));
        Assert.Equal(
            now - TimeSpan.FromSeconds(10) - EventFootage.WindowSlack,
            EventLogPurge.KeptSince(unbounded with { Mode = RecordingMode.Always, RetentionEventMode = RetentionEventMode.Share }, now, oldest));
        Assert.Equal(
            now - TimeSpan.FromDays(30) - TimeSpan.FromSeconds(10) - EventFootage.WindowSlack,
            EventLogPurge.KeptSince(unbounded with { RetentionStrategy = RetentionStrategy.Days, RetentionTotalDays = 30 }, now, oldest));
    }

    [Fact]
    public void The_oldest_footage_of_a_camera_is_read_from_the_media_cores_last_status()
    {
        var status = new Bullseye.Contracts.Media.StatusReply { Storage = new Bullseye.Contracts.Media.StorageStatus() };
        status.Storage.Estimates.Add(new Bullseye.Contracts.Media.StreamEstimate { CameraId = "gate", OldestUnixMs = 2_000 });
        status.Storage.Estimates.Add(new Bullseye.Contracts.Media.StreamEstimate { CameraId = "gate", OldestUnixMs = 1_000 });
        status.Storage.Estimates.Add(new Bullseye.Contracts.Media.StreamEstimate { CameraId = "yard" });

        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1_000), EventLogPurge.OldestIn(status, "gate"));
        Assert.Null(EventLogPurge.OldestIn(status, "yard"));
        Assert.Null(EventLogPurge.OldestIn(null, "gate"));
    }

    [Fact]
    public async Task Without_counted_events_the_event_log_days_decide_alone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        var values = new Dictionary<string, object>
        {
            [SettingPaths.LogsEventDays] = 30,
            [SettingPaths.RetentionEventMode] = "days",
            [SettingPaths.RetentionEventHqDays] = 120,
            [SettingPaths.RetentionEventLqDays] = 120,
        };
        using (HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values }))
        {
            saved.EnsureSuccessStatusCode();
        }

        CountedBox.Set(host.Services, []);

        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 60);
        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 10);

        host.Services.GetRequiredService<EventLogPurge>().PurgeNow();

        Assert.Equal([10], EndedDaysAgo(host));
    }

    [Fact]
    public async Task After_the_camera_alarms_conversion_an_event_a_keep_footage_rule_kept_outlives_the_log_days_and_one_it_did_not_goes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        MediaLinkTests.AddCamera(host, "gate");
        var values = new Dictionary<string, object>
        {
            [SettingPaths.LogsEventDays] = 30,
            [SettingPaths.RetentionEventMode] = "days",
            [SettingPaths.RetentionEventHqDays] = 120,
            [SettingPaths.RetentionEventLqDays] = 120,
        };
        using (HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values }))
        {
            saved.EnsureSuccessStatusCode();
        }

        // Converted at the start: "Camera alarms" keeps the footage of tamper and the camera's analytics, not of motion.
        Assert.NotNull(host.Services.GetRequiredService<Bullseye.Control.Host.Alerts.CameraAlarmsState>().ConvertedAt);
        host.Time.Advance(TimeSpan.FromMinutes(1));
        var rules = host.Services.GetRequiredService<Bullseye.Control.Host.Alerts.EventRules>();
        foreach (string kind in new[] { "tamper", "motion" })
        {
            DateTimeOffset start = host.Time.GetUtcNow();
            var e = new BoxEvent(EventIds.New(start, RandomNumberGenerator.Create()), CameraEventSources.ProfileT, kind, "gate", EventSeverity.Info, start,
                start + TimeSpan.FromMinutes(1), "A message.", new Dictionary<string, string>());
            host.Events.Insert(e);
            rules.Note(e);
        }

        // The purge reads the wall clock. Advance would fire every timer of the running host for 60 days (millions of 200 ms autotrack
        // ticks) and never finish, so the wall clock jumps instead.
        host.Time.StepWallClock(TimeSpan.FromDays(60));
        host.Services.GetRequiredService<EventLogPurge>().PurgeNow();

        Assert.Equal(["tamper"], host.Events.List(new EventQuery(null, null, null, null, "gate", null, 100)).Select(e => e.Kind));
    }
}
