using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using static Bullseye.Tests.Unit.ControlHost.ModelLibraryTests;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>What a module still has to download, said before it is switched on, and its download as one: started, followed and stopped.</summary>
public sealed class ModuleModelDownloadTests
{
    private static readonly byte[] Finder = Bytes(300, 1);
    private static readonly byte[] Reader = Bytes(200, 2);
    private static readonly byte[] Cyrillic = Bytes(900, 3);
    private static readonly byte[] BigImage = Bytes(4000, 4);
    private static readonly byte[] BigText = Bytes(5000, 5);
    private static readonly byte[] SmallImage = Bytes(400, 6);
    private static readonly byte[] SmallText = Bytes(500, 7);

    [Fact]
    public async Task A_module_that_is_off_says_what_switching_it_on_would_download_and_downloads_nothing()
    {
        var source = new ModelSourceStub();
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        // The finder and the reader: never the optional reader of another script.
        JsonElement plates = await ModuleAsync(host, "plates");
        Assert.Equal("off", plates.GetProperty("state").GetString());
        JsonElement download = plates.GetProperty("modelDownload");
        Assert.Equal(Finder.Length + Reader.Length, download.GetProperty("size").GetInt64());
        Assert.Equal(2, download.GetProperty("models").GetInt32());
        Assert.False(download.GetProperty("running").GetBoolean());

        // One set, the library's first, not every model of its tasks.
        Assert.Equal(BigImage.Length + BigText.Length, SizeOf(await ModuleAsync(host, "smart_search")));

        // Switched on, still nothing: the settings API starts no download.
        using HttpResponseMessage on = await host.Client.PatchAsJsonAsync(
            "api/v1/settings", new { values = new Dictionary<string, object?> { ["analysis.plates"] = true } });
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal("needs_models", (await ModuleAsync(host, "plates")).GetProperty("state").GetString());
        Assert.Empty(host.Services.GetRequiredService<ModelDownloads>().Progress());
        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task The_set_the_admin_chose_is_the_one_a_module_would_download()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();
        using HttpResponseMessage chosen = await host.Client.PatchAsJsonAsync(
            "api/v1/settings", new { values = new Dictionary<string, object?> { [SettingPaths.SmartSearchModel] = "small" } });
        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);

