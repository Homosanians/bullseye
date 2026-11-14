using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.AiLoad;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Tests.Unit.Control;
using Bullseye.Tests.Unit.Media;
using Bullseye.Tests.Unit.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using AiWire = Bullseye.Contracts.Ai;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>AI load (2026-11-15): the modules' own figures, the day's ring, the rows and their API.</summary>
public sealed class AiLoadTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 15, 8, 0, 0, TimeSpan.Zero);

    // ----- The modules' own figures -----

    private static JsonObject PlatesWithMetrics(int count = 2)
    {
        JsonObject manifest = ModuleManifestTests.Plates();
        var metrics = new JsonArray();
        metrics.Add(new JsonObject { ["id"] = "reads", ["label"] = "load.reads", ["unit"] = "per_second", ["kind"] = "counter" });
        metrics.Add(new JsonObject { ["id"] = "backlog", ["label"] = "load.backlog", ["unit"] = "count", ["kind"] = "gauge" });
        for (int i = 2; i < count; i++)
        {
            metrics.Add(new JsonObject { ["id"] = $"m{i}", ["label"] = $"load.m{i}", ["unit"] = "ms", ["kind"] = "gauge" });
        }

        manifest["metrics"] = metrics;
        return manifest;
    }

    private static ModuleRegistry Registry(params JsonObject[] manifests) =>
        new([.. manifests.Select((manifest, i) => ($"m{i}.json", manifest.ToJsonString()))], ManifestSchema.Builtin());

    [Fact]
    public void A_manifest_declares_at_most_eight_metrics_each_once()
    {
        ModuleManifest plates = Registry(PlatesWithMetrics()).Find("plates")!;
        Assert.Equal([("reads", "counter", "per_second"), ("backlog", "gauge", "count")], plates.Metrics.Select(m => (m.Id, m.Kind, m.Unit)));

        ModuleRegistry nine = Registry(PlatesWithMetrics(9));
        Assert.Contains(nine.Failed.Single().Problems, problem => problem.Contains("$.metrics must have at most 8 item(s)", StringComparison.Ordinal));

        JsonObject twice = PlatesWithMetrics();
        twice["metrics"]!.AsArray().Add(new JsonObject { ["id"] = "reads", ["label"] = "load.again", ["unit"] = "count", ["kind"] = "gauge" });
        Assert.Contains(Registry(twice).Failed.Single().Problems, problem => problem.Contains("declares the metric reads more than once", StringComparison.Ordinal));

        JsonObject badUnit = PlatesWithMetrics();
        badUnit["metrics"]![0]!["unit"] = "furlongs";
        Assert.NotEmpty(Registry(badUnit).Failed);
    }

    [Fact]
    public void Only_declared_finite_figures_are_kept_one_each_ten_seconds()
    {
        var time = new ManualTimeProvider(T0);
        var intake = new ModuleFigureIntake(Registry(PlatesWithMetrics()), time, NullLogger<ModuleFigureIntake>.Instance);

        int kept = intake.Take("plates",
        [
            new AiWire.ModuleFigure { Id = "reads", Value = 12 },
            new AiWire.ModuleFigure { Id = "backlog", Value = double.NaN },
            new AiWire.ModuleFigure { Id = "invented", Value = 1 },
            new AiWire.ModuleFigure { Id = "", Value = 1 },
        ]);
        Assert.Equal(1, kept);
        Assert.Equal(12, intake.Latest("plates", "reads")!.Value.Value);
        Assert.Null(intake.Latest("plates", "backlog"));
        Assert.Null(intake.Latest("plates", "invented"));

        // A counter below zero, infinity, a module nobody declared, and a second value within 10 s: all dropped.
        Assert.Equal(0, intake.Take("plates", [new AiWire.ModuleFigure { Id = "reads", Value = 13 }]));
        Assert.Equal(0, intake.Take("ghost", [new AiWire.ModuleFigure { Id = "reads", Value = 1 }]));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, intake.Take("plates", [new AiWire.ModuleFigure { Id = "reads", Value = -1 }, new AiWire.ModuleFigure { Id = "backlog", Value = double.PositiveInfinity }]));
        Assert.Equal(1, intake.Take("plates", [new AiWire.ModuleFigure { Id = "reads", Value = 14 }]));
        Assert.Equal(14, intake.Latest("plates", "reads")!.Value.Value);
        Assert.Equal(7, intake.Dropped);
    }

    // ----- The day's ring -----

    [Fact]
    public void The_ring_file_has_one_fixed_size_and_keeps_its_minutes_over_a_restart()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, "ai-load.bin");
        var ring = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 4);
        ring.Load();
        long size = new FileInfo(path).Length;
        Assert.Equal(ring.FileBytes, size);

        long start = T0.ToUnixTimeMilliseconds();
        for (int minute = 0; minute < 3000; minute++)
        {
            ring.Record(start + (minute * 60_000L), new Dictionary<string, double?>
            {
                ["detection.cpu"] = minute,
                ["plates.cpu"] = minute % 2 == 0 ? minute : null,
                [$"spill{minute % 9}"] = 1,
            });
        }

        // Many more minutes than slots and more keys than the cap: the file is the size it was made.
        Assert.Equal(size, new FileInfo(path).Length);
        Assert.Equal(4, ring.Keys.Count);

        long now = start + (2999 * 60_000L);
        var again = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 4);
        again.Load();
        (long first, IReadOnlyList<double?> cpu) = again.Series("detection.cpu", now);
        Assert.Equal(AiLoadRing.Slots, cpu.Count);
        Assert.Equal(now - ((AiLoadRing.Slots - 1) * 60_000L), first);
        Assert.Equal(2999, cpu[^1]);
        Assert.Equal(2999 - AiLoadRing.Slots + 1, cpu[0]);
        (_, IReadOnlyList<double?> plates) = again.Series("plates.cpu", now);
        Assert.Null(plates[^1]);
        Assert.Equal(2998, plates[^2]);
    }

    [Fact]
    public void Minutes_older_than_a_day_and_a_file_of_another_shape_are_never_read()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, "ai-load.bin");
        File.WriteAllBytes(path, [1, 2, 3]);
        var ring = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 2);
        ring.Load();
        Assert.Equal(ring.FileBytes, new FileInfo(path).Length);

        long start = T0.ToUnixTimeMilliseconds();
        ring.Record(start, new Dictionary<string, double?> { ["detection.cpu"] = 5 });
        Assert.Equal(5, ring.Series("detection.cpu", start).Values[^1]);

        // A day and a minute later the slot's minute is gone; the next day's minute in the same slot is not that one.
        Assert.All(ring.Series("detection.cpu", start + (AiLoadRing.Slots * 60_000L)).Values, value => Assert.Null(value));
    }

    // ----- The rows -----

    [Fact]
    public void Rows_turn_running_totals_into_rates_and_count_a_restart_from_zero()
    {
        var builder = new AiLoadBuilder();
        ModuleManifest plates = Registry(PlatesWithMetrics()).Find("plates")!;
        var queue = new Dictionary<string, int> { ["plates"] = 4 };
        KeptFigure? reads = new KeptFigure(100, 0);
        KeptFigure? Figure(string module, string id) => id == "reads" ? reads : new KeptFigure(7, 0);

        AiWire.AiStatusReply Status(long analysed, double inferenceMs, long done, long refused, double cpu, string startId = "s1")
        {
            var ai = new AiWire.AiStatusReply { StartId = startId, Device = "openvino-gpu", ModelLoaded = true };
            ai.Cameras.Add(new AiWire.CameraAnalysisStatus { CameraId = "gate", RateInForce = 5, AnalysedFramesTotal = analysed, ShedFramesTotal = analysed / 10, RateSkippedFramesTotal = analysed * 2, DecodeMsTotal = analysed * 5, InferenceMsTotal = inferenceMs, InferenceMs = 20 });
            ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "loaded", JobsDoneTotal = done, JobsRefusedTotal = refused, CpuSecondsTotal = cpu, ResidentBytes = 300, JobMsP50 = 800, JobMsP95 = 1500 });
            return ai;
        }

        (AiLoadNow first, _) = builder.Sample(Status(0, 0, 0, 0, 0), 0, "Detection", [plates], queue, Figure);
        Assert.Null(first.Sources[0].RatePerSecond);
        Assert.Equal("loaded", first.Sources[0].State);

        reads = new KeptFigure(150, 10_000);
        (AiLoadNow second, Dictionary<string, double?> values) = builder.Sample(Status(50, 1000, 2, 1, 3), 10_000, "Detection", [plates], queue, Figure, _ => 1);
        AiLoadSourceNow detector = second.Sources[0];
        Assert.Equal(("active", 5.0, 6.0, 1.5), (detector.State, detector.RatePerSecond!.Value, detector.AcceleratorSecondsPerMinute!.Value, detector.CpuSecondsPerMinute!.Value));
        Assert.Equal((30.0, 600.0), (detector.SkippedBusyPerMinute!.Value, detector.SkippedRatePerMinute!.Value));
        Assert.Equal(5.0, Assert.Single(detector.Cameras).AnalysedPerSecond);

        AiLoadSourceNow module = second.Sources[1];
        // Skipped: one job refused by its slot and one dropped by the queue, in 10 s.
        Assert.Equal(("active", 0.2, 12.0, 18.0, 4), (module.State, module.RatePerSecond!.Value, module.SkippedPerMinute!.Value, module.CpuSecondsPerMinute!.Value, module.Queue!.Value));
        Assert.Equal([5.0, 7.0], module.Figures.Select(f => f.Value!.Value));
        Assert.Equal(7.5, values["detection.load"]);
        Assert.Equal(5.0, values["plates.own.reads"]);

        // The AI host started again: its totals are lower and its start differs; no rate until the next sample.
        (AiLoadNow restarted, _) = builder.Sample(Status(3, 10, 0, 0, 0, startId: "s2"), 20_000, "Detection", [plates], queue, Figure);
        Assert.Null(restarted.Sources[0].RatePerSecond);
        (AiLoadNow after, _) = builder.Sample(Status(13, 10, 0, 0, 0, startId: "s2"), 30_000, "Detection", [plates], queue, Figure);
        Assert.Equal(1.0, after.Sources[0].RatePerSecond);
    }

    [Fact]
    public void A_stuck_module_wins_over_failed_and_an_absent_ai_host_leaves_every_state_unknown()
    {
        var builder = new AiLoadBuilder();
        ModuleManifest plates = Registry(ModuleManifestTests.Plates()).Find("plates")!;
        var ai = new AiWire.AiStatusReply { StartId = "s1" };
        ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "failed", StuckSinceUnixMs = 1234 });

        (AiLoadNow stuck, _) = builder.Sample(ai, 0, "Detection", [plates], new Dictionary<string, int>(), (_, _) => null);
        Assert.Equal(("idle", "stuck", 1234L), (stuck.Sources[0].State, stuck.Sources[1].State, stuck.Sources[1].StuckSinceUnixMs!.Value));

        (AiLoadNow away, _) = builder.Sample(null, 10_000, "Detection", [plates], new Dictionary<string, int>(), (_, _) => null);
        Assert.All(away.Sources, source => Assert.Null(source.State));
    }

    // ----- The API and the alarm -----

    [Fact]
    public async Task Only_admins_read_the_ai_load_and_a_row_serves_its_day()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AiLoadSampler sampler = host.Services.GetRequiredService<AiLoadSampler>();
        var ai = new AiWire.AiStatusReply { StartId = "s1", Device = "cpu", ModelLoaded = true };
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(null, null, ai, null, null, now));
        sampler.SampleOnce();

        await host.SignInAsync();
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.63"));
        await ScopedUser.ViewOnly("vi", "gate").SignInAsync(host, viewer);
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.64"));

        JsonElement load = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/ai-load");
        JsonElement detector = load.GetProperty("sources")[0];
        Assert.Equal(("detection", "detector", "loaded"), (detector.GetProperty("id").GetString(), detector.GetProperty("kind").GetString(), detector.GetProperty("state").GetString()));
        Assert.Equal(AiLoadSampler.SparkPoints, detector.GetProperty("spark").GetArrayLength());
        Assert.Contains(load.GetProperty("sources").EnumerateArray(), row => row.GetProperty("id").GetString() == "plates");

        using HttpResponseMessage refused = await viewer.GetAsync("api/v1/system/ai-load");
        using HttpResponseMessage anonymous = await nobody.GetAsync("api/v1/system/ai-load");
        using HttpResponseMessage seriesRefused = await viewer.GetAsync("api/v1/system/ai-load/series?source=detection");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, seriesRefused.StatusCode);

        JsonElement cpu = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/ai-load/series?source=detection&metric=cpu");
        JsonElement one = Assert.Single(cpu.GetProperty("series").EnumerateArray());
        Assert.Equal(("detection.cpu", 60_000, AiLoadRing.Slots), (one.GetProperty("key").GetString(), one.GetProperty("stepMs").GetInt32(), one.GetProperty("values").GetArrayLength()));

        using HttpResponseMessage unknown = await host.Client.GetAsync("api/v1/system/ai-load/series?source=ghost");
        using HttpResponseMessage badMetric = await host.Client.GetAsync("api/v1/system/ai-load/series?source=detection&metric=nope");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badMetric.StatusCode);
    }

    [Fact]
    public async Task A_stuck_module_raises_the_health_alarm()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AiLoadSampler sampler = host.Services.GetRequiredService<AiLoadSampler>();
        var ai = new AiWire.AiStatusReply { StartId = "s1" };
        ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "failed", StuckSinceUnixMs = host.Time.GetUtcNow().ToUnixTimeMilliseconds() });
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(null, null, ai, null, null, host.Time.GetUtcNow().ToUnixTimeMilliseconds()));
        sampler.SampleOnce();

        HealthModel health = host.Services.GetRequiredService<HealthReport>().Now();

        HealthAlertModel alert = Assert.Single(health.Alerts, alert => alert.Kind == AlertKinds.AiModuleStuck);
        Assert.Equal("error", alert.Severity);
        Assert.Contains("Licence plates", alert.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_load_far_over_its_usual_is_judged_over_a_day_of_minutes()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load();
        var facts = new SystemFacts();
        var sampler = new AiLoadSampler(facts, ring, Registry(ModuleManifestTests.Plates()), new ModuleFigureIntake(Registry(), time, NullLogger<ModuleFigureIntake>.Instance),
            () => new Dictionary<string, int>(), time, NullLogger<AiLoadSampler>.Instance);
        long start = T0.ToUnixTimeMilliseconds();
        long now = start + (199 * 60_000L);

        // A quiet day with bursts (a vehicle now and then: one minute in ten at 18 s/min): ten busy minutes like its bursts are usual.
        void Day(double recent)
        {
            for (int minute = 0; minute < 200; minute++)
            {
                double load = minute >= 190 ? recent : minute % 10 == 0 ? 18 : 2;
                ring.Record(start + (minute * 60_000L), new Dictionary<string, double?> { ["plates.load"] = load });
            }
        }

        Day(recent: 20);
        Assert.False(sampler.OverUsual("plates", now));

        // Far above even its bursts for ten minutes: over its usual.
        Day(recent: 60);
        Assert.True(sampler.OverUsual("plates", now));

        // Under a tenth of a core nothing is far over anything.
        Day(recent: 5.9);
        Assert.False(sampler.OverUsual("plates", now));
    }
}
