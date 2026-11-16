using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Ptz;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tier2;
using Bullseye.Tests.Unit.Media;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using AnalysisConfiguration = Bullseye.Contracts.Ai.AnalysisConfiguration;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// 1g Task 17: off costs nothing on the control host. With smart search off (a new box never switches it on), no tier-2 job of it is
/// queued by any of its paths, the supervisor's marker stays clear for it, and a search answers without asking the worker. Each test
/// switches it on once as its control, so a pass can only come from the switch: the models are present, and plates run beside it.
/// <para>
/// Already pinned elsewhere, and not repeated here: a camera switched off gets no object job (AppearanceIngestTests), no scene
/// (SceneSchedulerTests), no re-index (ReindexApiTests) and no re-index after a mask (MaskChangeHandlerTests); the vector index is never
/// built while off (VectorIndexTests); a search with the module switched off after use reads no sentence (SmartSearchApiTests); an
/// attribute filter is refused while off (SmartSearchConditionNoticeTests); a write under the module's API answers 409 (ModulesApiTests).
/// </para>
/// </summary>
public sealed class SmartSearchOffTests : IDisposable
{
    private const string Module = "smart_search";
    private const string Camera = "gate";

    private static readonly string[] Labels = [DetectorLabels.Person, DetectorLabels.Vehicle], Gate = ["gate"];

    private readonly LogsHarness _harness = new();
    private readonly Meter _meter = new("Bullseye.Control.SmartSearchOffTests." + Guid.NewGuid().ToString("N"));
    private readonly ControlDatabase _control;
    private readonly SettingsStore _settings;
    private readonly Tier2JobStore _jobs;
    private readonly Tier2Enqueuer _enqueuer;
    private readonly SceneScheduler _scenes;
    private readonly AnalysisResultsIngest _ingest;
    private int _pictures;
    private int _track;

    public SmartSearchOffTests()
    {
        _control = ControlDatabase.Open(Path.Combine(_harness.Directory.Path, ControlDatabase.FileName));
        _settings = new SettingsStore(_control, _harness.Time, _meter);
        new CameraStore(_control, new Bullseye.Security.SecretBox([.. Enumerable.Range(1, 32).Select(i => (byte)i)], Bullseye.Security.SecretPurposes.CameraCredential), _harness.Time).Add(
            new CameraRecord(Camera, "Gate", "Acme", "Dome", "192.0.2.10", null, null, null, _harness.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), null));

