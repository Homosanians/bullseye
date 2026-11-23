using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>A camera's health strip: its spans, availability, drops and minutes lost over the last day, week or month.</summary>
public sealed class CameraHealthApiTests
{
    private static async Task<JsonElement> GetAsync(HttpClient client, string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        Assert.Equal(expected, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A camera added <paramref name="ago"/> before now: the host's clock is never moved by days, which would run every timer it holds.</summary>
    private static void AddedLongAgo(ControlHostFixture host, string id, TimeSpan ago) => host.Services.GetRequiredService<CameraStore>().Add(
        new CameraRecord(id, id, "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow() - ago),
        new CameraSecret("viewer", "p-5d2e-made-up-camera-password", new Uri($"rtsp://192.0.2.10/{id}"), null));

    private static Wire.StreamCoverage Covered(Wire.StreamRole role, params (long From, long To)[] ranges)
    {
        var coverage = new Wire.StreamCoverage { Role = role };
        foreach ((long from, long to) in ranges)
        {
            coverage.Ranges.Add(new Wire.TimeRange { StartUnixMs = from, EndUnixMs = to });
        }

        return coverage;
    }

    [Fact]
    public async Task ApiNeedsViewEvents()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");

        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, host.Client);
        await GetAsync(host.Client, "api/v1/devices/gate/health");
        await GetAsync(host.Client, "api/v1/devices/yard/health", HttpStatusCode.Forbidden);

        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.77"));
        await ScopedUser.Custom("cora", Permissions.Playback, "gate").SignInAsync(host, other);
        await GetAsync(other, "api/v1/devices/gate/health", HttpStatusCode.Forbidden);

        HttpClient admin = host.NewBrowser(IPAddress.Parse("192.0.2.78"));
        await ScopedUser.Admin("amy").SignInAsync(host, admin);
        await GetAsync(admin, "api/v1/devices/nothing/health", HttpStatusCode.NotFound);
        await GetAsync(admin, "api/v1/devices/gate/health?range=2d", HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task SpansAvailabilityDropsAndMinutesLost()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        DateTimeOffset now = host.Time.GetUtcNow();
        DateTimeOffset created = now.AddHours(-2);
        AddedLongAgo(host, "gate", TimeSpan.FromHours(2));
        long c = created.ToUnixTimeMilliseconds();
        long hour = 3_600_000;
        Wire.CoverageRequest? asked = null;

        // Both qualities for the first hour, sub only for 30 minutes, then nothing for 30 minutes; the fragment being written is 10 s behind.
        host.Media.Coverage = request =>
        {
            asked = request;
            return new Wire.CoverageReply
            {
                Streams =
                {
                    Covered(Wire.StreamRole.Main, (c, c + hour)),
                    Covered(Wire.StreamRole.Sub, (c, c + hour + hour / 2), (c + 2 * hour - hour / 4, now.ToUnixTimeMilliseconds() - 10_000)),
                },
            };
        };
        host.Services.GetRequiredService<OpenEvents>().Ensure(EventSources.System, SystemEventKinds.CameraStreamFlapping, "gate", "main", EventSeverity.Warning, "The main stream of gate keeps dropping.",
            startUtc: created.AddMinutes(10), data: new Dictionary<string, string> { [HealthData.Count] = "3" });
        host.Services.GetRequiredService<OpenEvents>().Close(EventSources.System, SystemEventKinds.CameraStreamFlapping, "gate", "main", created.AddMinutes(20));

        JsonElement health = await GetAsync(host.Client, "api/v1/devices/gate/health?range=24h");

        // Asked from the camera's creation, not a day back: the camera did not exist before.
        Assert.Equal(c, asked!.FromUnixMs);
        Assert.Equal(now.ToUnixTimeMilliseconds(), asked.ToUnixMs);
        string[] states = [.. health.GetProperty("spans").EnumerateArray().Select(span => span.GetProperty("state").GetString()!)];
        Assert.Equal(["recording", "flapping", "recording", "low_quality", "gap", "low_quality"], states);
        Assert.Equal(created, health.GetProperty("from").GetDateTimeOffset());
        Assert.Equal(now, health.GetProperty("spans").EnumerateArray().Last().GetProperty("to").GetDateTimeOffset());
        Assert.Equal(3, health.GetProperty("drops").GetInt32());
        Assert.Equal(15, health.GetProperty("minutesLost").GetInt32());
        Assert.Equal(87.5, health.GetProperty("availabilityPercent").GetDouble(), 3);
        Assert.Equal("always", health.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task SevenDaysAsksAWeek()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        AddedLongAgo(host, "gate", TimeSpan.FromDays(30));
        Wire.CoverageRequest? asked = null;
        host.Media.Coverage = request =>
        {
            asked = request;
            return new Wire.CoverageReply();
        };

        await GetAsync(host.Client, "api/v1/devices/gate/health?range=7d");

        Assert.Equal(host.Time.GetUtcNow().AddDays(-7).ToUnixTimeMilliseconds(), asked!.FromUnixMs);
    }

    [Fact]
    public async Task FootageRetentionRemovedIsNotLost()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        AddedLongAgo(host, "gate", TimeSpan.FromDays(40));
        DateTimeOffset now = host.Time.GetUtcNow();
        long kept = now.AddDays(-10).ToUnixTimeMilliseconds();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Streams = RecordedStreams.Main });
        host.Media.Extent = _ => new Wire.ExtentReply
        {
            Streams = { new Wire.StreamExtent { Role = Wire.StreamRole.Main, Range = new Wire.TimeRange { StartUnixMs = kept, EndUnixMs = now.ToUnixTimeMilliseconds() } } },
        };
        host.Media.Coverage = _ => new Wire.CoverageReply { Streams = { Covered(Wire.StreamRole.Main, (kept, now.ToUnixTimeMilliseconds())) } };

        JsonElement health = await GetAsync(host.Client, "api/v1/devices/gate/health?range=30d");

        Assert.Equal(kept, health.GetProperty("from").GetDateTimeOffset().ToUnixTimeMilliseconds());
        Assert.Equal(100, health.GetProperty("availabilityPercent").GetDouble());
        Assert.Equal(0, health.GetProperty("minutesLost").GetInt32());
    }

