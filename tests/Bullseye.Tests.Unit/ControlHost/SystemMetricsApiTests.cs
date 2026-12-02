using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SystemHealth;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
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
    public async Task Every_signed_in_user_reads_the_codecs_and_only_admins_the_metrics()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "a-long-enough-password" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");

        using HttpResponseMessage codecs = await userf.GetAsync("api/v1/system/codecs");
        using HttpResponseMessage metrics = await userf.GetAsync("api/v1/system/metrics?range=1h");
        using HttpResponseMessage nobody = await host.NewBrowser(IPAddress.Parse("192.0.2.21")).GetAsync("api/v1/system/codecs");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized), (codecs.StatusCode, metrics.StatusCode, nobody.StatusCode));
        JsonElement list = (await codecs.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("codecs");
        Assert.Equal(["h264", "h265", "av1"], list.EnumerateArray().Select(codec => codec.GetProperty("codec").GetString()));
        Assert.True(list[0].GetProperty("records").GetBoolean());
        Assert.Equal(JsonValueKind.Null, list[0].GetProperty("boxDecodes").ValueKind);
    }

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
        Assert.Equal(ProductVersion.Current.ToString(), metrics.GetProperty("version").GetString());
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

        // The AI host listed no codec: what the box decodes is not measured.
        Assert.All(hardware.GetProperty("codecs").EnumerateArray(), codec => Assert.Equal(JsonValueKind.Null, codec.GetProperty("boxDecodes").ValueKind));
    }

    [Fact]
    public async Task The_decode_path_and_what_the_box_decodes_in_hardware_are_served()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        AddCamera(host, "yard", "Yard");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var ai = new AiWire.AiStatusReply { Device = "openvino-gpu" };
        ai.Cameras.Add(new AiWire.CameraAnalysisStatus { CameraId = "gate", RateInForce = 5, DecodePath = "vaapi" });
        ai.Cameras.Add(new AiWire.CameraAnalysisStatus { CameraId = "yard", RateInForce = 5 });
        ai.HardwareDecode.Add(new AiWire.CodecSupport { Codec = "h264", Hardware = true });
        ai.HardwareDecode.Add(new AiWire.CodecSupport { Codec = "h265", Hardware = true });
        ai.HardwareDecode.Add(new AiWire.CodecSupport { Codec = "av1", Hardware = false });
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, new Wire.StatusReply(), ai, null, null, now));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        Dictionary<string, JsonElement> cameras = metrics.GetProperty("cameras").EnumerateArray().ToDictionary(camera => camera.GetProperty("id").GetString()!);
        Assert.Equal("vaapi", cameras["gate"].GetProperty("decodePath").GetString());

        // A decoder not open yet reports no path.
        Assert.Equal(JsonValueKind.Null, cameras["yard"].GetProperty("decodePath").ValueKind);
        Assert.Equal<string?>(
            ["hardware", "hardware", "software"],
            metrics.GetProperty("hardware").GetProperty("codecs").EnumerateArray().Select(codec => codec.GetProperty("boxDecodes").GetString()));
    }

    [Fact]
    public async Task A_camera_serves_its_shadow_confirm_totals_and_their_rates_with_a_series_each()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        AddCamera(host, "yard", "Yard");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Services.GetRequiredService<MetricHistory>().Add(now, new Dictionary<string, double?>
        {
            [SeriesKey.Camera("gate", "shadow_early")] = 6,
            [SeriesKey.Camera("gate", "shadow_rescued")] = 1.5,
        });
        var ai = new AiWire.AiStatusReply { Device = "cpu" };
        ai.Cameras.Add(new AiWire.CameraAnalysisStatus { CameraId = "gate", RateInForce = 5, ShadowEarlyTotal = 40, ShadowRescuedTotal = 9 });
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, new Wire.StatusReply(), ai, null, null, now));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        Dictionary<string, JsonElement> cameras = metrics.GetProperty("cameras").EnumerateArray().ToDictionary(camera => camera.GetProperty("id").GetString()!);
        Assert.Equal(40, cameras["gate"].GetProperty("shadowEarlyTotal").GetInt64());
        Assert.Equal(9, cameras["gate"].GetProperty("shadowRescuedTotal").GetInt64());
        Assert.Equal(6, cameras["gate"].GetProperty("shadowEarlyPerMinute").GetDouble());
        Assert.Equal(1.5, cameras["gate"].GetProperty("shadowRescuedPerMinute").GetDouble());

        // Not analysed: nothing counted, not zero.
        Assert.Equal(JsonValueKind.Null, cameras["yard"].GetProperty("shadowEarlyTotal").ValueKind);
        Assert.Equal(JsonValueKind.Null, cameras["yard"].GetProperty("shadowEarlyPerMinute").ValueKind);
        Assert.Equal<double?>([6], Values(Series(metrics, SeriesKey.Camera("gate", "shadow_early"))));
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

    [Fact]
    public async Task The_worst_stream_over_the_window_names_the_loss()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        Wire.StatusReply before = Status(Stream(Wire.StreamRole.Main, received: 0), Stream(Wire.StreamRole.Sub, received: 0));
        Wire.StatusReply latest = Status(Stream(Wire.StreamRole.Main, received: 950, written: 950, slowDisk: 50), Stream(Wire.StreamRole.Sub, received: 1_000, written: 1_000));
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, latest, null, null, null, now, new MediaSample(now - 60_000, before)));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        JsonElement gate = Assert.Single(metrics.GetProperty("cameras").EnumerateArray());
        Assert.Equal(5, gate.GetProperty("lostPercent").GetDouble(), 6);
        Assert.Equal("disk too slow", gate.GetProperty("lostCause").GetString());
        JsonElement[] streams = [.. gate.GetProperty("streams").EnumerateArray()];
        Assert.Equal(5, streams[0].GetProperty("lostPercent").GetDouble(), 6);
        Assert.Equal(950 / 60.0, streams[0].GetProperty("receivedFps").GetDouble(), 6);
        Assert.Equal(0, streams[1].GetProperty("lostPercent").GetDouble());
        Assert.Equal(1_000 / 60.0, streams[1].GetProperty("writtenFps").GetDouble(), 6);
        JsonElement recording = metrics.GetProperty("recording");
        Assert.Equal("problem", recording.GetProperty("state").GetString());
        Assert.Equal("1 camera dropped frames: disk too slow", recording.GetProperty("sentence").GetString());
    }

    [Fact]
    public async Task Reconnects_added_in_the_window_read_as_a_camera_link()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        Wire.StatusReply before = Status(Stream(Wire.StreamRole.Main, received: 0));
        Wire.StatusReply latest = Status(Stream(Wire.StreamRole.Main, received: 600, written: 600, reconnects: 2));
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, latest, null, null, null, now, new MediaSample(now - 60_000, before)));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        JsonElement recording = metrics.GetProperty("recording");
        Assert.Equal("warning", recording.GetProperty("state").GetString());
        Assert.Equal("1 camera receives fewer frames than usual: camera link", recording.GetProperty("sentence").GetString());
        Assert.Equal(0, Assert.Single(metrics.GetProperty("cameras").EnumerateArray()).GetProperty("lostPercent").GetDouble());
    }

    [Fact]
    public async Task With_detection_off_on_every_camera_detection_reads_off()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        AddCamera(host, "yard", "Yard");
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, new Wire.StatusReply(), new AiWire.AiStatusReply { Device = "cpu" }, null, null, now));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        JsonElement detection = metrics.GetProperty("detection");
        Assert.Equal("ok", detection.GetProperty("state").GetString());
        Assert.Equal("Detection is off", detection.GetProperty("sentence").GetString());
        Assert.All(metrics.GetProperty("cameras").EnumerateArray(), camera => Assert.False(camera.GetProperty("detecting").GetBoolean()));
    }

    [Fact]
    public async Task An_enabled_camera_missing_from_the_ai_reply_still_counts_as_detecting()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate", "Gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(Host, new Wire.StatusReply(), new AiWire.AiStatusReply { Device = "cpu" }, null, null, now));
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=1h");

        Assert.True(Assert.Single(metrics.GetProperty("cameras").EnumerateArray()).GetProperty("detecting").GetBoolean());
        Assert.NotEqual("Detection is off", metrics.GetProperty("detection").GetProperty("sentence").GetString());
    }

    [Fact]
    public async Task The_day_range_serves_minute_points_of_the_last_24_hours()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        MetricHistory history = host.Services.GetRequiredService<MetricHistory>();
        history.LoadMinute(now - (25 * 3_600_000), new Dictionary<string, double?> { [SeriesKey.CpuOther] = 9 });
        history.LoadMinute(now - (2 * 3_600_000), new Dictionary<string, double?> { [SeriesKey.CpuOther] = 1 });
        history.LoadMinute(now - 3_600_000, new Dictionary<string, double?> { [SeriesKey.CpuOther] = 3 });
        await host.SignInAsync();

        JsonElement metrics = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/metrics?range=24h");

        JsonElement cpu = Series(metrics, SeriesKey.CpuOther);
        Assert.Equal(now - (2 * 3_600_000), cpu.GetProperty("startUnixMs").GetInt64());
        Assert.Equal(60_000, cpu.GetProperty("stepMs").GetInt32());
        double?[] values = Values(cpu);
        Assert.Equal(61, values.Length);
        Assert.Equal(1, values[0]);
        Assert.Equal(3, values[^1]);
        Assert.DoesNotContain(9, values);
    }

    [Fact]
    public void A_point_before_the_last_slot_is_left_out_and_values_are_rounded()
    {
        const long now = 1_800_000_000_000;
        var history = new MetricHistory();
        history.Add(now - 10_000, new Dictionary<string, double?> { [SeriesKey.CpuOther] = 1.234 });
        history.Add(now - 5_000, new Dictionary<string, double?> { [SeriesKey.CpuOther] = 2.345678 });
        history.Add(now - 20_000, new Dictionary<string, double?> { [SeriesKey.CpuOther] = 9 });

        SeriesModel cpu = Assert.Single(SystemMetricsApi.Series(history, SystemMetricsApi.Parse("1h")!, now - 3_600_000, []));

        Assert.Equal(now - 10_000, cpu.StartUnixMs);
        Assert.Equal<double?>([1.23, 2.35], cpu.Values);
    }

    private static Wire.StatusReply Status(params Wire.StreamStatus[] streams)
    {
        var status = new Wire.StatusReply { StartedUnixMs = 1 };
        status.Streams.AddRange(streams);
        return status;
    }

    private static Wire.StreamStatus Stream(Wire.StreamRole role, long received, long written = 0, long slowDisk = 0, long reconnects = 0) => new()
    {
        CameraId = "gate",
        Role = role,
        FramesReceived = received,
        FramesWritten = written,
        FramesDroppedSlowDisk = slowDisk,
        Reconnects = reconnects,
    };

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
