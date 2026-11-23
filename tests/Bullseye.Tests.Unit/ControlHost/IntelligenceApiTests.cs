using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class IntelligenceApiTests
{
    [Fact]
    public async Task Only_an_admin_reads_intelligence()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        HttpClient editor = host.NewBrowser(IPAddress.Parse("192.0.2.61"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, editor);
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.62"));

        using HttpResponseMessage admin = await host.Client.GetAsync("api/v1/intelligence");
        using HttpResponseMessage refused = await editor.GetAsync("api/v1/intelligence");
        using HttpResponseMessage anonymous = await nobody.GetAsync("api/v1/intelligence");

        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task With_the_ai_host_away_intelligence_answers_running_false()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true, DetectionWake = ["motion", "sound"] });
        await host.SignInAsync();

        JsonElement status = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");

        Assert.False(status.GetProperty("running").GetBoolean());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("device").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("model").ValueKind);
        Assert.False(string.IsNullOrEmpty(status.GetProperty("siteId").GetString()));
        Assert.Equal(0, status.GetProperty("models").GetArrayLength());
        JsonElement gate = Assert.Single(status.GetProperty("cameras").EnumerateArray());
        Assert.Equal("gate", gate.GetProperty("camera").GetString());
        Assert.True(gate.GetProperty("enabled").GetBoolean());
        Assert.Equal(["motion", "sound"], gate.GetProperty("wake").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal(JsonValueKind.Null, gate.GetProperty("feed").ValueKind);
    }

    [Fact]
    public async Task A_small_box_gets_the_memory_note()
    {
        await using ControlHostFixture small = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<BoxMemory>();
            services.AddSingleton(new BoxMemory(() => 4L * 1024 * 1024 * 1024));
        });
        MediaLinkTests.AddCamera(small, "gate");
        await small.SignInAsync();

        JsonElement status = await small.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");

        JsonElement gate = Assert.Single(status.GetProperty("cameras").EnumerateArray());
        Assert.Equal("Detection needs an Analysis-tier server (about 6144 MB of memory; this one has 4096)", gate.GetProperty("note").GetString());

        await using ControlHostFixture large = await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<BoxMemory>();
            services.AddSingleton(new BoxMemory(() => 8L * 1024 * 1024 * 1024));
        });
        MediaLinkTests.AddCamera(large, "gate");
        await large.SignInAsync();
        JsonElement roomy = await large.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");
        Assert.Equal(JsonValueKind.Null, Assert.Single(roomy.GetProperty("cameras").EnumerateArray()).GetProperty("note").ValueKind);
    }

    [Fact]
    public async Task A_model_refused_at_the_last_push_is_named_even_when_the_status_does_not_list_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        MediaLinkTests.AddCamera(host, "gate");
        ai.Reply = _ => new ApplyAnalysisReply { RefusedModel = "slow-model" };
        var settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveGlobal(settings.Global() with { DetectionEnabled = true, DetectionModel = "slow-model" });
        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);
        await host.SignInAsync();

        // Not running now (null status), and so no registry to list the name in.
        JsonElement away = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");
        JsonElement named = Assert.Single(away.GetProperty("models").EnumerateArray());
        Assert.Equal("slow-model", named.GetProperty("name").GetString());
        Assert.Equal(IntelligenceApi.RefusedAtPush, named.GetProperty("refused").GetString());

        // Running, with a registry that does not hold the name.
        ai.Status = new AiStatusReply { Device = "cpu", Models = { new ModelInfo { Name = "yolo11n", Version = "1", Family = "yolo", Licence = "AGPL-3.0", TrainingData = "COCO" } } };
        JsonElement running = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");
        Assert.Contains(running.GetProperty("models").EnumerateArray(), model => model.GetProperty("name").GetString() == "slow-model" && model.GetProperty("refused").GetString() == IntelligenceApi.RefusedAtPush);
    }

    [Fact]
    public async Task A_running_ai_host_is_passed_through_with_a_refused_model_named_for_the_admin()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        MediaLinkTests.AddCamera(host, "gate");
        ai.Reply = _ => new ApplyAnalysisReply { RefusedModel = "rtdetr-x" };
        ai.Status = new AiStatusReply
        {
            Device = "openvino-cpu",
            Model = "yolo11n",
            ModelVersion = "1",
            ModelLoaded = true,
            GpuBusy = -1,
            GpuMemoryBytes = -1,
            Models =
            {
                new ModelInfo { Name = "yolo11n", Version = "1", Family = "yolo", Licence = "AGPL-3.0", TrainingData = "COCO" },
                new ModelInfo { Name = "rtdetr-x", Version = "1", Family = "detr", Licence = "Apache-2.0", TrainingData = "COCO" },
            },
            Cameras = { new CameraAnalysisStatus { CameraId = "gate", DecodedFps = 5, InferenceMs = 12, RateInForce = 5, Feed = "open" } },
        };
        var settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveGlobal(settings.Global() with { DetectionEnabled = true, DetectionModel = "rtdetr-x" });
        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);
        await host.SignInAsync();

        JsonElement status = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");

        Assert.True(status.GetProperty("running").GetBoolean());
        Assert.Equal("openvino-cpu", status.GetProperty("device").GetString());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("gpuBusy").ValueKind);
        JsonElement[] models = [.. status.GetProperty("models").EnumerateArray()];
        Assert.Equal(JsonValueKind.Null, models[0].GetProperty("refused").ValueKind);
        Assert.False(string.IsNullOrEmpty(models[1].GetProperty("refused").GetString()));
        JsonElement gate = Assert.Single(status.GetProperty("cameras").EnumerateArray());
        Assert.Equal("open", gate.GetProperty("feed").GetString());
        Assert.Equal(12, gate.GetProperty("inferenceMs").GetDouble());
        Assert.False(gate.GetProperty("lowerSubFpsAdvised").GetBoolean());
    }

    [Fact]
    public async Task The_ai_host_s_advice_to_lower_the_sub_stream_rate_is_passed_on_as_it_came()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        ai.Status = new AiStatusReply
        {
            Device = "cpu",
            Cameras =
            {
                new CameraAnalysisStatus { CameraId = "gate", DecodeMsPerFrame = 40, DecodedFps = 25, LowerSubFpsAdvised = true },
                new CameraAnalysisStatus { CameraId = "yard", DecodeMsPerFrame = 3, DecodedFps = 5 },
            },
        };
        await host.SignInAsync();

        JsonElement status = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence");

        Dictionary<string, bool> advised = status.GetProperty("cameras").EnumerateArray()
            .ToDictionary(camera => camera.GetProperty("camera").GetString()!, camera => camera.GetProperty("lowerSubFpsAdvised").GetBoolean());
        Assert.True(advised["gate"]);
        Assert.False(advised["yard"]);
    }
}
