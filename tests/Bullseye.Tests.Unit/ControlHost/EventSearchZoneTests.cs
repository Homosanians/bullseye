using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The one filter beyond the lanes on Search and the event list: "In zone" through the events' objects, and what is left out.</summary>
public sealed class EventSearchZoneTests
{
    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();
    private static readonly ZonePoint[] Square = [new(0.2, 0.5), new(0.8, 0.5), new(0.8, 1), new(0.2, 1)];

    private static string Seen(ControlHostFixture host, string camera, int second, string label, params string[] zones)
    {
        DateTimeOffset start = host.Time.GetUtcNow().AddMinutes(-10).AddSeconds(second);
        var e = new BoxEvent(EventIds.New(start, Random), AnalysisSources.ServerAnalytics, label, camera, EventSeverity.Info, start, start.AddSeconds(5), $"Detector: {label}", new Dictionary<string, string>());
        host.Events.Insert(e);
        LogsHarness.PutObject(host.Services.GetRequiredService<LogDatabase>(), host.Services.GetRequiredService<ObjectStore>(), new ObjectRow(GlobalIds.New(start, Random), camera, AnalysisSources.ServerAnalytics, label, null, start, start.AddSeconds(5), "event", 0.9, "t", e.Id, null, start, ZonesEntered: zones));
        return e.Id;
    }

    private static async Task<string[]> IdsAsync(ControlHostFixture host, string route, string query)
    {
        using HttpResponseMessage response = await host.Client.GetAsync($"api/v1/{route}?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return route == "search/events"
            ? [.. root.GetProperty("items").EnumerateArray().Select(hit => hit.GetProperty("event").GetProperty("id").GetString()!)]
            : [.. root.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];
    }

    [Fact]
    public async Task Search_filters_in_zone_and_not_in_zone()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("gate", [new Zone("z-gate-street", "Street", ZoneKind.Zone, Square, ["person"], null, null, "zone-1")]));
        Assert.True(host.Services.GetRequiredService<ZoneStore>().Replace("yard", [new Zone("z-yard-street", "Street", ZoneKind.Zone, Square, ["person"], null, null, "zone-1")]));
        await host.SignInAsync();
        string gateStreet = Seen(host, "gate", 1, "person", "z-gate-street");
        string yardStreet = Seen(host, "yard", 2, "vehicle", "z-yard-street");
        string gateNowhere = Seen(host, "gate", 3, "person");

        foreach (string route in new[] { "search/events", "events" })
        {
            Assert.Equal([yardStreet, gateStreet], await IdsAsync(host, route, "zone=name:Street"));
            Assert.Equal([gateNowhere], await IdsAsync(host, route, "notZone=name:street"));
            Assert.Equal([gateStreet], await IdsAsync(host, route, "zone=name:Street&notCamera=yard"));
            Assert.Equal([yardStreet], await IdsAsync(host, route, "notLabel=person"));
        }
    }
}
