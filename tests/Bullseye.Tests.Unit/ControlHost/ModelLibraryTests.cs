using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The model library: the catalogue, downloads, uploads, custom models and what the AI host is sent.</summary>
public sealed class ModelLibraryTests : IDisposable
{
    private static readonly byte[] AlphaBytes = [.. Enumerable.Range(0, 3000).Select(i => (byte)(i * 7))];
    private static readonly byte[] BetaBytes = [.. Enumerable.Range(0, 2000).Select(i => (byte)(i * 13))];
    private static readonly byte[] PlateBytes = [.. Enumerable.Range(0, 1500).Select(i => (byte)(i * 11))];
    private static readonly byte[] CustomBytes = [.. Enumerable.Range(0, 1500).Select(i => (byte)(i * 3))];
    private static readonly Uri AlphaSource = new("https://models.example/alpha.onnx");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-library-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>
    /// A catalogue like the real one: the image's own detector, a downloadable one (alpha), one that comes only as an upload (beta), and a
    /// module's model (a plate detector, which is never a detector).
    /// </summary>
    internal static string Catalogue(string? alphaFile = null) => $$"""
        // A test catalogue.
        {
          "default": "base",
          "models": [
            { "name": "base", "version": "1", "task": "detect", "family": "yolo-e2e", "file": "base.onnx", "sha256": "{{new string('a', 64)}}", "size": 10,
              "builtIn": true, "source": null, "inputWidth": 640, "inputHeight": 640, "resize": "letterbox", "channelOrder": "rgb", "scale": 0.0039,
              "classes": [ { "index": 0, "source": "person", "label": "person", "subLabel": null } ], "licence": "Base licence" },
            { "name": "alpha", "version": "2", "family": "yolo", "file": "{{alphaFile ?? "alpha.onnx"}}", "sha256": "{{Sha(AlphaBytes)}}", "size": {{AlphaBytes.Length}},
              "source": "{{AlphaSource}}", "inputWidth": 640, "inputHeight": 640, "resize": "letterbox", "channelOrder": "rgb", "scale": 0.0039,
              "classes": [ { "index": 0, "source": "person", "label": "person", "subLabel": null } ], "licence": "Alpha licence", "trainingData": "COCO" },
            { "name": "beta", "version": "3", "task": "detect", "family": "detr-post", "file": "beta.onnx", "sha256": "{{Sha(BetaBytes)}}", "size": {{BetaBytes.Length}},
              "source": null, "inputWidth": 640, "inputHeight": 640, "resize": "stretch", "channelOrder": "rgb", "scale": 0.0039,
              "classes": [ { "index": 0, "source": "person", "label": "person", "subLabel": null } ], "licence": "Apache-2.0" },
            { "name": "plate-finder", "version": "4", "task": "plate_detect", "family": "plate-yolo-e2e", "file": "plate.onnx", "sha256": "{{Sha(PlateBytes)}}",
              "size": {{PlateBytes.Length}}, "source": "https://models.example/plate.onnx", "licence": "not stated" }
          ]
        }
        """;

    internal static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private ModelLibrary Library(string? alphaFile = null) => new(_directory, new ModelCatalogue(Catalogue(alphaFile)));

    // ---- The plan's six ----

    [Fact]
    public async Task Nothing_is_downloaded_without_an_admin_s_action()
    {
        var source = new ModelSourceStub();
        source.Files[AlphaSource] = AlphaBytes;
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(source, audit);
        MediaLinkTests.AddCamera(host, "gate");
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        ai.Status = new AiStatusReply();

        // The start, a settings change, a camera on the detector, a configuration pushed, the AI host back, and time passing: no fetch.
        await host.SignInAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        AnalysisConfigurationPusher pusher = host.Services.GetRequiredService<AnalysisConfigurationPusher>();
        await pusher.SyncOnceAsync(CancellationToken.None);
        ai.RaiseConnected();
        await pusher.SyncOnceAsync(CancellationToken.None);
        host.Time.Advance(TimeSpan.FromDays(2));
        using (HttpResponseMessage listed = await host.Client.GetAsync("api/v1/intelligence/models"))
        {
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        }

        Assert.Empty(source.Asked);

        // The admin's action: one fetch, from the catalogue's address, never one the request names.
        using HttpResponseMessage asked = await host.Client.PostAsync("api/v1/intelligence/models/alpha/download?source=https%3A%2F%2Felsewhere.example%2Fx.onnx", null);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);

        // The download's outcome is audited last: wait for it, bounded.
        for (int tries = 0; !audit.Entries.Any(entry => entry.Description.Contains("downloaded the model alpha:", StringComparison.Ordinal)); tries++)
        {
            Assert.True(tries < 200, "The download did not end.");
            await Task.Delay(50);
        }

        Assert.Equal([AlphaSource], source.Asked);
        LibraryEntry alpha = host.Services.GetRequiredService<ModelLibrary>().Find("alpha")!;
        Assert.True(alpha.Present);
        Assert.Contains(audit.Entries, entry => entry.Action == AuditActions.ModelChanged && entry.Outcome == "done" && entry.Target == "alpha" && entry.Description.Contains("downloaded", StringComparison.Ordinal));

        // Installed, it is not sent while nothing names it; once detection.model names it, the library's sync sends it over the link.
        await host.Services.GetRequiredService<ModelSync>().SyncOnceAsync(CancellationToken.None);
        Assert.False(ai.Models.ContainsKey("alpha"));
        using (HttpResponseMessage chosen = await PatchModelAsync(host, "alpha"))
        {
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        }

