using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using AiWire = Bullseye.Contracts.Ai;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SystemMetricsApiTests
{
    private static readonly HostSnapshot Host = new(
        new MemoryReading(UsedBytes: 1_000, CacheBytes: 500, TotalBytes: 4_000, SwapUsedBytes: 0, SwapTotalBytes: 1_000),
        Load1: null,
        IoWait: null,
        Disk: null,
        Network: null,
        new PressureReading(Cpu: null, Io: null, Memory: null),
        CpuMedia: null,
        CpuControl: null,
        CpuSystem: null);

    [Fact]
    public async Task The_hour_range_serves_fine_points()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        history.Add(now - 20_000, Values(10, 1));
        history.Add(now - 15_000, Values(11, 2));
        history.Add(now - 10_000, new Dictionary<string, double?>());
        history.Add(now - 5_000, Values(13, 4));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        Assert.Equal(now, metrics.GetProperty("nowUnixMs").GetInt64());
        JsonElement cpu = Series(metrics, SeriesKey.CpuOther);
        Assert.Equal(now - 20_000, cpu.GetProperty("startUnixMs").GetInt64());
        Assert.Equal(5_000, cpu.GetProperty("stepMs").GetInt32());
        Assert.Equal<double?>([10, 11, null, 13], Values(cpu));
        Assert.Equal<double?>([1, 2, null, 4], Values(Series(metrics, SeriesKey.Camera("gate", "received"))));
        Assert.DoesNotContain(metrics.GetProperty("series").EnumerateArray(), series => series.GetProperty("key").GetString()!.StartsWith("cam.gone.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Since_returns_only_newer_points()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        history.Add(now - 15_000, Values(11, 2));
        history.Add(now - 10_000, Values(12, 3));
        history.Add(now - 5_000, Values(13, 4));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>($"api/v1/system/metrics?range=1h&since={now - 10_000}");

        JsonElement cpu = Series(metrics, SeriesKey.CpuOther);
        Assert.Equal(now - 5_000, cpu.GetProperty("startUnixMs").GetInt64());
        Assert.Equal<double?>([13], Values(cpu));
    }

    [Fact]
    public async Task An_unknown_range_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage range = await host.Client.GetAsync("api/v1/system/metrics?range=2h");
        using HttpResponseMessage since = await host.Client.GetAsync("api/v1/system/metrics?range=1h&since=soon");

        Assert.Equal(HttpStatusCode.BadRequest, range.StatusCode);
        Assert.Equal("application/problem+json", range.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.BadRequest, since.StatusCode);
    }

    [Fact]
    public async Task Only_admins_may_read_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        await host.SignInAsync();
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.63"));
        await ScopedUser.ViewOnly("vi", "gate").SignInAsync(host, viewer);
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.64"));

        using HttpResponseMessage admin = await host.Client.GetAsync("api/v1/system/metrics?range=1h");
        using HttpResponseMessage refused = await viewer.GetAsync("api/v1/system/metrics?range=1h");
        using HttpResponseMessage anonymous = await nobody.GetAsync("api/v1/system/metrics?range=1h");

        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Gpu_placeholders_read_as_not_measured()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var ai = new AiWire.AiStatusReply { Device = "openvino-cpu", GpuBusy = -1, GpuMemoryBytes = -1 };
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, new Wire.StatusReply(), ai, "Test processor", 1_000_000_000, now));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        JsonElement hardware = metrics.GetProperty("hardware");
        Assert.Equal(JsonValueKind.Null, hardware.GetProperty("gpuBusy").ValueKind);
        Assert.Equal(JsonValueKind.Null, hardware.GetProperty("gpuMemoryBytes").ValueKind);
        Assert.Equal(JsonValueKind.Null, hardware.GetProperty("gpuName").ValueKind);
        Assert.Equal("openvino-cpu", hardware.GetProperty("detectionDevice").GetString());
        Assert.Equal("Test processor", hardware.GetProperty("processor").GetString());
        Assert.Equal(4_000, hardware.GetProperty("memoryBytes").GetInt64());
        Assert.Equal(1_000_000_000, hardware.GetProperty("linkBitsPerSecond").GetInt64());
        Assert.Equal<string?>(["h264", "h265", "av1"], hardware.GetProperty("codecs").EnumerateArray().Select(codec => codec.GetProperty("codec").GetString()));
        Assert.Equal<bool>([true, true, false], hardware.GetProperty("codecs").EnumerateArray().Select(codec => codec.GetProperty("records").GetBoolean()));
    }

    [Fact]
    public async Task Dropped_frames_make_recording_a_problem_with_their_cause()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        history.Add(now - 5_000, new Dictionary<string, double?>
        {
            [SeriesKey.Camera("gate", "received")] = 19,
            [SeriesKey.Camera("gate", "written")] = 19,
            [SeriesKey.Camera("gate", "dropped")] = 60,
        });
        history.Add(now, new Dictionary<string, double?>
        {
            [SeriesKey.Camera("gate", "received")] = 19,
            [SeriesKey.Camera("gate", "written")] = 19,
            [SeriesKey.Camera("gate", "dropped")] = 60,
        });
        var media = new Wire.StatusReply
        {
            Streams =
            {
                new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Main, FramesReceived = 1_000, FramesDroppedTooLarge = 10 },
                new Wire.StreamStatus { CameraId = "gate", Role = Wire.StreamRole.Sub, FramesReceived = 1_000, FramesDroppedSlowDisk = 40 },
            },
        };
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, media, null, null, null, now));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        JsonElement recording = metrics.GetProperty("recording");
        Assert.Equal("problem", recording.GetProperty("state").GetString());
        Assert.Equal("1 camera dropped frames: disk too slow", recording.GetProperty("sentence").GetString());
        Assert.Equal<string?>(["gate"], recording.GetProperty("cameraIds").EnumerateArray().Select(id => id.GetString()));
        JsonElement gate = Assert.Single(metrics.GetProperty("cameras").EnumerateArray());
        Assert.Equal("Gate", gate.GetProperty("name").GetString());
        Assert.Equal(5, gate.GetProperty("lostPercent").GetDouble(), 6);
        Assert.Equal("disk too slow", gate.GetProperty("lostCause").GetString());
        Assert.Equal<string?>(["main", "sub"], gate.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("role").GetString()));
        Assert.Equal("ok", metrics.GetProperty("detection").GetProperty("state").GetString());
    }

    private static void AddCamera(ControlHostFixture host, string id, string name) =>
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord(id, name, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));

    private static Dictionary<string, double?> Values(double cpu, double received) => new()
    {
        [SeriesKey.CpuOther] = cpu,
        [SeriesKey.Camera("gate", "received")] = received,
        [SeriesKey.Camera("gone", "received")] = received,
    };

    private static JsonElement Series(JsonElement metrics, string key) =>
        Assert.Single(metrics.GetProperty("series").EnumerateArray(), series => series.GetProperty("key").GetString() == key);

    private static double?[] Values(JsonElement series) =>
        [.. series.GetProperty("values").EnumerateArray().Select(value => value.ValueKind == JsonValueKind.Null ? (double?)null : value.GetDouble())];
}