        Assert.Equal(SmallImage.Length + SmallText.Length, SizeOf(await ModuleAsync(host, "smart_search")));
    }

    [Fact]
    public async Task A_set_already_half_installed_is_the_one_completed()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit());
        await host.SignInAsync();
        ModelLibrary library = host.Services.GetRequiredService<ModelLibrary>();
        Assert.Equal(LibraryOutcome.Done, await library.InstallAsync("small-image", new MemoryStream(SmallImage), null, CancellationToken.None));

        Assert.Equal(SmallText.Length, SizeOf(await ModuleAsync(host, "smart_search")));
    }

    [Fact]
    public async Task A_module_whose_model_has_no_address_offers_no_download()
    {
        await using ControlHostFixture host = await StartAsync(new ModelSourceStub(), new CapturedAudit(), readerSource: false);
        await host.SignInAsync();

        Assert.Equal(JsonValueKind.Null, (await ModuleAsync(host, "plates")).GetProperty("modelDownload").ValueKind);
        using HttpResponseMessage asked = await AskAsync(host, Finder.Length + Reader.Length);
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
    }

    [Fact]
    public async Task One_request_downloads_all_a_module_needs_and_it_is_ready()
    {
        var source = new ModelSourceStub();
        source.Files[Address("finder")] = Finder;
        source.Files[Address("reader")] = Reader;
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(source, audit);
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { Plates = true }).IsSaved);
        await host.SignInAsync();

        using HttpResponseMessage asked = await AskAsync(host, Finder.Length + Reader.Length);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);

        JsonElement plates = await UntilAsync(host, "plates", module => module.GetProperty("state").GetString() == "on");
        Assert.Equal(JsonValueKind.Null, plates.GetProperty("modelDownload").ValueKind);
        Assert.Equal([Address("finder"), Address("reader")], source.Asked.OrderBy(uri => uri.ToString(), StringComparer.Ordinal));
        Assert.Contains(audit.Entries, entry => entry.Action == AuditActions.ModelChanged && entry.Description.Contains("Licence plates", StringComparison.Ordinal));

        // Nothing left: asked again it fetches nothing.
        using HttpResponseMessage again = await AskAsync(host, Finder.Length + Reader.Length);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(2, source.Asked.Count);
    }

    [Fact]
    public async Task Its_progress_never_goes_back_when_one_of_its_models_is_done()
    {
        var source = new ModelSourceStub();
        source.Files[Address("finder")] = Finder;
        source.Holding[Address("reader")] = Reader[..50];
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        using HttpResponseMessage asked = await AskAsync(host, Finder.Length + Reader.Length);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);

        // The finder is installed and the reader is 50 bytes in: the whole is still both.
        JsonElement plates = await UntilAsync(host, "plates", module => DoneOf(module) == Finder.Length + 50);
        Assert.True(plates.GetProperty("modelDownload").GetProperty("running").GetBoolean());
        Assert.Equal(Finder.Length + Reader.Length, SizeOf(plates));

        // Stopped: what came stays, what did not is offered again, and that is no failure.
        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/modules/plates/models");
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        plates = await UntilAsync(host, "plates", module => !module.GetProperty("modelDownload").GetProperty("running").GetBoolean());
        Assert.Equal(Reader.Length, SizeOf(plates));
        Assert.Equal(JsonValueKind.Null, plates.GetProperty("modelDownload").GetProperty("failed").ValueKind);
        using HttpResponseMessage none = await host.Client.DeleteAsync("api/v1/modules/plates/models");
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    [Fact]
    public async Task A_download_that_failed_says_why_until_it_is_asked_for_again()
    {
        var source = new ModelSourceStub();
        source.Files[Address("finder")] = Finder;
        source.Files[Address("reader")] = Bytes(Reader.Length, 99);
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        using HttpResponseMessage asked = await AskAsync(host, Finder.Length + Reader.Length);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        JsonElement plates = await UntilAsync(host, "plates", module =>
            module.GetProperty("modelDownload") is { ValueKind: JsonValueKind.Object } now && now.GetProperty("failed").ValueKind == JsonValueKind.String
            && SizeOf(module) == Reader.Length);
        Assert.Equal("HashDiffers", plates.GetProperty("modelDownload").GetProperty("failed").GetString());

        source.Files[Address("reader")] = Reader;
        using HttpResponseMessage again = await AskAsync(host, Reader.Length);
        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        await UntilAsync(host, "plates", module => module.GetProperty("modelDownload").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task Models_that_do_not_fit_the_disk_together_are_not_begun()
    {
        var source = new ModelSourceStub();
        source.Files[Address("finder")] = Finder;
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit(), hasRoom: bytes => bytes < Finder.Length + Reader.Length);
        await host.SignInAsync();

        using HttpResponseMessage asked = await AskAsync(host, Finder.Length + Reader.Length);

        Assert.Equal(HttpStatusCode.InsufficientStorage, asked.StatusCode);
        Assert.Empty(source.Asked);
        Assert.Equal("NoSpace", (await ModuleAsync(host, "plates")).GetProperty("modelDownload").GetProperty("failed").GetString());
    }

    [Fact]
    public async Task Only_an_admin_downloads_a_module_s_models()
    {
        var source = new ModelSourceStub();
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        MediaLinkTests.AddCamera(host, "gate");
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.64"));
        await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage asked = await viewer.PostAsync("api/v1/modules/plates/models?size=500", null);
        using HttpResponseMessage stopped = await viewer.DeleteAsync("api/v1/modules/plates/models");

        Assert.Equal(HttpStatusCode.Forbidden, asked.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, stopped.StatusCode);
        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task A_download_of_another_size_than_the_admin_was_shown_is_refused()
    {
        var source = new ModelSourceStub();
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        using HttpResponseMessage asked = await AskAsync(host, Reader.Length);

        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        Assert.Equal("SizeChanged", (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reason").GetString());
        using HttpResponseMessage unnamed = await host.Client.PostAsync("api/v1/modules/plates/models", null);
        Assert.Equal(HttpStatusCode.BadRequest, unnamed.StatusCode);
        Assert.Empty(source.Asked);
    }

    [Fact]
    public async Task While_only_one_of_its_models_comes_the_rest_is_still_offered()
    {
        var source = new ModelSourceStub();
        source.Holding[Address("finder")] = Finder[..50];
        source.Holding[Address("reader")] = Reader[..50];
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();

        // The finder alone, from the model library.
        using HttpResponseMessage one = await host.Client.PostAsync("api/v1/intelligence/models/finder/download", null);
        Assert.Equal(HttpStatusCode.Accepted, one.StatusCode);
        JsonElement plates = await ModuleAsync(host, "plates");
        Assert.False(plates.GetProperty("modelDownload").GetProperty("running").GetBoolean());
        Assert.Equal(Reader.Length, SizeOf(plates));
        Assert.Equal(1, plates.GetProperty("modelDownload").GetProperty("models").GetInt32());

        // The rest asked for: now the whole comes.
        using HttpResponseMessage rest = await AskAsync(host, Reader.Length);
        Assert.Equal(HttpStatusCode.Accepted, rest.StatusCode);
        plates = await UntilAsync(host, "plates", module => DoneOf(module) == 100);
        Assert.True(plates.GetProperty("modelDownload").GetProperty("running").GetBoolean());
        Assert.Equal(Finder.Length + Reader.Length, SizeOf(plates));
        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/modules/plates/models");
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
    }

    [Fact]
    public async Task A_model_that_failed_is_offered_again_while_the_other_still_comes()
    {
        var source = new ModelSourceStub();
        source.Files[Address("finder")] = Bytes(Finder.Length, 99);
        source.Holding[Address("reader")] = Reader[..50];
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();
        using HttpResponseMessage asked = await AskAsync(host, Finder.Length + Reader.Length);
        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);

        JsonElement plates = await UntilAsync(host, "plates", module => !module.GetProperty("modelDownload").GetProperty("running").GetBoolean());

        Assert.Equal(Finder.Length, SizeOf(plates));
        Assert.Equal("HashDiffers", plates.GetProperty("modelDownload").GetProperty("failed").GetString());
        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/modules/plates/models");
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
    }

    [Fact]
    public async Task Asking_for_what_already_comes_is_no_refusal()
    {
        var source = new ModelSourceStub();
        source.Holding[Address("finder")] = Finder[..50];
        source.Holding[Address("reader")] = Reader[..50];
        var audit = new CapturedAudit();
        await using ControlHostFixture host = await StartAsync(source, audit);
        await host.SignInAsync();
        using HttpResponseMessage first = await AskAsync(host, Finder.Length + Reader.Length);

        using HttpResponseMessage second = await AskAsync(host, Finder.Length + Reader.Length);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.DoesNotContain(audit.Entries, entry => entry.Description.Contains("refused", StringComparison.Ordinal));
        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/modules/plates/models");
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
    }

    [Fact]
    public async Task A_set_being_downloaded_is_the_one_followed_not_another_one_offered()
    {
        var source = new ModelSourceStub();
        source.Holding[Address("small-image")] = SmallImage[..10];
        source.Holding[Address("small-text")] = SmallText[..10];
        await using ControlHostFixture host = await StartAsync(source, new CapturedAudit());
        await host.SignInAsync();
        foreach (string name in new[] { "small-image", "small-text" })
        {
            using HttpResponseMessage asked = await host.Client.PostAsync($"api/v1/intelligence/models/{name}/download", null);
            Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);
        }

        JsonElement search = await ModuleAsync(host, "smart_search");

        Assert.True(search.GetProperty("modelDownload").GetProperty("running").GetBoolean());
        Assert.Equal(SmallImage.Length + SmallText.Length, SizeOf(search));
        using HttpResponseMessage stopped = await host.Client.DeleteAsync("api/v1/modules/smart_search/models");
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
    }

    // ---- Helpers ----

    /// <summary>Asks for what plates still needs, naming the size the admin was shown.</summary>
    private static Task<HttpResponseMessage> AskAsync(ControlHostFixture host, long size) =>
        host.Client.PostAsync($"api/v1/modules/plates/models?size={size}", null);

    private static byte[] Bytes(int length, int seed)
    {
        byte[] bytes = new byte[length];
        for (int at = 0; at < length; at++)
        {
            bytes[at] = (byte)((at * 31) + seed);
        }

        return bytes;
    }

    private static Uri Address(string name) => new($"https://models.example/{name}.onnx");

    private static long SizeOf(JsonElement module) => module.GetProperty("modelDownload").GetProperty("size").GetInt64();

    private static long DoneOf(JsonElement module) =>
        module.GetProperty("modelDownload") is { ValueKind: JsonValueKind.Object } download ? download.GetProperty("done").GetInt64() : -1;

    private static async Task<JsonElement> ModuleAsync(ControlHostFixture host, string id) =>
        (await host.Client.GetFromJsonAsync<JsonElement>("api/v1/modules")).EnumerateArray().Single(module => module.GetProperty("id").GetString() == id);

    private static async Task<JsonElement> UntilAsync(ControlHostFixture host, string id, Func<JsonElement, bool> holds)
    {
        for (int tries = 0; ; tries++)
        {
            JsonElement module = await ModuleAsync(host, id);
            if (holds(module))
            {
                return module;
            }

            Assert.True(tries < 200, "It did not come to that: " + module.GetProperty("modelDownload"));
            await Task.Delay(50);
        }
    }

    private static string Entry(string name, string task, string family, byte[] file, string more = "", bool source = true) => $$"""
        { "name": "{{name}}", "version": "1", "task": "{{task}}", "family": "{{family}}", "file": "{{name}}.onnx", "sha256": "{{Sha(file)}}",
          "size": {{file.Length}}, "source": {{(source ? $"\"{Address(name)}\"" : "null")}}, "licence": "not stated"{{more}} }
        """;

    private static Task<ControlHostFixture> StartAsync(ModelSourceStub source, CapturedAudit audit, bool readerSource = true, Func<long, bool>? hasRoom = null)
    {
        string catalogue = "{ \"models\": [" + string.Join(",\n",
            Entry("finder", "plate_detect", "plate-yolo-e2e", Finder),
            Entry("reader", "plate_ocr", "plate-ocr-slots", Reader, source: readerSource),
            Entry("cyrillic", "plate_ocr", "plate-ocr-ctc", Cyrillic, ", \"optional\": true"),
            Entry("big-image", "image_embed", "embed-image", BigImage, ", \"embedModel\": \"big\""),
            Entry("big-text", "text_embed", "embed-text", BigText, ", \"embedModel\": \"big\""),
            Entry("small-image", "image_embed", "embed-image", SmallImage, ", \"embedModel\": \"small\""),
            Entry("small-text", "text_embed", "embed-text", SmallText, ", \"embedModel\": \"small\"")) + "] }";
        return ControlHostFixture.StartAsync(services =>
        {
            services.RemoveAll<IAuditLog>();
            services.AddSingleton<IAuditLog>(audit);
            services.RemoveAll<ModelLibrary>();
            services.AddSingleton(provider => new ModelLibrary(
                Path.Combine(provider.GetRequiredService<Bullseye.Control.Host.Hosting.ControlOptions>().DataDirectory, "models"),
                new ModelCatalogue(catalogue)));
            services.RemoveAll<ModelDownloads>();
            services.AddSingleton(provider => new ModelDownloads(provider.GetRequiredService<ModelLibrary>(), source, audit, new LoggerFactory().CreateLogger("test"), hasRoom: hasRoom));
        });
    }
}