    [Fact]
    public async Task AnOldOpenProblemIsFoundBehindManyNewerEvents()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        AddedLongAgo(host, "gate", TimeSpan.FromDays(200));
        DateTimeOffset now = host.Time.GetUtcNow();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.EventsOnly });

        // Offline for 100 days, and since then more short events than one read of the log holds.
        host.Services.GetRequiredService<OpenEvents>().Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.",
            startUtc: now.AddDays(-100));
        EventStore store = host.Services.GetRequiredService<EventStore>();
        using var random = System.Security.Cryptography.RandomNumberGenerator.Create();
        for (int i = 0; i < 5001; i++)
        {
            DateTimeOffset start = now.AddDays(-60).AddMinutes(i);
            store.Insert(new BoxEvent(EventIds.New(start, random), EventSources.System, SystemEventKinds.RecorderUnreachable, "gate",
                EventSeverity.Info, start, start.AddSeconds(1), "A message.", new Dictionary<string, string> { ["key"] = "k" + i }));
        }

        JsonElement health = await GetAsync(host.Client, "api/v1/devices/gate/health");

        JsonElement only = Assert.Single(health.GetProperty("spans").EnumerateArray());
        Assert.Equal("down", only.GetProperty("state").GetString());
    }

    [Fact]
    public async Task NeverRecordingAsksNoCoverageAndHasNoAvailability()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        AddedLongAgo(host, "gate", TimeSpan.FromHours(1));
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.Never });
        host.Media.Coverage = _ => throw new InvalidOperationException("the media core must not be asked");

        JsonElement health = await GetAsync(host.Client, "api/v1/devices/gate/health");

        Assert.Equal(JsonValueKind.Null, health.GetProperty("availabilityPercent").ValueKind);
        Assert.Equal("never", health.GetProperty("mode").GetString());
        Assert.Empty(health.GetProperty("spans").EnumerateArray());
    }

    [Fact]
    public async Task AProblemOpenSinceBeforeTheRangeIsShown()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        AddedLongAgo(host, "gate", TimeSpan.FromDays(10));
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Mode = RecordingMode.EventsOnly });

        // Open for five days: it started long before the last 24 hours.
        host.Services.GetRequiredService<OpenEvents>().Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "camera", EventSeverity.Error, "Gate stopped sending video.",
            startUtc: host.Time.GetUtcNow().AddDays(-5));

        JsonElement health = await GetAsync(host.Client, "api/v1/devices/gate/health");

        JsonElement only = Assert.Single(health.GetProperty("spans").EnumerateArray());
        Assert.Equal("down", only.GetProperty("state").GetString());
        Assert.Equal(0, health.GetProperty("availabilityPercent").GetDouble());
        Assert.Equal(1, health.GetProperty("drops").GetInt32());
    }
}
