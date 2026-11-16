using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Localization;
using Bullseye.Control.Host.Localization;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The UI text catalogs on the server: the layer chain, the localizer, the catalog route, and the keys the server names.</summary>
public sealed partial class LocalizationTests
{
    private static readonly IReadOnlyDictionary<string, object?> NoArgs = new Dictionary<string, object?>();

    private static ShippedCatalogs Catalogs(params (string Path, string Json)[] files) =>
        ShippedCatalogs.FromFiles(files.ToDictionary(file => file.Path, file => file.Json));

    private static ShippedCatalogs Sample() => Catalogs(
        ("en/core.json", """{ "signIn": { "title": "Sign in", "wait": "Try again in {seconds, plural, one {# second} other {# seconds}}." } }"""),
        ("pt/core.json", """{ "signIn": { "title": "Entrar" } }"""),
        ("ru/core.json", """{ "signIn": { "wait": "Ещё {seconds, plural, one {# секунда} few {# секунды} many {# секунд} other {# секунды}}." } }"""));

    private sealed class Layer(CatalogLayerKind kind, string locale, string ns, Dictionary<string, string> messages) : ICatalogLayer
    {
        public CatalogLayerKind Kind => kind;

        public IReadOnlyCollection<string> Locales => [locale];

        public IReadOnlyDictionary<string, string>? Messages(string asked, string askedNs) =>
            string.Equals(asked, locale, StringComparison.OrdinalIgnoreCase) && askedNs == ns ? messages : null;
    }

    [Fact]
    public void A_language_resolves_to_itself_then_its_base_language_then_english()
    {
        var chain = new CatalogChain([Sample()]);

        Assert.Equal("pt", chain.Resolve("pt"));
        Assert.Equal("pt", chain.Resolve("pt-BR"));
        Assert.Equal("ru", chain.Resolve("RU"));
        Assert.Equal("en", chain.Resolve("de-DE"));
        Assert.Equal("en", chain.Resolve("qps-ploc"));
    }

    [Fact]
    public void A_key_a_language_lacks_comes_from_english_and_one_no_catalog_has_from_the_inline_english()
    {
        var localizer = new MessageFormatLocalizer(new CatalogChain([Sample()]));

        Assert.Equal("Entrar", localizer.Render(LocalizedText.Of("core", "signIn.title", "Sign in"), "pt-BR"));
        Assert.Equal("Try again in 3 seconds.", localizer.Render(LocalizedText.Of("core", "signIn.wait", "x", new Dictionary<string, object?> { ["seconds"] = 3 }), "pt"));
        Assert.Equal("Coming soon", localizer.Render(LocalizedText.Of("core", "signIn.notYet", "Coming soon"), "pt"));
    }

    [Fact]
    public void A_stronger_layer_wins_for_the_same_key_whatever_order_the_layers_are_registered_in()
    {
        var shipped = Sample();
        var adminOverride = new Layer(CatalogLayerKind.AdminOverride, "en", "core", new() { ["signIn.title"] = "Log in" });
        var pack = new Layer(CatalogLayerKind.LanguagePack, "en", "core", new() { ["signIn.title"] = "Enter", ["signIn.extra"] = "Extra" });

        var chain = new CatalogChain([adminOverride, shipped, pack]);

        Assert.Equal("Log in", chain.Pattern("en", "core", "signIn.title"));
        Assert.Equal("Extra", chain.Pattern("en", "core", "signIn.extra"));
        Assert.Equal("Log in", chain.Merged("en", "core")["signIn.title"]);
        Assert.Equal("Try again in {seconds, plural, one {# second} other {# seconds}}.", chain.Merged("en", "core")["signIn.wait"]);
    }

    [Fact]
    public void Plurals_follow_the_language_and_select_and_apostrophes_read_as_the_web_app_reads_them()
    {
        // The same messages i18next-icu (intl-messageformat) renders in the web app: a plural with #, a select, a doubled apostrophe.
        var localizer = new MessageFormatLocalizer(new CatalogChain([Sample(), Catalogs(("en/check.json", """
            {
              "who": "{role, select, admin {An admin} other {A user}} signed in.",
              "apostrophe": "It can''t wait {seconds} seconds.",
              "quoted": "Use '{'braces'}' here."
            }
            """))]));
        string Wait(int seconds) => localizer.Render(LocalizedText.Of("core", "signIn.wait", "x", new Dictionary<string, object?> { ["seconds"] = seconds }), "ru");

        Assert.Equal("Ещё 1 секунда.", Wait(1));
        Assert.Equal("Ещё 3 секунды.", Wait(3));
        Assert.Equal("Ещё 5 секунд.", Wait(5));
        Assert.Equal("An admin signed in.", localizer.Render(LocalizedText.Of("check", "who", "x", new Dictionary<string, object?> { ["role"] = "admin" }), "en"));
        Assert.Equal("A user signed in.", localizer.Render(LocalizedText.Of("check", "who", "x", new Dictionary<string, object?> { ["role"] = "viewer" }), "en"));
        Assert.Equal("It can't wait 4 seconds.", localizer.Render(LocalizedText.Of("check", "apostrophe", "x", new Dictionary<string, object?> { ["seconds"] = 4 }), "en"));
        Assert.Equal("Use {braces} here.", localizer.Render(LocalizedText.Of("check", "quoted", "x"), "en"));
    }

