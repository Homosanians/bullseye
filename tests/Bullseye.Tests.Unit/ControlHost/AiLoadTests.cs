using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Host.AiLoad;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Health;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.SystemHealth;
using Bullseye.Control.Host.Tier2;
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
    public void A_watched_figure_is_read_when_asked_and_only_a_declared_one_is_watched()
    {
        var time = new ManualTimeProvider(T0);
        var intake = new ModuleFigureIntake(Registry(PlatesWithMetrics()), time, NullLogger<ModuleFigureIntake>.Instance);
        double rows = 5;

        Assert.True(intake.Watch("plates", "reads", () => rows));
        Assert.False(intake.Watch("plates", "invented", () => 1));
        Assert.False(intake.Watch("nobody", "reads", () => 1));

        Assert.Equal(5, intake.Latest("plates", "reads")!.Value.Value);
        rows = 7;
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(7, intake.Latest("plates", "reads")!.Value.Value);
        rows = double.NaN;
        Assert.Null(intake.Latest("plates", "reads"));
        Assert.Null(intake.Latest("plates", "invented"));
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
        ring.Load(T0.ToUnixTimeMilliseconds());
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
        again.Load(now);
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
        ring.Load(T0.ToUnixTimeMilliseconds());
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

    [Fact]
    public void The_detector_fails_only_on_a_refused_model_and_an_unloaded_quiet_one_is_idle_with_no_frame_time()
    {
        var builder = new AiLoadBuilder();

        // The model unloads after its idle minutes: cameras keep their rate and their last frame's time, the model is named, nothing is refused.
        AiWire.AiStatusReply Status(string start, long analysed, bool loaded, string refused = "")
        {
            var ai = new AiWire.AiStatusReply { StartId = start, Device = "openvino-gpu", Model = "yolo", ModelLoaded = loaded };
            ai.Cameras.Add(new AiWire.CameraAnalysisStatus { CameraId = "gate", RateInForce = 5, AnalysedFramesTotal = analysed, InferenceMs = 423 });
            var wall = new Bullseye.Diagnostics.TimeHistogram();
            for (long frame = 0; frame < analysed; frame++)
            {
                wall.Record(TimeSpan.FromMilliseconds(423));
            }

            ai.DetectorFrames = new AiWire.DetectorFrames { Wall = Bullseye.Ai.Host.DetectorFrameStats.ToWire(wall) };
            ai.Models.Add(new AiWire.ModelInfo { Name = "yolo", Refused = refused });
            ai.Models.Add(new AiWire.ModelInfo { Name = "other", Refused = "This one did not load." });
            return ai;
        }

        AiLoadSourceNow Row(AiWire.AiStatusReply ai, long unixMs) =>
            builder.Sample(ai, unixMs, "Detection", [], new Dictionary<string, int>(), (_, _) => null).Now.Sources[0];

        Row(Status("s1", 0, loaded: true), 0);
        AiLoadSourceNow active = Row(Status("s1", 50, loaded: true), 10_000);
        Assert.Equal("active", active.State);
        Assert.InRange(active.JobMsP50!.Value, 417, 429);

        AiLoadSourceNow quiet = Row(Status("s1", 50, loaded: true), 20_000);
        Assert.Equal(("loaded", (double?)null), (quiet.State, quiet.JobMsP50));

        AiLoadSourceNow unloaded = Row(Status("s1", 50, loaded: false), 30_000);
        Assert.Equal(("idle", (double?)null), (unloaded.State, unloaded.JobMsP50));

        AiLoadSourceNow refused = Row(Status("s1", 50, loaded: false, refused: "The model file is not one this host reads."), 40_000);
        Assert.Equal("failed", refused.State);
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
    public async Task Two_modules_in_trouble_are_two_problems_and_two_events_each_naming_its_module()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        HealthAlertEvents events = host.Services.GetRequiredService<HealthAlertEvents>();
        await host.SyncAsync();
        events.Pass();
        host.Time.Advance(HealthAlertEvents.SettleTime);
        await host.SyncAsync();

        AiLoadSampler sampler = host.Services.GetRequiredService<AiLoadSampler>();
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        var ai = new AiWire.AiStatusReply { StartId = "s1" };
        ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "failed", StuckSinceUnixMs = now });
        ai.Modules.Add(new AiWire.ModuleStatus { Module = "faces", State = "failed", StuckSinceUnixMs = now });
        host.Services.GetRequiredService<SystemFacts>().Set(new SystemFactsReading(null, null, ai, null, null, now));
        sampler.SampleOnce();

        HealthModel health = host.Services.GetRequiredService<HealthReport>().Now();
        HealthAlertModel[] stuck = [.. health.Alerts.Where(alert => alert.Kind == AlertKinds.AiModuleStuck).OrderBy(alert => alert.ModuleId, StringComparer.Ordinal)];
        Assert.Equal(["faces", "plates"], stuck.Select(alert => alert.ModuleId));
        Assert.All(stuck, alert => Assert.Null(alert.CameraId));

        // Kept as a system event each: the second module's problem is never taken for the first's.
        events.Pass();
        BoxEvent[] open = [.. host.Services.GetRequiredService<OpenEvents>().Open().Where(e => e.Kind == "ai_module_stuck")];
        Assert.Equal(["faces", "plates"], open.Select(e => EventsApi.Model(e).ModuleId).Order(StringComparer.Ordinal));
    }

    private static AiLoadSampler Sampler(AiLoadRing ring, SystemFacts facts, ManualTimeProvider time) =>
        new(facts, ring, Registry(ModuleManifestTests.Plates()), new ModuleFigureIntake(Registry(), time, NullLogger<ModuleFigureIntake>.Instance),
            () => new Dictionary<string, int>(), time, NullLogger<AiLoadSampler>.Instance);

    /// <summary>A whole day of plates' load, a minute each, ending at minute 1439: one minute in ten at 18 s/min, the rest at 2, then the given last minutes.</summary>
    private static void Day(AiLoadRing ring, long start, params double[] last)
    {
        for (int minute = 0; minute < AiLoadRing.Slots; minute++)
        {
            int fromEnd = AiLoadRing.Slots - minute;
            double load = fromEnd <= last.Length ? last[^fromEnd] : minute % 10 == 0 ? 18 : 2;
            ring.Record(start + (minute * 60_000L), new Dictionary<string, double?> { ["plates.load"] = load });
        }
    }

    [Fact]
    public void A_load_far_over_its_usual_is_judged_over_a_day_of_minutes_and_ends_only_once_it_settles()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        AiLoadSampler sampler = Sampler(ring, new SystemFacts(), time);
        long start = T0.ToUnixTimeMilliseconds();
        long now = start + ((AiLoadRing.Slots - 1) * 60_000L);

        // A quiet day with bursts (one minute in ten at 18 s/min): ten busy minutes like its bursts are usual.
        Day(ring, start, [.. Enumerable.Repeat(20.0, 10)]);
        Assert.False(sampler.OverUsual("plates", now));

        // Far above even its bursts for ten minutes: over its usual (3 times its 95th percentile of 18).
        Day(ring, start, [.. Enumerable.Repeat(60.0, 10)]);
        Assert.True(sampler.OverUsual("plates", now));

        // Hysteresis: back to 40 (under 3 times, over 2 times) it stays over; under 2 times for its last 5 minutes it has settled.
        Day(ring, start, [.. Enumerable.Repeat(60.0, 5), .. Enumerable.Repeat(40.0, 5)]);
        Assert.False(sampler.Settled("plates", now));
        Day(ring, start, [.. Enumerable.Repeat(60.0, 5), .. Enumerable.Repeat(30.0, 5)]);
        Assert.True(sampler.Settled("plates", now));

        // Under a tenth of a core nothing is far over anything.
        Day(ring, start, [.. Enumerable.Repeat(5.9, 10)]);
        Assert.False(sampler.OverUsual("plates", now));
    }

    [Fact]
    public void A_burst_that_settled_never_reopens_on_its_own_minutes_but_a_new_burst_does()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        var facts = new SystemFacts();
        AiLoadSampler sampler = Sampler(ring, facts, time);
        long start = T0.ToUnixTimeMilliseconds();
        long now = start + ((AiLoadRing.Slots - 1) * 60_000L);

        // Every sample reads a new status of the same minute, so the sampler writes nothing into the ring the test lays out.
        bool Over(params double[] last)
        {
            Day(ring, start, last);
            var ai = new AiWire.AiStatusReply { StartId = "s1" };
            ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "loaded" });
            facts.Set(new SystemFactsReading(null, null, ai, null, null, now, Stamp: 0));
            sampler.SampleOnce();
            return sampler.Troubles.Any(trouble => trouble.Source == "plates" && !trouble.Stuck);
        }

        // A long burst at 100 (usual 18): over.
        Assert.True(Over([.. Enumerable.Repeat(100.0, 10)]));

        // Its last 5 minutes back at 30, under 2 times: settled. The 10 minutes still average 65, over 3 times, yet the next samples
        // stay closed: those busy minutes were already judged.
        Assert.False(Over([.. Enumerable.Repeat(100.0, 5), .. Enumerable.Repeat(30.0, 5)]));
        for (int sample = 0; sample < 6; sample++)
        {
            Assert.False(Over([.. Enumerable.Repeat(100.0, 5), .. Enumerable.Repeat(30.0, 5)]));
        }

        Assert.False(Over([.. Enumerable.Repeat(100.0, 4), .. Enumerable.Repeat(30.0, 6)]));

        // A new burst after the clear, its own last 5 minutes at 70, over 3 times: over again.
        Assert.True(Over([.. Enumerable.Repeat(100.0, 2), .. Enumerable.Repeat(30.0, 3), .. Enumerable.Repeat(70.0, 5)]));
    }

    /// <summary>A whole day of plates' load and the part of it on old footage, a minute each, ending at minute 1439; <paramref name="minute"/> gets the minutes left to the end (1: the last).</summary>
    private static void DayOf(AiLoadRing ring, long start, Func<int, (double Load, double Background)> minute)
    {
        for (int at = 0; at < AiLoadRing.Slots; at++)
        {
            (double load, double background) = minute(AiLoadRing.Slots - at);
            ring.Record(start + (at * 60_000L), new Dictionary<string, double?> { ["plates.load"] = load, ["plates.background"] = background });
        }
    }

    [Fact]
    public void Work_on_old_footage_never_raises_the_alarm_nor_lifts_the_usual_but_live_overload_still_does()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        var facts = new SystemFacts();
        AiLoadSampler sampler = Sampler(ring, facts, time);
        long start = T0.ToUnixTimeMilliseconds();
        long now = start + ((AiLoadRing.Slots - 1) * 60_000L);
        bool Raised()
        {
            var ai = new AiWire.AiStatusReply { StartId = "s1" };
            ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "loaded" });
            facts.Set(new SystemFactsReading(null, null, ai, null, null, now, Stamp: 0));
            sampler.SampleOnce();
            return sampler.Troubles.Any(trouble => trouble.Source == "plates" && !trouble.Stuck);
        }

        // A quiet day at 2 s/min, then a re-index an admin started: 60 s/min for ten minutes, all of it on old footage. No alarm.
        DayOf(ring, start, left => left <= 10 ? (60, 58) : (2, 0));
        Assert.False(sampler.OverUsual("plates", now));
        Assert.False(Raised());

        // The same 60 s/min of live work is far over its usual: the alarm.
        DayOf(ring, start, left => left <= 10 ? (60, 0) : (2, 0));
        Assert.True(sampler.OverUsual("plates", now));
        Assert.True(Raised());

        // A day of catch-up bursts (one minute in ten at 18, 16 of it old footage) is no usual live load: 20 s/min of live work is still far over.
        DayOf(ring, start, left => left <= 10 ? (20, 0) : left % 10 == 0 ? (18, 16) : (2, 0));
        Assert.True(sampler.OverUsual("plates", now));

        // Minutes kept before the background was counted apart have no background series: read as all live, as they were.
        Day(ring, start, [.. Enumerable.Repeat(60.0, 10)]);
        Assert.True(sampler.OverUsual("plates", now));
    }

    [Fact]
    public void A_modules_time_on_old_footage_is_its_own_figure_and_series_within_its_load()
    {
        var builder = new AiLoadBuilder();
        ModuleManifest plates = Registry(ModuleManifestTests.Plates()).Find("plates")!;
        AiWire.AiStatusReply Status(double cpu, double accelerator, double background)
        {
            var ai = new AiWire.AiStatusReply { StartId = "s1" };
            ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "loaded", CpuSecondsTotal = cpu, AcceleratorSecondsTotal = accelerator, BackgroundSecondsTotal = background });
            return ai;
        }

        builder.Sample(Status(0, 0, 0), 0, "Detection", [plates], new Dictionary<string, int>(), (_, _) => null);
        (AiLoadNow now, Dictionary<string, double?> values) = builder.Sample(Status(1, 2, 2.5), 10_000, "Detection", [plates], new Dictionary<string, int>(), (_, _) => null);

        // 3 s of work in 10 s is 18 s/min, 15 of them on old footage: the load stays the whole, the background is said beside it.
        AiLoadSourceNow row = now.Sources[1];
        Assert.Equal((18.0, 15.0), (row.Load!.Value, row.BackgroundSecondsPerMinute!.Value));
        Assert.Equal((18.0, 15.0), (values["plates.load"]!.Value, values["plates.background"]!.Value));
        Assert.Contains("background", AiLoadApi.Metrics);
    }

    [Fact]
    public void Less_than_half_a_day_measured_is_no_usual_load_to_be_over()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        AiLoadSampler sampler = Sampler(ring, new SystemFacts(), time);
        long start = T0.ToUnixTimeMilliseconds();
        for (int minute = 0; minute < 600; minute++)
        {
            ring.Record(start + (minute * 60_000L), new Dictionary<string, double?> { ["plates.load"] = minute >= 590 ? 60 : 2 });
        }

        Assert.False(sampler.OverUsual("plates", start + (599 * 60_000L)));
    }

    // ----- Review, 2026-11-15 -----

    [Fact]
    public void A_huge_figure_is_dropped_at_the_intake_and_never_kept_as_infinity()
    {
        var time = new ManualTimeProvider(T0);
        var intake = new ModuleFigureIntake(Registry(PlatesWithMetrics()), time, NullLogger<ModuleFigureIntake>.Instance);
        Assert.Equal(0, intake.Take("plates", [new AiWire.ModuleFigure { Id = "backlog", Value = 1e300 }]));
        Assert.Equal(0, intake.Take("plates", [new AiWire.ModuleFigure { Id = "backlog", Value = -2e15 }]));
        Assert.Equal(1, intake.Take("plates", [new AiWire.ModuleFigure { Id = "backlog", Value = 1e15 }]));

        // A value past a float's range reads as not measured, never as infinity (which JSON cannot carry).
        using var directory = new TempDirectory();
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        long start = T0.ToUnixTimeMilliseconds();
        ring.Load(start);
        ring.Record(start, new Dictionary<string, double?> { ["plates.own.backlog"] = 1e300, ["plates.cpu"] = 1 });
        Assert.Null(ring.Series("plates.own.backlog", start).Values[^1]);
        Assert.Equal(1, ring.Series("plates.cpu", start).Values[^1]);
    }

    [Fact]
    public void A_wall_clock_stepped_back_never_stops_the_sampling_nor_the_figures()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        var facts = new SystemFacts();
        AiLoadSampler sampler = Sampler(ring, facts, time);

        AiWire.AiStatusReply Status(bool stuck, long done)
        {
            var ai = new AiWire.AiStatusReply { StartId = "s1" };
            ai.Modules.Add(new AiWire.ModuleStatus { Module = "plates", State = "loaded", JobsDoneTotal = done, StuckSinceUnixMs = stuck ? T0.ToUnixTimeMilliseconds() : 0 });
            return ai;
        }

        void Read(AiWire.AiStatusReply ai) =>
            facts.Set(new SystemFactsReading(null, null, ai, null, null, time.GetUtcNow().ToUnixTimeMilliseconds(), Stamp: time.GetTimestamp()));

        // A monotonic stamp of 0 is "not known": the test clock starts there.
        time.Advance(TimeSpan.FromSeconds(1));
        Read(Status(stuck: true, done: 0));
        sampler.SampleOnce();
        Assert.True(Assert.Single(sampler.Troubles).Stuck);

        // An hour back on the wall clock, 10 s on the monotonic one: the new reading is sampled, its rate measured on the 10 s, and the
        // stuck alarm ends with it.
        time.Advance(TimeSpan.FromSeconds(10));
        time.StepWallClock(TimeSpan.FromHours(-1));
        Read(Status(stuck: false, done: 5));
        sampler.SampleOnce();
        Assert.Empty(sampler.Troubles);
        Assert.Equal(0.5, sampler.Now.Sources.Single(source => source.Id == "plates").RatePerSecond);

        // The figures' 10 s are the monotonic clock's too.
        var intake = new ModuleFigureIntake(Registry(PlatesWithMetrics()), time, NullLogger<ModuleFigureIntake>.Instance);
        Assert.Equal(1, intake.Take("plates", [new AiWire.ModuleFigure { Id = "reads", Value = 1 }]));
        time.StepWallClock(TimeSpan.FromHours(-1));
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(1, intake.Take("plates", [new AiWire.ModuleFigure { Id = "reads", Value = 2 }]));
    }

    [Fact]
    public void A_series_with_nothing_for_a_day_gives_its_place_back_and_a_long_key_is_not_kept()
    {
        using var directory = new TempDirectory();
        string path = Path.Combine(directory.Path, "ai-load.bin");
        var ring = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 2);
        long start = T0.ToUnixTimeMilliseconds();
        ring.Load(start);
        ring.Record(start, new Dictionary<string, double?> { ["gone.cpu"] = 1, ["kept.cpu"] = 1 });
        Assert.Equal(2, ring.Keys.Count);

        // A day later gone.cpu has had nothing since; its place goes to a new series, and the file says so after a restart.
        for (int minute = 1; minute <= AiLoadRing.Slots; minute++)
        {
            ring.Record(start + (minute * 60_000L), new Dictionary<string, double?> { ["kept.cpu"] = 2, ["new.cpu"] = minute == AiLoadRing.Slots ? 3 : null });
        }

        Assert.Equal(["kept.cpu", "new.cpu"], ring.Keys.Order());
        long now = start + (AiLoadRing.Slots * 60_000L);
        var again = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 2);
        again.Load(now);
        Assert.Equal(["kept.cpu", "new.cpu"], again.Keys.Order());
        Assert.Equal(3, again.Series("new.cpu", now).Values[^1]);

        string tooLong = new('k', AiLoadRing.KeyBytes + 1);
        ring.Record(now + 60_000, new Dictionary<string, double?> { [tooLong] = 1, ["kept.cpu"] = 2 });
        Assert.DoesNotContain(tooLong, ring.Keys);
    }

    [Fact]
    public void A_ring_that_could_not_be_made_at_start_is_made_by_the_next_minute_and_leaves_no_temporary_file()
    {
        using var directory = new TempDirectory();
        string folder = Path.Combine(directory.Path, "later");
        string path = Path.Combine(folder, "ai-load.bin");
        var ring = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 2);
        long start = T0.ToUnixTimeMilliseconds();
        ring.Load(start);
        Assert.False(File.Exists(path));

        Directory.CreateDirectory(folder);
        ring.Record(start, new Dictionary<string, double?> { ["detection.cpu"] = 4 });

        Assert.Equal(ring.FileBytes, new FileInfo(path).Length);
        Assert.False(File.Exists(path + ".tmp"));
        var again = new AiLoadRing(path, NullLogger<AiLoadRing>.Instance, seriesCap: 2);
        again.Load(start);
        Assert.Equal(4, again.Series("detection.cpu", start).Values[^1]);
    }

    [Fact]
    public async Task Right_after_a_restart_a_row_the_ring_keeps_serves_its_day_before_the_first_sample()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AiLoadRing ring = host.Services.GetRequiredService<AiLoadSampler>().Ring;
        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        ring.Record(now, new Dictionary<string, double?> { ["detection.cpu"] = 2, ["detection.load"] = 3 });
        await host.SignInAsync();

        JsonElement all = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/ai-load/series?source=detection");
        Assert.Equal(["detection.load", "detection.cpu"], all.GetProperty("series").EnumerateArray().Select(series => series.GetProperty("key").GetString()));
        using HttpResponseMessage unknown = await host.Client.GetAsync("api/v1/system/ai-load/series?source=ghost");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }
    // ----- The second look at skipped moments -----

    private static AiLoadSampler RecheckSampler(AiLoadRing ring, SystemFacts facts, ManualTimeProvider time, Func<AiLoadRecheckReading?> recheck) =>
        new(facts, ring, Registry(ModuleManifestTests.Plates()), new ModuleFigureIntake(Registry(), time, NullLogger<ModuleFigureIntake>.Instance),
            () => new Dictionary<string, int>(), time, NullLogger<AiLoadSampler>.Instance, recheck: recheck);

    private static RecheckStatus Moments(int waiting, int added, int looked, int tooMany = 0) =>
        new(waiting, waiting * 5.0, looked, 0, 0, tooMany, 0, added, DateTimeOffset.FromUnixTimeMilliseconds(1), null);

    [Fact]
    public void The_second_look_is_sampled_only_while_it_is_on_as_moments_a_minute_and_detector_seconds_a_minute()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        var facts = new SystemFacts();
        AiLoadRecheckReading? reading = null;
        AiLoadSampler sampler = RecheckSampler(ring, facts, time, () => reading);

        void Sample()
        {
            facts.Set(new SystemFactsReading(null, null, new AiWire.AiStatusReply { StartId = "s1" }, null, null, time.GetUtcNow().ToUnixTimeMilliseconds(), Stamp: time.GetTimestamp()));
            sampler.SampleOnce();
        }

        // Off: nothing is said and nothing kept.
        time.Advance(TimeSpan.FromSeconds(1));
        Sample();
        Assert.Null(sampler.Now.Recheck);

        reading = new AiLoadRecheckReading(Moments(waiting: 10, added: 100, looked: 20), DetectorSeconds: 50);
        time.Advance(TimeSpan.FromSeconds(10));
        Sample();
        Assert.Equal(10, sampler.Now.Recheck!.Status.Waiting);

        // 10 s later: 5 more moments, 1 more looked at, 7 s more of the detector: 30 and 6 a minute, 42 s a minute.
        reading = new AiLoadRecheckReading(Moments(waiting: 14, added: 105, looked: 21), DetectorSeconds: 57);
        time.Advance(TimeSpan.FromSeconds(10));
        Sample();

        // The next minute closes this one.
        time.Advance(TimeSpan.FromSeconds(60));
        Sample();
        long minute = (T0.ToUnixTimeMilliseconds() / AiLoadRing.StepMs) * AiLoadRing.StepMs;
        double? At(string key) => ring.Series(key, minute).Values[^1];
        Assert.Equal(30, At("recheck.added"));
        Assert.Equal(6, At("recheck.looked"));
        Assert.Equal(42, At("recheck.detector"));
        Assert.Equal(12, At("recheck.waiting"));
        Assert.Equal(0, At("recheck.too_many"));
        Assert.DoesNotContain(ring.Keys, key => key.StartsWith("recheck.", StringComparison.Ordinal) && !AiLoadRecheck.Metrics.Contains(key["recheck.".Length..]));
    }

    [Fact]
    public void The_second_looks_pace_is_its_mean_over_the_time_a_job_ran_and_its_live_skips_a_minute()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        var facts = new SystemFacts();
        var reading = new AiLoadRecheckReading(Moments(waiting: 1, added: 1, looked: 0), DetectorSeconds: 0);
        AiLoadSampler sampler = RecheckSampler(ring, facts, time, () => reading);

        void Sample(double running, long frames, long skips)
        {
            var ai = new AiWire.AiStatusReply { StartId = "s1", RecheckPacing = new AiWire.RecheckPacingTotals { RunningSeconds = running, Frames = frames, LiveSkips = skips } };
            facts.Set(new SystemFactsReading(null, null, ai, null, null, time.GetUtcNow().ToUnixTimeMilliseconds(), Stamp: time.GetTimestamp()));
            sampler.SampleOnce();
        }

        time.Advance(TimeSpan.FromSeconds(1));
        Sample(100, 150, 4);

        // 10 s later: a job ran 5 s of them at 2 frames a second, and 1 live frame was skipped: 6 a minute.
        time.Advance(TimeSpan.FromSeconds(10));
        Sample(105, 160, 5);

        // The AI host started again: its totals are all new.
        time.Advance(TimeSpan.FromSeconds(10));
        Sample(4, 4, 0);

        time.Advance(TimeSpan.FromSeconds(60));
        Sample(4, 4, 0);
        long minute = (T0.ToUnixTimeMilliseconds() / AiLoadRing.StepMs) * AiLoadRing.StepMs;
        double? At(string key) => ring.Series(key, minute).Values[^1];
        Assert.Equal(1.5, At("recheck.pace"));
        Assert.Equal(3, At("recheck.live_skips"));
    }

    [Fact]
    public void A_second_look_that_cannot_be_read_leaves_the_rows_sampled_and_says_nothing_of_it()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        ring.Load(T0.ToUnixTimeMilliseconds());
        var facts = new SystemFacts();
        AiLoadSampler sampler = RecheckSampler(ring, facts, time, () => throw new InvalidOperationException("database is locked"));
        time.Advance(TimeSpan.FromSeconds(1));
        facts.Set(new SystemFactsReading(null, null, new AiWire.AiStatusReply { StartId = "s1" }, null, null, time.GetUtcNow().ToUnixTimeMilliseconds(), Stamp: time.GetTimestamp()));
        sampler.SampleOnce();

        Assert.NotEmpty(sampler.Now.Sources);
        Assert.Null(sampler.Now.Recheck);
    }

    private static void Waiting(AiLoadRing ring, long start, int minutes, Func<int, double?> waiting, Func<int, double?>? dropped = null)
    {
        for (int minute = 0; minute < minutes; minute++)
        {
            ring.Record(start + (minute * 60_000L), new Dictionary<string, double?>
            {
                ["recheck.waiting"] = waiting(minute),
                ["recheck.too_many"] = dropped?.Invoke(minute) ?? 0,
            });
        }
    }

    [Fact]
    public void It_falls_behind_when_more_moments_wait_than_hours_ago_or_some_were_dropped_for_too_many()
    {
        using var directory = new TempDirectory();
        var time = new ManualTimeProvider(T0);
        var ring = new AiLoadRing(Path.Combine(directory.Path, "ai-load.bin"), NullLogger<AiLoadRing>.Instance);
        long start = T0.ToUnixTimeMilliseconds();
        ring.Load(start);
        AiLoadSampler sampler = RecheckSampler(ring, new SystemFacts(), time, () => null);
        int minutes = AiLoadRecheck.BehindHours * 60;
        long now = start + ((minutes - 1) * 60_000L);

        // Growing from 100 to 300 over the hours: behind, by 200.
        Waiting(ring, start, minutes, minute => 100 + (200.0 * minute / (minutes - 1)));
        AiLoadRecheckTrend grows = sampler.RecheckTrend(now);
        Assert.True(grows.Behind);
        Assert.Equal(200, grows.GrewBy);

        // Flat, or worked off: keeping up.
        Waiting(ring, start, minutes, _ => 100);
        Assert.False(sampler.RecheckTrend(now).Behind);
        Waiting(ring, start, minutes, minute => 300 - minute);
        Assert.False(sampler.RecheckTrend(now).Behind);

        // A few more is not falling behind.
        Waiting(ring, start, minutes, minute => minute == minutes - 1 ? 104 : 100);
        Assert.False(sampler.RecheckTrend(now).Behind);

        // Flat at the cap but dropping the oldest: behind all the same.
        Waiting(ring, start, minutes, _ => 1000, minute => minute % 30 == 0 ? 2 : 0);
        AiLoadRecheckTrend dropping = sampler.RecheckTrend(now);
        Assert.True(dropping.Behind);
        Assert.Equal(12, dropping.Dropped);

        // Not measured at the start of the hours (just turned on): nothing to judge.
        Waiting(ring, start, minutes, minute => minute < minutes - 30 ? null : 100 + (minute * 10.0));
        AiLoadRecheckTrend young = sampler.RecheckTrend(now);
        Assert.False(young.Behind);
        Assert.Null(young.GrewBy);
    }

    [Fact]
    public async Task The_ai_load_says_the_second_look_and_serves_its_series()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AiLoadSampler sampler = host.Services.GetRequiredService<AiLoadSampler>();
        await host.SignInAsync();

        // Off on every camera: nothing said, and no series.
        JsonElement off = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/ai-load");
        Assert.Equal(JsonValueKind.Null, off.GetProperty("recheck").ValueKind);
        using HttpResponseMessage none = await host.Client.GetAsync("api/v1/system/ai-load/series?source=recheck");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);

        long now = host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        sampler.Ring.Record(now, new Dictionary<string, double?> { ["recheck.waiting"] = 12, ["recheck.added"] = 3 });
        JsonElement all = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/ai-load/series?source=recheck");
        Assert.Equal(["recheck.waiting", "recheck.added"], all.GetProperty("series").EnumerateArray().Select(series => series.GetProperty("key").GetString()));
        JsonElement one = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/system/ai-load/series?source=recheck&metric=detector");
        Assert.Equal("recheck.detector", Assert.Single(one.GetProperty("series").EnumerateArray()).GetProperty("key").GetString());
    }
}
