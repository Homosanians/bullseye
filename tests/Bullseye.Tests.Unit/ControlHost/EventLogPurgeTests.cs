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
            [SettingPaths.CountedEvents] = new object[] { new { source = CameraEventSources.ProfileM, kind = "person" } },
        };
        using (HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values }))
        {
            saved.EnsureSuccessStatusCode();
        }

        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 60);
        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 200);
        Insert(host, "gate", CameraEventSources.ProfileT, "motion", endedDaysAgo: 60);

        host.Services.GetRequiredService<EventLogPurge>().PurgeNow();

        // The counted one within the event days stays past the 30 log days; the one past them and the uncounted one go.
        Assert.Equal([60], EndedDaysAgo(host));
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
            [SettingPaths.CountedEvents] = Array.Empty<object>(),
        };
        using (HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values }))
        {
            saved.EnsureSuccessStatusCode();
        }

        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 60);
        Insert(host, "gate", CameraEventSources.ProfileM, "person", endedDaysAgo: 10);

        host.Services.GetRequiredService<EventLogPurge>().PurgeNow();

        Assert.Equal([10], EndedDaysAgo(host));
    }
}