    [Fact]
    public void A_broken_translation_or_a_missing_argument_falls_back_and_never_throws()
    {
        var localizer = new MessageFormatLocalizer(new CatalogChain([Catalogs(
            ("en/core.json", """{ "a": "Hello {name}." }"""),
            ("de/core.json", """{ "a": "Hallo {name." }"""))]));

        Assert.Equal("Hello Ann.", localizer.Render(LocalizedText.Of("core", "a", "Hello {name}.", new Dictionary<string, object?> { ["name"] = "Ann" }), "de"));
        Assert.Equal("Hello {name}.", localizer.Render(LocalizedText.Of("core", "a", "Hello {name}.", NoArgs), "en"));
    }

    [Fact]
    public void Every_shipped_english_message_formats_on_the_server()
    {
        ShippedCatalogs shipped = ShippedCatalogs.Builtin();
        var localizer = new MessageFormatLocalizer(new CatalogChain([shipped]));
        Assert.Contains("en", shipped.Locales);

        foreach (string ns in NamespacesOf("en"))
        {
            foreach ((string key, string message) in shipped.Messages("en", ns)!)
            {
                // Every argument a number: a plural takes it, a plain argument prints it, and an unknown select case takes other.
                Dictionary<string, object?> args = ArgumentName().Matches(message).Select(match => match.Groups[1].Value).Distinct()
                    .ToDictionary(name => name, object? (_) => 2);
                string rendered = localizer.Render(LocalizedText.Of(ns, key, "\u0000", args), "en");
                Assert.False(rendered.Contains('\u0000', StringComparison.Ordinal) || rendered.Contains('{', StringComparison.Ordinal), $"{ns}:{key} did not format: {rendered}");
            }
        }
    }

    [Fact]
    public void Every_key_the_server_names_is_in_the_english_catalog()
    {
        ShippedCatalogs shipped = ShippedCatalogs.Builtin();
        string[] files = Directory.EnumerateFiles(SolutionFiles.File("src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToArray();

        string[] missing = [.. files.SelectMany(file => TextOf().Matches(File.ReadAllText(file)).Select(match => (Ns: match.Groups["ns"].Value, Key: match.Groups["key"].Value)))
            .Where(text => shipped.Messages("en", text.Ns)?.ContainsKey(text.Key) != true)
            .Select(text => $"{text.Ns}:{text.Key}")];

        Assert.Empty(missing);
        Assert.Single(TextOf().Matches("""LocalizedText.Of("core", "signIn.refused", "The user name or password is wrong.")"""));
    }

    [Fact]
    public void A_catalog_answer_is_made_once_per_language_and_namespace_and_kept()
    {
        var responses = new CatalogResponses(new CatalogChain([Sample()]));

        CatalogResponse first = responses.For("pt", "core");

        Assert.Same(first, responses.For("pt", "core"));
        Assert.NotEqual(first.ETag, responses.For("en", "core").ETag);
        Assert.Equal("""{"signIn":{"title":"Entrar"}}""", System.Text.Encoding.UTF8.GetString(first.Body));
    }

    [Fact]
    public async Task The_catalog_route_serves_a_namespace_as_nested_json_with_an_etag_and_without_a_session()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/i18n/en/core.json");
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Sign in", JsonDocument.Parse(body).RootElement.GetProperty("signIn").GetProperty("title").GetString());
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
        Assert.Equal(["en"], response.Content.Headers.ContentLanguage);
        EntityTagHeaderValue etag = response.Headers.ETag!;

        using var again = new HttpRequestMessage(HttpMethod.Get, "api/v1/i18n/en/core.json");
        again.Headers.IfNoneMatch.Add(etag);
        using HttpResponseMessage unchanged = await host.Client.SendAsync(again);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
    }

    [Fact]
    public async Task A_language_without_a_catalog_gets_english_and_an_unknown_or_malformed_namespace_is_a_404()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage german = await host.Client.GetAsync("api/v1/i18n/de-DE/core.json");
        Assert.Equal(HttpStatusCode.OK, german.StatusCode);
        Assert.Equal(["en"], german.Content.Headers.ContentLanguage);
        Assert.Equal(await (await host.Client.GetAsync("api/v1/i18n/en/core.json")).Content.ReadAsStringAsync(), await german.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/i18n/en/nothing-here.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/i18n/en/..%2Fcore.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/i18n/e_n/core.json")).StatusCode);
    }

    [Fact]
    public async Task A_modules_namespace_is_its_id_and_an_underscore_in_it_is_served()
    {
        ShippedCatalogs catalogs = Catalogs(("en/smart_search.json", """{ "metrics": { "objectJobs": "Objects described" } }"""));
        Assert.Equal("Objects described", catalogs.Messages("en", "smart_search")?["metrics.objectJobs"]);

        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/i18n/en/smart_search.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/i18n/en/_core.json")).StatusCode);
    }

    private static IEnumerable<string> NamespacesOf(string locale) =>
        Directory.EnumerateFiles(SolutionFiles.File("locales", locale), "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>();

    /// <summary>A key the server names: <c>LocalizedText.Of("ns", "key", ...)</c>, the one way server code makes UI text.</summary>
    [GeneratedRegex(@"LocalizedText\.Of\(\s*""(?<ns>[a-z][a-z0-9-]*)""\s*,\s*""(?<key>[A-Za-z0-9.]+)""")]
    private static partial Regex TextOf();

    [GeneratedRegex(@"\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*[,}]")]
    private static partial Regex ArgumentName();
}