        // Plates on: the queue is in use, so a smart search job could not be missing for want of tier-2 work. Smart search is never stored.
        Assert.True(_settings.SaveGlobal(new SettingsLayer { Plates = true }).IsSaved);
        var objects = new ObjectStore(_harness.Database, _harness.Time);
        var enrichments = new EnrichmentStore(_harness.Database, _harness.Time);
        _jobs = new Tier2JobStore(_harness.Database, _harness.Time);
        ModuleRegistry registry = ModuleRegistry.Builtin();
        _enqueuer = new Tier2Enqueuer(registry.All, _jobs, enrichments, objects, _settings, _harness.Time, _harness.Loggers) { ModelsPresent = _ => true };
        _scenes = new SceneScheduler(registry.All, _jobs, _settings, new SceneJobOrigins(), _harness.Time, _harness.Loggers)
        {
            TicksEvery = TimeSpan.Zero,
            Cameras = () => [Camera],
            ModelsPresent = _ => true,
            Picture = (_, _) =>
            {
                _pictures++;
                return Task.FromResult<PictureSample?>(new PictureSample(4, 4, new byte[16], _harness.Time.GetUtcNow()));
            },
        };
        _ingest = new AnalysisResultsIngest(objects, _harness.Open, new BestFrameStore(_harness.Directory.Path, _harness.Loggers), new FakeAiHost(),
            "0123456789abcdef", _harness.Time, _harness.Loggers, settings: _settings)
        {
            Tracks = new TrackListeners([_enqueuer, _scenes]),
        };
    }

    public void Dispose()
    {
        _ingest.Dispose();
        _scenes.Dispose();
        _control.Dispose();
        _meter.Dispose();
        _harness.Dispose();
    }

    [Fact]
    public async Task With_the_module_off_no_tier2_job_of_smart_search_is_ever_queued()
    {
        // A day of a busy camera: people and cars come and go, review items start, motion ends, the interval ticks.
        await DayAsync();

        Assert.Equal(0, JobsOf(Module));
        Assert.Equal(0, _pictures);
        Assert.True(JobsOf("plates") > 0);

        // The control: switched on, the same day queues its object and scene jobs.
        Assert.True(_settings.SaveGlobal(new SettingsLayer { Plates = true, SmartSearch = true }).IsSaved);
        await DayAsync();
        int on = JobsOf(Module);
        Assert.True(on > 0);

        // Switched off again, on the camera and globally alike: nothing more.
        Assert.True(_settings.SaveCamera(Camera, new SettingsLayer { SmartSearch = false }).IsSaved);
        await DayAsync();
        Assert.True(_settings.SaveGlobal(new SettingsLayer { Plates = true, SmartSearch = false }).IsSaved);
        Assert.True(_settings.SaveCamera(Camera, SettingsLayer.Empty).IsSaved);
        await DayAsync();
        Assert.Equal(on, JobsOf(Module));
    }

    [Fact]
    public async Task With_the_module_off_its_models_are_not_sent_to_the_worker()
    {
        // The e2e image's library: the plates' and smart search's fileless models, all present.
        string directory = Path.Combine(_harness.Directory.Path, "models");
        Directory.CreateDirectory(directory);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "colorblob.models.json"), Path.Combine(directory, Bullseye.Control.Host.Library.ModelLibrary.ListFile));
        using var library = new Bullseye.Control.Host.Library.ModelLibrary(directory, Bullseye.Control.Host.Library.ModelCatalogue.Builtin());
        var ai = new FakeAiHost { Status = new AiStatusReply() };
        ModuleRegistry registry = ModuleRegistry.Builtin();
        var sender = new Bullseye.Control.Host.Library.ModelSender(library, ai, () => null, _harness.Time, _harness.Loggers.CreateLogger("test"))
        {
            TaskNeeded = task => ControlApp.TaskNeededFor(registry, _settings.Snapshot(), task),
        };

        await sender.SyncAsync(null, CancellationToken.None);

        Assert.Contains(ai.Models.Keys, name => name.StartsWith("fake-plate-", StringComparison.Ordinal));
        Assert.DoesNotContain(ai.Models.Keys, name => name.StartsWith("fake-embed-", StringComparison.Ordinal));

        // Switched on for one camera, the next sync sends them.
        Assert.True(_settings.SaveCamera(Camera, new SettingsLayer { SmartSearch = true }).IsSaved);
        await sender.SyncAsync(null, CancellationToken.None);

        Assert.Equal(["fake-embed-image", "fake-embed-text"], ai.Models.Keys.Where(name => name.StartsWith("fake-embed-", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task With_the_module_off_the_supervisor_marker_stays_clear()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        var settings = host.Services.GetRequiredService<SettingsStore>();
        var pusher = host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        var marker = host.Services.GetRequiredService<AnalysisSupervisorMarker>();
        string file = host.Services.GetRequiredService<ControlOptions>().AiMarker;
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");

        // A new box, detection off: the module's settings stored on a camera, its switch never on.
        Assert.True(settings.SaveCamera("gate", new SettingsLayer { SmartSearch = false, SmartSearchSceneInterval = TimeSpan.FromSeconds(60) }).IsSaved);
        await pusher.SyncOnceAsync(CancellationToken.None);

        Assert.False(marker.IsWanted);
        Assert.False(File.Exists(file));
        Assert.DoesNotContain(ai.Applied, pushed => pushed.Cameras.Any(camera => camera.Modules.Contains(Module)));

        // The control: switched on for one camera, the AI host is wanted for it; switched off, it is let go.
        Assert.True(settings.SaveCamera("yard", new SettingsLayer { SmartSearch = true }).IsSaved);
        await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.Modules.Contains(Module)));
        await ClockRig.UntilAsync(() => marker.IsWanted);
        Assert.True(File.Exists(file));

        Assert.True(settings.SaveCamera("yard", SettingsLayer.Empty).IsSaved);
        await ai.NextAsync(pushed => pushed.Cameras.Count == 0);
        await ClockRig.UntilAsync(() => !marker.IsWanted);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task With_the_module_off_search_answers_without_calling_the_worker()
    {
        var worker = new Worker();
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton<ITier2Runner>(worker));
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        await host.SignInAsync();
        JsonElement describes = JsonDocument.Parse(new FilterConditions([new DescribesCondition("a person in a red jacket", "good")]).ToJson()).RootElement;

        // A new box: never switched on. A sentence, one camera's sentence, and a filter that names a sentence, which is read on save.
        JsonElement all = await SearchAsync(host.Client, new { text = "a person in a red jacket" });
        JsonElement gate = await SearchAsync(host.Client, new { text = "a red car", cameras = Gate });
        using HttpResponseMessage saved = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Red jackets", visibility = "private", conditions = describes });

        Assert.Equal(0, worker.Calls);
        Assert.Empty(all.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, all.GetProperty("textNotRead").ValueKind);
        Assert.Equal(["gate", "yard"], all.GetProperty("notSearched").EnumerateArray().Select(span => span.GetProperty("cameraId").GetString()));
        Assert.All(all.GetProperty("notSearched").EnumerateArray(), span => Assert.Equal("module_off", span.GetProperty("why").GetString()));
        Assert.Equal("module_off", Assert.Single(gate.GetProperty("notSearched").EnumerateArray()).GetProperty("why").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, saved.StatusCode);

        // The control: switched on for one camera, the same filter's sentence is read on save.
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveCamera("yard", new SettingsLayer { SmartSearch = true }).IsSaved);
        using HttpResponseMessage on = await host.Client.PostAsJsonAsync("api/v1/filters", new { name = "Red jackets", visibility = "private", conditions = describes });
        Assert.True(worker.Calls > 0);
    }

    /// <summary>A day of the camera: a person and a car through the ingest, a review item, a motion episode, and the scene ticks.</summary>
    private async Task DayAsync()
    {
        for (int hour = 0; hour < 24; hour++)
        {
            foreach (string label in Labels)
            {
                string id = $"0123456789abcdef:{AnalysisResultsIngestTests.S1}:{++_track}";
                DateTimeOffset start = _harness.Time.GetUtcNow();
                _ingest.Apply(new AnalysisResult { Track = AnalysisResultsIngestTests.Track("confirmed", trackId: id, label: label, start: start, jpeg: [0xFF, 0xD8, 1]) });
                _ingest.Apply(new AnalysisResult { Track = AnalysisResultsIngestTests.Track("ended", trackId: id, label: label, start: start, end: start.AddSeconds(8), jpeg: [0xFF, 0xD8, 1]) });
            }

            _enqueuer.ProcessPending();
            DateTimeOffset now = _harness.Time.GetUtcNow();
            _scenes.ItemStarted(new ReviewItemRow($"item-{_track}", Camera, now, null, ObjectStore.Detection));
            _scenes.Changed(new EventChange(
                new BoxEvent($"motion-{_track}", AnalysisSources.ServerMotion, CameraEventKinds.Motion, Camera, EventSeverity.Info, now, now.AddSeconds(5), "Detector: motion", new Dictionary<string, string>()),
                EventPhase.Ended));
            await _scenes.PassAsync(CancellationToken.None);
            _harness.Time.Advance(TimeSpan.FromHours(1));
            await _scenes.PassAsync(CancellationToken.None);
        }
    }

    private int JobsOf(string module)
    {
        using SqliteConnection connection = _harness.Database.Connect();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM tier2_jobs WHERE module = $module;";
        command.Parameters.AddWithValue("$module", module);
        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<JsonElement> SearchAsync(HttpClient client, object request)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync("api/v1/smart-search/search", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>The worker's link: counts every sentence asked of it, and reads each as one fixed vector of the catalogue's first model.</summary>
    private sealed class Worker : ITier2Runner
    {
        public int Calls { get; private set; }

        public Task<Tier2Reply> RunTier2Async(Tier2Job job, CancellationToken cancellation) => throw new AiHostUnavailableException();

        public Task<TextEmbedReply> EmbedTextAsync(TextEmbedRequest request, CancellationToken cancellation)
        {
            Calls++;
            var reply = new TextEmbedReply { Model = request.Model, ModelVersion = "1" };
            reply.Vector.AddRange([1f, 0f, 0f, 0f]);
            return Task.FromResult(reply);
        }
    }
}