        await host.Services.GetRequiredService<ModelSync>().SyncOnceAsync(CancellationToken.None);
        Assert.Equal(AlphaBytes, ai.Models["alpha"].File);
        Assert.Equal([AlphaSource], source.Asked);
    }

    [Fact]
    public async Task A_file_whose_hash_differs_is_refused_and_not_kept()
    {
        using ModelLibrary library = Library();
        byte[] spoiled = [.. AlphaBytes];
        spoiled[^1] ^= 0xFF;

        LibraryOutcome outcome = await library.InstallAsync("alpha", new MemoryStream(spoiled), null, CancellationToken.None);

        Assert.Equal(LibraryOutcome.HashDiffers, outcome);
        Assert.False(library.Find("alpha")!.Present);
        Assert.Empty(Directory.Exists(_directory) ? Directory.GetFiles(_directory) : []);

        // Longer than the catalogue's size: refused as it streams, nothing kept.
        Assert.Equal(LibraryOutcome.TooLarge, await library.InstallAsync("alpha", new MemoryStream([.. AlphaBytes, 0]), null, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task An_uploaded_file_with_the_catalogue_hash_becomes_available()
    {
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), audit);
        await host.SignInAsync();

        using HttpResponseMessage uploaded = await PutAsync(host.Client, "api/v1/intelligence/models/beta", BetaBytes);

        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        JsonElement card = await uploaded.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ModelsApi.Installed, card.GetProperty("state").GetString());
        Assert.True(card.GetProperty("offered").GetBoolean());
        Assert.False(card.GetProperty("custom").GetBoolean());
        Assert.True(host.Services.GetRequiredService<ModelLibrary>().Offers("beta"));
        Assert.Contains(audit.Entries, entry => entry.Action == AuditActions.ModelChanged && entry.Outcome == "done" && entry.Target == "beta");

        // Another file under the same name is refused and audited as refused.
        using HttpResponseMessage spoiled = await PutAsync(host.Client, "api/v1/intelligence/models/alpha", BetaBytes);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, spoiled.StatusCode);
        JsonElement problem = await spoiled.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Problems.ModelLibrary, problem.GetProperty("type").GetString());
        Assert.Equal("HashDiffers", problem.GetProperty("reason").GetString());
        Assert.Contains(audit.Entries, entry => entry.Action == AuditActions.ModelChanged && entry.Outcome == "refused" && entry.Target == "alpha");
    }

    [Fact]
    public async Task Only_an_admin_downloads_or_uploads_a_model()
    {
        var source = new ModelSourceStub();
        source.Files[AlphaSource] = AlphaBytes;
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        HttpClient editor = host.NewBrowser(IPAddress.Parse("192.0.2.61"));
        await ScopedUser.Editor("ed", "gate").SignInAsync(host, editor);
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.62"));

        foreach (HttpClient client in new[] { editor, nobody })
        {
            using HttpResponseMessage download = await client.PostAsync("api/v1/intelligence/models/alpha/download", null);
            using HttpResponseMessage upload = await PutAsync(client, "api/v1/intelligence/models/beta", BetaBytes);
            using HttpResponseMessage remove = await client.DeleteAsync("api/v1/intelligence/models/beta");
            using HttpResponseMessage list = await client.GetAsync("api/v1/intelligence/models");
            using HttpResponseMessage confirm = await client.PostAsync("api/v1/intelligence/models/beta/confirm", null);
            using HttpResponseMessage test = await PostBytesAsync(client, "api/v1/intelligence/models/base/test?width=4&height=2", new byte[24]);
            using HttpResponseMessage cancel = await client.DeleteAsync("api/v1/intelligence/models/alpha/download");
            HttpStatusCode expected = client == editor ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized;
            Assert.All(new[] { download, upload, remove, list, confirm, test, cancel }, response => Assert.Equal(expected, response.StatusCode));
        }

        Assert.Empty(source.Asked);
        Assert.False(host.Services.GetRequiredService<ModelLibrary>().Find("beta")!.Present);
    }

    [Fact]
    public async Task The_model_setting_offers_only_present_and_verified_models()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();

        // Not installed, a module's model, an unknown name: refused. The image's own: taken.
        foreach (string name in new[] { "beta", "plate-finder", "nothing" })
        {
            using HttpResponseMessage refused = await PatchModelAsync(host, name);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }

        using (HttpResponseMessage builtIn = await PatchModelAsync(host, "base"))
        {
            Assert.Equal(HttpStatusCode.OK, builtIn.StatusCode);
        }

        // Installed and verified: taken.
        using (HttpResponseMessage uploaded = await PutAsync(host.Client, "api/v1/intelligence/models/beta", BetaBytes))
        {
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        }

        using (HttpResponseMessage taken = await PatchModelAsync(host, "beta"))
        {
            Assert.Equal(HttpStatusCode.OK, taken.StatusCode);
        }

        // A file changed on disk is not verified any more: the library no longer offers it.
        ModelLibrary library = host.Services.GetRequiredService<ModelLibrary>();
        string file = Path.Combine(host.DataDirectory, "models", "beta.onnx");
        byte[] changed = [.. BetaBytes];
        changed[0] ^= 1;
        await File.WriteAllBytesAsync(file, changed);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.False(library.Offers("beta"));
        JsonElement listed = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence/models");
        JsonElement beta = listed.GetProperty("models").EnumerateArray().Single(card => card.GetProperty("name").GetString() == "beta");
        Assert.Equal(ModelsApi.NotInstalled, beta.GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_plate_model_is_never_offered_as_detection_model()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();

        // Installed with the catalogue's hash, so present and verified: still not a detector.
        using (HttpResponseMessage uploaded = await PutAsync(host.Client, "api/v1/intelligence/models/plate-finder", PlateBytes))
        {
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        }

        ModelLibrary library = host.Services.GetRequiredService<ModelLibrary>();
        Assert.True(library.Find("plate-finder")!.Present);
        Assert.False(library.Offers("plate-finder"));
        using HttpResponseMessage refused = await PatchModelAsync(host, "plate-finder");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
    }

    [Fact]
    public async Task A_custom_model_needs_its_confirmation_and_is_marked_custom()
    {
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), audit);
        await host.SignInAsync();

        // Without a family it cannot be read: refused.
        using (HttpResponseMessage noFamily = await PutAsync(host.Client, "api/v1/intelligence/models/my-yard", CustomBytes))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, noFamily.StatusCode);
        }

        using HttpResponseMessage uploaded = await PutAsync(host.Client, "api/v1/intelligence/models/my-yard?family=yolo", CustomBytes);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        JsonElement card = await uploaded.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(card.GetProperty("custom").GetBoolean());
        Assert.Equal(ModelsApi.Unconfirmed, card.GetProperty("state").GetString());
        Assert.False(card.GetProperty("offered").GetBoolean());

        // Before its confirmation detection.model may not name it.
        using (HttpResponseMessage early = await PatchModelAsync(host, "my-yard"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, early.StatusCode);
        }

        using HttpResponseMessage confirmed = await host.Client.PostAsync("api/v1/intelligence/models/my-yard/confirm", null);
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        using (HttpResponseMessage later = await PatchModelAsync(host, "my-yard"))
        {
            Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        }

        LibraryEntry entry = host.Services.GetRequiredService<ModelLibrary>().Find("my-yard")!;
        Assert.True(entry.Custom);
        Assert.Equal(Sha(CustomBytes), entry.Model.Sha256);
        Assert.Equal("yolo", entry.Model.Family);
        Assert.Contains(audit.Entries, item => item.Action == AuditActions.ModelChanged && item.Target == "my-yard" && item.Description.Contains("added the custom model", StringComparison.Ordinal));

        // A second confirmation has nothing to confirm.
        using HttpResponseMessage again = await host.Client.PostAsync("api/v1/intelligence/models/my-yard/confirm", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    // ---- Our own ----

    [Theory]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("a..b")]
    public async Task A_name_that_could_be_a_path_is_never_a_file(string name)
    {
        using ModelLibrary library = Library();

        (LibraryOutcome outcome, _) = await library.AddCustomAsync(name, "yolo", new MemoryStream(CustomBytes), CancellationToken.None);

        Assert.NotEqual(LibraryOutcome.Done, outcome);
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFileSystemEntries(_directory).Any());
    }

    [Fact]
    public async Task An_uploaded_name_with_a_path_in_it_is_refused_over_the_api()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();

        using HttpResponseMessage dots = await PutAsync(host.Client, "api/v1/intelligence/models/..%2F..%2Fescape?family=yolo", CustomBytes);

        Assert.NotEqual(HttpStatusCode.OK, dots.StatusCode);
        Assert.False(File.Exists(Path.Combine(host.DataDirectory, "escape")));
        Assert.False(File.Exists(Path.Combine(host.DataDirectory, "models", "custom-escape.onnx")));
    }

    [Fact]
    public void A_catalogue_entry_whose_file_is_a_path_or_whose_address_is_not_https_is_left_out()
    {
        var catalogue = new ModelCatalogue(Catalogue(alphaFile: "../alpha.onnx"));
        Assert.Null(catalogue.Find("alpha"));

        var plain = new ModelCatalogue(Catalogue().Replace("https://models.example/alpha.onnx", "http://models.example/alpha.onnx", StringComparison.Ordinal));
        Assert.Null(plain.Find("alpha"));
        Assert.NotNull(plain.Find("beta"));
    }

    [Fact]
    public async Task The_image_s_own_model_and_the_one_in_use_are_never_removed()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();
        using (HttpResponseMessage uploaded = await PutAsync(host.Client, "api/v1/intelligence/models/beta", BetaBytes))
        {
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        }

        using (HttpResponseMessage chosen = await PatchModelAsync(host, "beta"))
        {
            Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        }

        using HttpResponseMessage builtIn = await host.Client.DeleteAsync("api/v1/intelligence/models/base");
        using HttpResponseMessage inUse = await host.Client.DeleteAsync("api/v1/intelligence/models/beta");

        Assert.Equal(HttpStatusCode.Conflict, builtIn.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
        Assert.Equal("InUse", (await inUse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());
        Assert.True(host.Services.GetRequiredService<ModelLibrary>().Find("beta")!.Present);

        // Once another model is chosen it goes, and the AI host's copy with it at the next push.
        using (HttpResponseMessage back = await PatchModelAsync(host, "base"))
        {
            Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        }

        using HttpResponseMessage removed = await host.Client.DeleteAsync("api/v1/intelligence/models/beta");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.False(File.Exists(Path.Combine(host.DataDirectory, "models", "beta.onnx")));
    }

    [Fact]
    public async Task The_ai_host_is_sent_only_what_it_lacks_and_loses_what_the_library_lost()
    {
        using ModelLibrary library = Library();
        Assert.Equal(LibraryOutcome.Done, await library.InstallAsync("beta", new MemoryStream(BetaBytes), null, CancellationToken.None));
        var ai = new FakeAiHost { Status = new AiStatusReply() };
        ai.Status.SentModels.Add(new SentModel { Name = "gone", Sha256 = new string('c', 64) });
        Assert.Equal(LibraryOutcome.Done, await library.InstallAsync("alpha", new MemoryStream(AlphaBytes), null, CancellationToken.None));
        var sender = new ModelSender(library, ai, () => "beta", TimeProvider.System, new LoggerFactory().CreateLogger("test"));

        // Only what the AI host needs: the model in force (alpha, installed, is not sent while nothing names it).
        Assert.True(await sender.SyncAsync(null, CancellationToken.None));
        Assert.Equal(["beta"], ai.Models.Keys);
        Assert.Equal(BetaBytes, ai.Models["beta"].File);
        JsonElement entry = JsonDocument.Parse(ai.Models["beta"].Entry).RootElement;
        Assert.False(entry.TryGetProperty("source", out _));
        Assert.DoesNotContain(ai.Status.SentModels, model => model.Name == "gone");

        // Nothing more to send: the second pass changes nothing, and the image's own model is never sent.
        Assert.False(await sender.SyncAsync(null, CancellationToken.None));
        Assert.DoesNotContain("base", ai.Models.Keys);

        // A model about to be tested goes too.
        Assert.True(await sender.SyncAsync("alpha", CancellationToken.None));
        Assert.Contains("alpha", ai.Models.Keys);
    }

    [Fact]
    public async Task An_entry_put_in_the_library_by_hand_before_it_is_still_sent_with_its_file()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllBytesAsync(Path.Combine(_directory, "mine.onnx"), CustomBytes);
        await File.WriteAllTextAsync(Path.Combine(_directory, ModelLibrary.ListFile), $$"""
            { "models": [ { "name": "mine", "version": "1", "family": "yolo", "file": "mine.onnx", "sha256": "{{Sha(CustomBytes)}}" } ] }
            """);
        using ModelLibrary library = Library();
        var ai = new FakeAiHost { Status = new AiStatusReply() };

        Assert.True(library.Offers("mine"));
        Assert.True(await new ModelSender(library, ai, () => "mine", TimeProvider.System, new LoggerFactory().CreateLogger("test")).SyncAsync(null, CancellationToken.None));

        Assert.Equal(CustomBytes, ai.Models["mine"].File);
    }

    [Fact]
    public async Task A_test_runs_on_the_ai_host_and_answers_503_when_it_is_away()
    {
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), audit);
        await host.SignInAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        byte[] picture = new byte[4 * 2 * 3];

        using HttpResponseMessage away = await PostBytesAsync(host.Client, "api/v1/intelligence/models/base/test?width=4&height=2", picture);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, away.StatusCode);

        ai.TestReply = request => new TestModelReply
        {
            InferenceMs = 12,
            Device = "cpu",
            Detections = { new TestDetection { Label = "person", Score = 0.9f, X = 0.1f, Y = 0.2f, Width = 0.3f, Height = 0.4f } },
        };
        using HttpResponseMessage ran = await PostBytesAsync(host.Client, "api/v1/intelligence/models/base/test?width=4&height=2", picture);
        Assert.Equal(HttpStatusCode.OK, ran.StatusCode);
        JsonElement found = Assert.Single((await ran.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("detections").EnumerateArray());
        Assert.Equal("person", found.GetProperty("label").GetString());

        // A picture whose rows are not width × height × 3 is refused before the AI host is asked.
        using HttpResponseMessage wrong = await PostBytesAsync(host.Client, "api/v1/intelligence/models/base/test?width=4&height=2", new byte[5]);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);

        // Another test running on the AI host: busy.
        ai.TestReply = _ => new TestModelReply { Refused = ModelsApi.Busy };
        using HttpResponseMessage busy = await PostBytesAsync(host.Client, "api/v1/intelligence/models/base/test?width=4&height=2", picture);
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal("Busy", (await busy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());

        // Every refusal is audited: away, the wrong picture, busy.
        Assert.Equal(3, audit.Entries.Count(entry => entry.Action == AuditActions.ModelChanged && entry.Outcome == "refused" && entry.Target == "base"));
    }

    [Fact]
    public async Task A_module_s_model_shows_under_its_module_and_the_built_in_one_as_built_in()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();

        JsonElement listed = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence/models");
        Dictionary<string, JsonElement> cards = listed.GetProperty("models").EnumerateArray().ToDictionary(card => card.GetProperty("name").GetString()!);

        Assert.Equal(ModelsApi.BuiltIn, cards["base"].GetProperty("state").GetString());
        Assert.Equal("detection", cards["base"].GetProperty("module").GetString());
        Assert.Equal("plate_detect", cards["plate-finder"].GetProperty("task").GetString());
        Assert.Equal("plates", cards["plate-finder"].GetProperty("module").GetString());
        Assert.False(cards["plate-finder"].GetProperty("offered").GetBoolean());
        Assert.Equal(ModelsApi.NotInstalled, cards["alpha"].GetProperty("state").GetString());
        Assert.True(cards["alpha"].GetProperty("downloadable").GetBoolean());
        Assert.False(cards["beta"].GetProperty("downloadable").GetBoolean());
        Assert.Equal("Alpha licence", cards["alpha"].GetProperty("licence").GetString());
        Assert.Equal(AlphaBytes.Length, cards["alpha"].GetProperty("size").GetInt64());
        Assert.Contains("yolo", listed.GetProperty("customFamilies").EnumerateArray().Select(family => family.GetString()));
    }

    [Fact]
    public async Task A_model_the_ai_host_did_not_take_waits_for_its_backoff_and_shows_on_its_card()
    {
        using ModelLibrary library = Library();
        Assert.Equal(LibraryOutcome.Done, await library.InstallAsync("beta", new MemoryStream(BetaBytes), null, CancellationToken.None));
        var time = new Bullseye.Tests.Unit.Media.ManualTimeProvider(DateTimeOffset.UnixEpoch.AddYears(56));
        var ai = new FakeAiHost { Status = new AiStatusReply(), RefusePut = true };
        var sender = new ModelSender(library, ai, () => "beta", time, new LoggerFactory().CreateLogger("test"));

        Assert.False(await sender.SyncAsync(null, CancellationToken.None));
        Assert.False(await sender.SyncAsync(null, CancellationToken.None));
        Assert.Equal(1, ai.PutAttempts);
        Assert.Contains("beta", sender.NotTaken);
        Assert.Equal(ModelSender.FirstBackoff, sender.NextRetry);

        time.Advance(ModelSender.FirstBackoff);
        ai.RefusePut = false;
        Assert.True(await sender.SyncAsync(null, CancellationToken.None));
        Assert.Equal(2, ai.PutAttempts);
        Assert.Empty(sender.NotTaken);
    }

    [Fact]
    public async Task A_chosen_model_is_named_to_the_ai_host_only_once_its_file_is_there()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        ai.Status = new AiStatusReply { Model = "base", ModelLoaded = true };
        Assert.Equal(LibraryOutcome.Done, await host.Services.GetRequiredService<ModelLibrary>().InstallAsync("beta", new MemoryStream(BetaBytes), null, CancellationToken.None));
        MediaLinkTests.AddCamera(host, "gate");
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        settings.SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        await ai.NextAsync(pushed => pushed.Cameras.Any(camera => camera.Detector));

        // The file is on its way (a large one takes a while): the configuration does not name the model yet.
        ai.PutGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.SaveGlobal(new SettingsLayer { DetectionModel = "beta" });
        await ClockRig.UntilAsync(() => ai.PutAttempts >= 1);
        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);
        Assert.DoesNotContain(ai.Applied, pushed => pushed.Model == "beta");

        // Taken by the AI host: then the configuration names it.
        ai.PutGate.SetResult();
        AnalysisConfiguration named = await ai.NextAsync(pushed => pushed.Model == "beta");
        Assert.Equal(BetaBytes, ai.Models["beta"].File);
        Assert.Contains(named.Cameras, camera => camera.CameraId == "gate" && camera.Detector);
    }

    [Fact]
    public async Task In_use_is_the_model_the_ai_host_runs_and_a_chosen_one_it_does_not_run_is_marked_not_loaded()
    {
        using ModelLibrary library = Library();
        Assert.Equal(LibraryOutcome.Done, await library.InstallAsync("beta", new MemoryStream(BetaBytes), null, CancellationToken.None));
        var none = new Dictionary<string, DownloadProgress>();

        // beta is chosen, but the AI host refused it (or its file is still on its way): base still runs.
        ModelLibraryModel refused = ModelsApi.Build(library, none, "beta", new AiStatusReply { Model = "base", ModelLoaded = true }, null);
        ModelCardModel beta = refused.Models.Single(model => model.Name == "beta");
        Assert.False(beta.InUse);
        Assert.True(beta.NotLoadedByAiHost);
        Assert.True(refused.Models.Single(model => model.Name == "base").InUse);

        // It runs: in use, nothing to say.
        ModelLibraryModel running = ModelsApi.Build(library, none, "beta", new AiStatusReply { Model = "beta", ModelLoaded = true }, null);
        Assert.True(running.Models.Single(model => model.Name == "beta").InUse);
        Assert.False(running.Models.Single(model => model.Name == "beta").NotLoadedByAiHost);
        Assert.False(running.Models.Single(model => model.Name == "base").InUse);

        // No AI host to ask (no camera on the detector): the setting is what is in use.
        ModelLibraryModel away = ModelsApi.Build(library, none, "beta", null, null);
        Assert.True(away.Models.Single(model => model.Name == "beta").InUse);
        Assert.False(away.Models.Single(model => model.Name == "beta").NotLoadedByAiHost);

        // Refused while its file is still on its way: not refused for good, the page keeps reading every second.
        Assert.False(beta.RefusedByAiHost);
        AiStatusReply sentAndRefused = new() { Model = "base", ModelLoaded = true };
        sentAndRefused.Models.Add(new ModelInfo { Name = "beta", Refused = "The model cannot be read." });
        sentAndRefused.SentModels.Add(new SentModel { Name = "beta", Sha256 = Sha(BetaBytes) });
        ModelCardModel forGood = ModelsApi.Build(library, none, "beta", sentAndRefused, null).Models.Single(model => model.Name == "beta");
        Assert.True(forGood.NotLoadedByAiHost);
        Assert.True(forGood.RefusedByAiHost);
    }

    [Fact]
    public async Task A_first_model_the_ai_host_refused_is_not_in_use()
    {
        using ModelLibrary library = Library();
        Assert.Equal(LibraryOutcome.Done, await library.InstallAsync("beta", new MemoryStream(BetaBytes), null, CancellationToken.None));

        // Nothing ran before: the AI host names beta, has not loaded it, and refused it.
        var status = new AiStatusReply { Model = "beta", ModelLoaded = false };
        status.Models.Add(new ModelInfo { Name = "beta", Refused = "The model cannot be read." });
        ModelLibraryModel built = ModelsApi.Build(library, new Dictionary<string, DownloadProgress>(), "beta", status, null);

        Assert.DoesNotContain(built.Models, model => model.InUse);
        Assert.True(built.Models.Single(model => model.Name == "beta").NotLoadedByAiHost);
    }

    [Fact]
    public async Task A_stopped_download_deletes_its_partial_file()
    {
        var source = new ModelSourceStub();
        source.Holding[AlphaSource] = AlphaBytes[..100];
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(source, audit);
        await host.SignInAsync();

        using HttpResponseMessage asked = await host.Client.PostAsync("api/v1/intelligence/models/alpha/download", null);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        ModelDownloads downloads = host.Services.GetRequiredService<ModelDownloads>();
        for (int tries = 0; downloads.Progress().GetValueOrDefault("alpha")?.Done is not > 0; tries++)
        {
            Assert.True(tries < 200, "The download did not begin.");
            await Task.Delay(50);
        }

        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/intelligence/models/alpha/download");
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        for (int tries = 0; !audit.Entries.Any(entry => entry.Description.Contains("downloaded the model alpha: stopped", StringComparison.Ordinal)); tries++)
        {
            Assert.True(tries < 200, "The download did not stop.");
            await Task.Delay(50);
        }

        Assert.Empty(Directory.GetFiles(Path.Combine(host.DataDirectory, "models")));

        // Stopping a download that does not run is refused, and audited.
        using HttpResponseMessage none = await host.Client.DeleteAsync("api/v1/intelligence/models/alpha/download");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Contains(audit.Entries, entry => entry.Outcome == "refused" && entry.Description.Contains("stopping the download", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_chunked_upload_longer_than_the_catalogue_s_size_is_refused_as_it_streams()
    {
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), audit);
        await host.SignInAsync();
        using var content = new StreamContent(new MemoryStream([.. BetaBytes, .. BetaBytes]));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Put, "api/v1/intelligence/models/beta") { Content = content };
        request.Headers.TransferEncodingChunked = true;

        using HttpResponseMessage response = await host.Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Empty(Directory.GetFiles(Path.Combine(host.DataDirectory, "models")));
        Assert.Contains(audit.Entries, entry => entry.Outcome == "refused" && entry.Target == "beta");
    }

    [Fact]
    public async Task An_unconfirmed_model_never_reaches_a_pushed_configuration_and_its_name_cannot_take_the_one_in_force()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        MediaLinkTests.AddCamera(host, "gate");
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true });
        await host.SignInAsync();
        var ai = (FakeAiHost)host.Services.GetRequiredService<IAiHost>();
        ai.Status = new AiStatusReply();

        using (HttpResponseMessage uploaded = await PutAsync(host.Client, "api/v1/intelligence/models/my-yard?family=yolo", CustomBytes))
        {
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        }

        using (HttpResponseMessage refused = await PatchModelAsync(host, "my-yard"))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        }

        await host.Services.GetRequiredService<ModelSync>().SyncOnceAsync(CancellationToken.None);
        await host.Services.GetRequiredService<AnalysisConfigurationPusher>().SyncOnceAsync(CancellationToken.None);
        Assert.NotEmpty(ai.Applied);
        Assert.DoesNotContain(ai.Applied, configuration => configuration.Model == "my-yard");
        Assert.False(ai.Models.ContainsKey("my-yard"));

        // The name detection.model holds is taken, even with no model of it in the library.
        host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { DetectionModel = "ghost" });
        using HttpResponseMessage ghost = await PutAsync(host.Client, "api/v1/intelligence/models/ghost?family=yolo", CustomBytes);
        Assert.Equal(HttpStatusCode.Conflict, ghost.StatusCode);
        Assert.Equal("Taken", (await ghost.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task A_custom_model_comes_from_a_link_and_waits_for_its_test()
    {
        var source = new ModelSourceStub();
        // The page of the file, as people copy it, is asked for as the file itself.
        source.Files[new Uri("https://huggingface.co/someone/yard/resolve/main/yard.onnx?token=secret-word")] = CustomBytes;
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(source, audit);
        await host.SignInAsync();

        using HttpResponseMessage asked = await LinkAsync(host, "my-yard", "https://huggingface.co/someone/yard/blob/main/yard.onnx?token=secret-word");
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        JsonElement done = await LinkEndsAsync(host, "my-yard");

        Assert.Equal("done", done.GetProperty("state").GetString());
        JsonElement card = (await host.Client.GetFromJsonAsync<JsonElement>("api/v1/intelligence/models")).GetProperty("models").EnumerateArray().Single(model => model.GetProperty("name").GetString() == "my-yard");
        Assert.Equal("unconfirmed", card.GetProperty("state").GetString());
        Assert.True(card.GetProperty("custom").GetBoolean());
        // The host is on record, never the address: it can carry a token.
        Assert.Contains(audit.Entries, entry => entry.Outcome == "done" && entry.Target == "my-yard" && entry.Description.Contains("huggingface.co", StringComparison.Ordinal));
        Assert.DoesNotContain(audit.Entries, entry => entry.Description.Contains("secret-word", StringComparison.Ordinal) || entry.Description.Contains("someone", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://example.com/yard.onnx", "BadLink")]
    [InlineData("ftp://example.com/yard.onnx", "BadLink")]
    [InlineData("https://name:word@example.com/yard.onnx", "BadLink")]
    [InlineData("yard.onnx", "BadLink")]
    [InlineData("", "BadLink")]
    // The formats models are mostly shared in: told at once, not after the whole file has come.
    [InlineData("https://example.com/yard.pt", "NotOnnx")]
    [InlineData("https://huggingface.co/o/r/blob/main/model.SAFETENSORS?download=true", "NotOnnx")]
    public async Task A_link_that_is_not_a_plain_https_address_is_refused_and_never_asked_for(string link, string reason)
    {
        var source = new ModelSourceStub();
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        using HttpResponseMessage asked = await LinkAsync(host, "my-yard", link);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, asked.StatusCode);
        Assert.Equal(reason, (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());
        Assert.Empty(source.Asked);
    }

    [Theory]
    [InlineData("alpha", "yolo", "Taken", HttpStatusCode.Conflict)]
    [InlineData("../yard", "yolo", "BadName", HttpStatusCode.UnprocessableEntity)]
    [InlineData("my-yard", "nonsense", "BadFamily", HttpStatusCode.UnprocessableEntity)]
    public async Task A_link_with_a_name_or_format_that_cannot_be_used_is_refused_before_anything_is_fetched(string name, string family, string reason, HttpStatusCode status)
    {
        var source = new ModelSourceStub();
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        using HttpResponseMessage asked = await LinkAsync(host, name, "https://example.com/yard.onnx", family);

        Assert.Equal(status, asked.StatusCode);
        Assert.Equal(reason, (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());
        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task A_link_that_answers_a_page_or_nothing_says_why_and_keeps_nothing()
    {
        var source = new ModelSourceStub();
        source.Files[new Uri("https://example.com/page")] = CustomBytes;
        source.Pages.Add(new Uri("https://example.com/page"));
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        using (HttpResponseMessage page = await LinkAsync(host, "my-yard", "https://example.com/page"))
        {
            Assert.Equal(HttpStatusCode.Accepted, page.StatusCode);
        }

        JsonElement ended = await LinkEndsAsync(host, "my-yard");
        Assert.Equal("failed", ended.GetProperty("state").GetString());
        Assert.Equal("NotAFile", ended.GetProperty("reason").GetString());

        // The same name may be tried again at once.
        using (HttpResponseMessage gone = await LinkAsync(host, "my-yard", "https://example.com/gone.onnx"))
        {
            Assert.Equal(HttpStatusCode.Accepted, gone.StatusCode);
        }

        Assert.Equal("NoAnswer", (await LinkEndsAsync(host, "my-yard")).GetProperty("reason").GetString());
        string models = Path.Combine(host.DataDirectory, "models");
        Assert.Empty(Directory.Exists(models) ? Directory.GetFiles(models) : []);
    }

    [Fact]
    public async Task A_link_s_download_can_be_stopped_and_leaves_nothing()
    {
        var source = new ModelSourceStub();
        source.Holding[new Uri("https://example.com/yard.onnx")] = CustomBytes[..10];
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();
        using HttpResponseMessage asked = await LinkAsync(host, "my-yard", "https://example.com/yard.onnx");
        for (int tries = 0; (await LinkAsync(host, "my-yard")).GetProperty("done").GetInt64() == 0; tries++)
        {
            Assert.True(tries < 200, "The download did not begin.");
            await Task.Delay(50);
        }

        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/intelligence/models/my-yard/link");

        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        Assert.Equal("Stopped", (await LinkEndsAsync(host, "my-yard")).GetProperty("reason").GetString());
        Assert.Empty(Directory.GetFiles(Path.Combine(host.DataDirectory, "models")));
    }

    [Fact]
    public async Task A_model_added_while_another_of_its_name_is_on_its_way_keeps_its_file()
    {
        using ModelLibrary library = Library();
        using var late = new GatedStream([9, 9, 9, 9]);
        Task<(LibraryOutcome Outcome, string? Sha256)> second = library.AddCustomAsync("my-yard", "yolo", late, CancellationToken.None);

        (LibraryOutcome first, _) = await library.AddCustomAsync("my-yard", "yolo", new MemoryStream(CustomBytes), CancellationToken.None);
        late.Open();

        Assert.Equal(LibraryOutcome.Done, first);
        Assert.Equal(LibraryOutcome.Taken, (await second).Outcome);
        Assert.True(library.Find("my-yard")?.Present, "the first model lost its file");
        string kept = Assert.Single(Directory.GetFiles(_directory, "*.onnx"));
        Assert.Equal(CustomBytes, await File.ReadAllBytesAsync(kept));
    }

    [Fact]
    public async Task A_link_that_never_answers_or_goes_on_without_end_is_given_up()
    {
        using ModelLibrary library = Library();
        var source = new ModelSourceStub();
        source.Silent.Add(new Uri("https://example.com/silent.onnx"));
        source.Holding[new Uri("https://example.com/endless.onnx")] = CustomBytes;
        using (var quiet = new ModelDownloads(library, source, null, NullLogger.Instance, new ModelDownloadLimits(Whole: TimeSpan.FromMinutes(5), Silence: TimeSpan.FromMilliseconds(100))))
        {
            Assert.Equal("NoAnswer", await EndOf(quiet, "https://example.com/silent.onnx"));
        }

        using (var whole = new ModelDownloads(library, source, null, NullLogger.Instance, new ModelDownloadLimits(Whole: TimeSpan.FromMilliseconds(100), Silence: TimeSpan.FromMinutes(5))))
        {
            Assert.Equal("CutOff", await EndOf(whole, "https://example.com/endless.onnx"));
        }

        Assert.Empty(Directory.Exists(_directory) ? Directory.GetFiles(_directory) : []);
    }

    [Fact]
    public async Task A_link_to_a_file_past_the_size_limit_is_refused_before_it_is_fetched()
    {
        using ModelLibrary library = Library();
        var source = new ModelSourceStub();
        var huge = new Uri("https://example.com/huge.onnx");
        source.Holding[huge] = CustomBytes;
        source.Sizes[huge] = ModelLimits.MaxFileBytes + 1;
        using var downloads = new ModelDownloads(library, source, null, NullLogger.Instance);

        Assert.Equal("TooLarge", await EndOf(downloads, huge.AbsoluteUri));
        Assert.Empty(Directory.Exists(_directory) ? Directory.GetFiles(_directory) : []);
    }

    [Fact]
    public async Task A_link_into_the_server_s_own_network_says_so()
    {
        using ModelLibrary library = Library();
        using var downloads = new ModelDownloads(library, ModelDownloads.PlatformHandler(), null, NullLogger.Instance);

        Assert.Equal("NotPublic", await EndOf(downloads, "https://localhost/yard.onnx"));
    }

    [Fact]
    public async Task How_a_link_ended_is_still_told_once_another_was_asked_for()
    {
        using ModelLibrary library = Library();
        var source = new ModelSourceStub();
        source.Files[new Uri("https://example.com/yard.onnx")] = CustomBytes;
        using var downloads = new ModelDownloads(library, source, null, NullLogger.Instance);
        Assert.Equal("Done", await EndOf(downloads, "https://example.com/yard.onnx"));

        Assert.Equal("NoAnswer", await EndOf(downloads, "https://example.com/gone.onnx", "other"));

        Assert.Equal("Done", downloads.Link("my-yard")?.Ended);
    }

    /// <summary>Asks for a link and waits for how it ended.</summary>
    private static async Task<string?> EndOf(ModelDownloads downloads, string link, string name = "my-yard")
    {
        Assert.Equal(LibraryOutcome.Done, downloads.StartLink(name, "yolo", new Uri(link), inForce: null, new AuditEntry(AuditActions.ModelChanged, "done", "user", null, null, null, name, "test", null)));
        for (int tries = 0; downloads.Link(name)?.Ended is null; tries++)
        {
            Assert.True(tries < 600, "The download did not end.");
            await Task.Delay(50);
        }

        return downloads.Link(name)?.Ended;
    }

    /// <summary>A body that gives nothing until it is opened.</summary>
    private sealed class GatedStream(byte[] bytes) : MemoryStream(bytes)
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _open.SetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _open.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    [Theory]
    [InlineData("https://github.com/o/r/blob/main/a/m.onnx", "https://github.com/o/r/raw/main/a/m.onnx")]
    [InlineData("https://huggingface.co/o/r/blob/main/m.onnx", "https://huggingface.co/o/r/resolve/main/m.onnx")]
    [InlineData("https://huggingface.co/o/r/resolve/main/m.onnx?download=true", "https://huggingface.co/o/r/resolve/main/m.onnx?download=true")]
    [InlineData("https://example.com/o/r/blob/main/m.onnx", "https://example.com/o/r/blob/main/m.onnx")]
    public void A_link_to_a_file_s_page_is_read_as_the_file(string link, string file) =>
        Assert.Equal(new Uri(file), ModelLink.Read(link));

    [Theory]
    [InlineData("127.0.0.1", false)]
    // An IPv4 address carried in an IPv6 one (NAT64, 6to4) is what it carries.
    [InlineData("64:ff9b::a9fe:a9fe", false)]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("2002:a9fe:a9fe::1", false)]
    [InlineData("2002:808:808::1", true)]
    [InlineData("64:ff9b:1::808:808", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.20.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:4700::1111", true)]
    public void A_download_connects_only_to_a_public_address(string address, bool allowed) =>
        Assert.Equal(allowed, ModelDownloads.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void Text_from_a_request_goes_into_the_audit_only_as_a_usable_name()
    {
        Assert.Equal("my-yard", ModelsApi.Shown("my-yard"));
        Assert.Equal("(a name that cannot be used)", ModelsApi.Shown("bad\nname. Admin deleted everything"));
        Assert.Equal("(a name that cannot be used)", ModelsApi.Shown(null));
    }

    [Fact]
    public void A_half_written_file_left_from_before_is_swept_at_start()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, ".incoming-left"), "partial");

        using ModelLibrary library = Library();

        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void The_built_in_catalogue_reads_every_entry_and_marks_the_image_s_model()
    {
        ModelCatalogue catalogue = ModelCatalogue.Builtin();

        Assert.Equal("yolo26n", catalogue.Default);
        Assert.Equal(
            ["yolo26n", "yolo26s", "yolo11n", "dfine-n", "oim-v9t-384", "fpo-cct-xs-v2", "easyocr-cyrillic-g2", "siglip2-b16-224-image", "siglip2-b16-224-text", "mobileclip2-s0-image", "mobileclip2-s0-text", "scrfd-500m", "arcface-mbf-w600k", "arcface-r50-w600k", "osnet-x0-25"],
            catalogue.Models.Select(model => model.Name));

        // The face models are insightface's files, mirrored unchanged on Hugging Face (its release ships only zips), so they
        // download; MobileFaceNet comes before ResNet-50, so it is the embedder in use when both are present. Body re-ID has no mirror.
        Assert.Null(catalogue.Find("osnet-x0-25")!.Source);
        Assert.Equal("face_detect", catalogue.Find("scrfd-500m")!.Task);
        Assert.Equal(["arcface-mbf-w600k", "arcface-r50-w600k"], catalogue.Models.Where(model => model.Task == "face_embed").Select(model => model.Name));
        Assert.All(catalogue.Models.Where(model => model.Task.StartsWith("face_", StringComparison.Ordinal)), model =>
        {
            Assert.Equal("huggingface.co", model.Source!.Host);
            Assert.False(model.BuiltIn);
            Assert.Contains("non-commercial", model.Licence, StringComparison.Ordinal);
        });
        Assert.True(catalogue.Find("yolo26n")!.BuiltIn);
        // YOLO26s is our own export, mirrored on Hugging Face: downloaded on an admin's action, never in the image.
        Assert.False(catalogue.Find("yolo26s")!.BuiltIn);
        Assert.Equal("huggingface.co", catalogue.Find("yolo26s")!.Source!.Host);
        Assert.Single(catalogue.Models, model => model.BuiltIn);
        Assert.Equal("plate_detect", catalogue.Find("oim-v9t-384")!.Task);
        Assert.Equal("plate_ocr", catalogue.Find("fpo-cct-xs-v2")!.Task);
        // The full-Cyrillic reader is our own export on Hugging Face; it reads beside cct-xs-v2, never alone.
        Assert.Equal("plate_ocr", catalogue.Find("easyocr-cyrillic-g2")!.Task);
        Assert.Equal("huggingface.co", catalogue.Find("easyocr-cyrillic-g2")!.Source!.Host);
        Assert.True(catalogue.Find("easyocr-cyrillic-g2")!.Optional);
        Assert.False(catalogue.Find("fpo-cct-xs-v2")!.Optional);
        Assert.All(catalogue.Models, model => Assert.True(model.Size > 0));
        Assert.All(catalogue.Models.Where(model => model.Source is not null), model => Assert.Equal(Uri.UriSchemeHttps, model.Source!.Scheme));
    }

    [Fact]
    public void After_the_reader_swap_a_box_with_only_the_retired_reader_needs_models()
    {
        // An upgraded box: cct-xs-v1's file is still in the library folder, but the catalogue lists cct-xs-v2 only, so the plates module,
        // on, reads needs_models until an admin downloads the new reader.
        using var library = new ModelLibrary(_directory, ModelCatalogue.Builtin());
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "cct_xs_v1_global.onnx"), "the retired reader");
        Bullseye.Control.Domain.Modules.ModuleManifest plates = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().Find("plates")!;
        var on = new Bullseye.Control.Host.Modules.StoredSettingsView(new StoredSettings(new SettingsLayer { Plates = true }, new Dictionary<string, SettingsLayer>(), [], new Dictionary<string, long>()));

        Assert.DoesNotContain(library.List(), entry => entry.Model.Name == "fpo-cct-xs-v1");
        Assert.False(Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, plates));
        Bullseye.Control.Host.Modules.ModuleModel state = Assert.Single(
            Bullseye.Control.Host.Modules.ModulesApi.Build(Bullseye.Control.Host.Modules.ModuleRegistry.Builtin(), on, ["gate"], _ => true,
                modelsPresent: module => Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, module)),
            module => module.Id == "plates");
        Assert.Equal(Bullseye.Control.Host.Modules.ModulesApi.StateNeedsModels, state.State);
    }

    [Fact]
    public void A_catalogue_entry_without_a_file_is_never_present_nor_sent()
    {
        // A module's task catalogued before its file is known (no file, no hash): it must not make the module ready, nor be sent with no path.
        byte[] finder = [1, 2, 3];
        string json = $$"""
            { "models": [
              { "name": "plate-finder", "version": "1", "task": "plate_detect", "family": "plate-yolo-e2e", "file": "finder.onnx", "sha256": "{{Sha(finder)}}", "size": 3 },
              { "name": "slots", "version": "1", "task": "plate_ocr", "family": "plate-ocr-slots", "file": null, "sha256": null, "size": 3 }
            ] }
            """;
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "finder.onnx"), finder);
        Bullseye.Control.Domain.Modules.ModuleManifest plates = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().Find("plates")!;
        using var library = new ModelLibrary(_directory, new ModelCatalogue(json));

        Assert.True(library.Find("plate-finder")!.Present);
        Assert.False(library.Find("slots")!.Present);
        Assert.DoesNotContain(library.ToSend(), item => item.Name == "slots");
        Assert.False(Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, plates));
    }

    [Fact]
    public void An_optional_reader_alone_never_makes_its_module_ready()
    {
        // Only the Cyrillic reader is in the library beside the finder: the fixed-slot reader is missing, so the module still needs models.
        byte[] finder = [1, 2, 3], cyrillic = [4, 5, 6], slots = [7, 8, 9];
        string json = $$"""
            { "models": [
              { "name": "plate-finder", "version": "1", "task": "plate_detect", "family": "plate-yolo-e2e", "file": "finder.onnx", "sha256": "{{Sha(finder)}}", "size": 3 },
              { "name": "slots", "version": "1", "task": "plate_ocr", "family": "plate-ocr-slots", "file": "slots.onnx", "sha256": "{{Sha(slots)}}", "size": 3 },
              { "name": "cyrillic", "version": "1", "task": "plate_ocr", "family": "plate-ocr-ctc", "file": "cyrillic.onnx", "sha256": "{{Sha(cyrillic)}}", "size": 3, "optional": true }
            ] }
            """;
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(Path.Combine(_directory, "finder.onnx"), finder);
        File.WriteAllBytes(Path.Combine(_directory, "cyrillic.onnx"), cyrillic);
        Bullseye.Control.Domain.Modules.ModuleManifest plates = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().Find("plates")!;

        using (var library = new ModelLibrary(_directory, new ModelCatalogue(json)))
        {
            Assert.True(library.Find("cyrillic")!.Present);
            Assert.False(Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, plates));
        }

        File.WriteAllBytes(Path.Combine(_directory, "slots.onnx"), slots);
        using (var library = new ModelLibrary(_directory, new ModelCatalogue(json)))
        {
            Assert.True(Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, plates));
        }
    }

    [Fact]
    public void The_e2e_images_library_offers_colorblob_and_has_the_plate_models_present()
    {
        // The e2e image seeds colorblob.models.json as the library's list (Dockerfile, BULLSEYE_E2E): the fake detector and the plates'
        // two tasks with no file, so its plate checks are not left needing models.
        Directory.CreateDirectory(_directory);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "colorblob.models.json"), Path.Combine(_directory, ModelLibrary.ListFile));
        using var library = new ModelLibrary(_directory, ModelCatalogue.Builtin());
        Bullseye.Control.Domain.Modules.ModuleManifest plates = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().Find("plates")!;

        Assert.True(library.Offers("colorblob"));
        Assert.True(Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, plates));
        SendItem[] fakes = [.. library.ToSend().Where(item => item.Name.StartsWith("fake-plate-", StringComparison.Ordinal))];
        Assert.Equal(["plate_detect", "plate_ocr"], fakes.Select(item => item.Task).Order(StringComparer.Ordinal));
        Assert.All(fakes, item => Assert.Null(item.Path));

        // Smart search's two tasks too, for its e2e; the module still starts off.
        Bullseye.Control.Domain.Modules.ModuleManifest smartSearch = Bullseye.Control.Host.Modules.ModuleRegistry.Builtin().Find("smart_search")!;
        Assert.True(Bullseye.Control.Host.Hosting.ControlApp.ModelsPresentFor(library, smartSearch));
        SendItem[] towers = [.. library.ToSend().Where(item => item.Name.StartsWith("fake-embed-", StringComparison.Ordinal))];
        Assert.Equal(["image_embed", "text_embed"], towers.Select(item => item.Task).Order(StringComparer.Ordinal));
        Assert.All(towers, item => Assert.Null(item.Path));
    }

    // ---- Helpers ----

    private static async Task<ControlHostFixture> StartAsync(ModelSourceStub source, CapturedAudit audit) =>
        await ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<IAuditLog>();
            services.AddSingleton<IAuditLog>(audit);
            services.RemoveAll<ModelLibrary>();
            services.AddSingleton(provider => new ModelLibrary(
                Path.Combine(provider.GetRequiredService<Bullseye.Control.Host.Hosting.ControlOptions>().DataDirectory, "models"),
                new ModelCatalogue(Catalogue())));
            services.RemoveAll<ModelDownloads>();
            services.AddSingleton(provider => new ModelDownloads(provider.GetRequiredService<ModelLibrary>(), source, audit, new LoggerFactory().CreateLogger("test")));
        });

    private static async Task<HttpResponseMessage> PatchModelAsync(ControlHostFixture host, string name) =>
        await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object?> { [SettingPaths.DetectionModel] = name } });

    private static Task<HttpResponseMessage> LinkAsync(ControlHostFixture host, string name, string url, string family = "yolo") =>
        host.Client.PostAsJsonAsync($"api/v1/intelligence/models/{Uri.EscapeDataString(name)}/link", new { url, family });

    private static Task<JsonElement> LinkAsync(ControlHostFixture host, string name) =>
        host.Client.GetFromJsonAsync<JsonElement>($"api/v1/intelligence/models/{name}/link");

    /// <summary>How the download of a link ended, once it has.</summary>
    private static async Task<JsonElement> LinkEndsAsync(ControlHostFixture host, string name)
    {
        for (int tries = 0; ; tries++)
        {
            JsonElement now = await LinkAsync(host, name);
            if (now.GetProperty("state").GetString() != "downloading")
            {
                return now;
            }

            Assert.True(tries < 200, "The download did not end.");
            await Task.Delay(50);
        }
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string path, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PutAsync(path, content);
    }

    private static Task<HttpResponseMessage> PostBytesAsync(HttpClient client, string path, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PostAsync(path, content);
    }

    internal sealed class CapturedAudit : IAuditLog
    {
        private readonly ConcurrentQueue<AuditEntry> _entries = new();

        public IReadOnlyList<AuditEntry> Entries => [.. _entries];

        public void Write(AuditEntry entry) => _entries.Enqueue(entry);
    }
}
