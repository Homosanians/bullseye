using System.Net;
using System.Net.Http.Headers;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The files of the web app that a browser is picky about: the service worker and the manifest.</summary>
public class StaticFilesTests
{
    [Fact]
    public async Task The_service_worker_and_the_manifest_are_served_with_their_types_under_the_base_path()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options =>
        {
            Directory.CreateDirectory(options.WebRoot);
            File.WriteAllText(Path.Combine(options.WebRoot, "sw.js"), "self.addEventListener('push', () => {});");
            File.WriteAllText(Path.Combine(options.WebRoot, "manifest.webmanifest"), "{\"name\":\"Bullseye\"}");
            File.WriteAllText(Path.Combine(options.WebRoot, "app.js"), "export {};");
            return options with
            {
                ProxyMode = true,
                TrustedProxies = ["192.0.2.1"],
                Hostnames = ["bullseye.test", "cams.example"],
                BasePath = "/bullseye",
            };
        });
        HttpClient proxy = host.NewBrowser(IPAddress.Parse("192.0.2.1"));

        using HttpResponseMessage worker = await proxy.GetAsync("bullseye/sw.js");
        using HttpResponseMessage manifest = await proxy.GetAsync("bullseye/manifest.webmanifest");
        using HttpResponseMessage other = await proxy.GetAsync("bullseye/app.js");

        Assert.Equal(HttpStatusCode.OK, worker.StatusCode);
        Assert.Contains("javascript", worker.Content.Headers.ContentType?.MediaType, StringComparison.Ordinal);
        Assert.Contains("no-cache", worker.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        Assert.Null(other.Headers.CacheControl);
    }

    [Fact]
    public async Task The_page_is_asked_for_again_every_time_whether_reached_as_the_root_or_by_its_name()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options =>
        {
            Directory.CreateDirectory(options.WebRoot);
            File.WriteAllText(Path.Combine(options.WebRoot, "index.html"), "<!doctype html><title>Bullseye</title>");
            return options with
            {
                ProxyMode = true,
                TrustedProxies = ["192.0.2.1"],
                Hostnames = ["bullseye.test"],
                BasePath = "/bullseye",
            };
        });
        HttpClient proxy = host.NewBrowser(IPAddress.Parse("192.0.2.1"));

        using HttpResponseMessage root = await proxy.GetAsync("bullseye/");
        using HttpResponseMessage named = await proxy.GetAsync("bullseye/index.html");

        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
        Assert.Equal("text/html", root.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-cache", root.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        Assert.Contains("no-cache", named.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_talk_denoiser_model_and_its_webassembly_are_served_with_their_types()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options =>
        {
            Directory.CreateDirectory(Path.Combine(options.WebRoot, "assets"));
            File.WriteAllBytes(Path.Combine(options.WebRoot, "assets", "gtcrn_simple-CtkP95pd.onnx"), [8, 1]);
            File.WriteAllBytes(Path.Combine(options.WebRoot, "assets", "ort-wasm-simd-threaded-DcHrbrbl.wasm"), [0, 97, 115, 109]);
            return options with
            {
                ProxyMode = true,
                TrustedProxies = ["192.0.2.1"],
                Hostnames = ["bullseye.test"],
                BasePath = "/bullseye",
            };
        });
        HttpClient proxy = host.NewBrowser(IPAddress.Parse("192.0.2.1"));

        using HttpResponseMessage model = await proxy.GetAsync("bullseye/assets/gtcrn_simple-CtkP95pd.onnx");
        using HttpResponseMessage wasm = await proxy.GetAsync("bullseye/assets/ort-wasm-simd-threaded-DcHrbrbl.wasm");

        Assert.Equal(HttpStatusCode.OK, model.StatusCode);
        Assert.Equal("application/octet-stream", model.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, wasm.StatusCode);
        Assert.Equal("application/wasm", wasm.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_hashed_bundle_under_assets_is_kept_for_a_year_and_never_asked_for_again()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(options: options =>
        {
            Directory.CreateDirectory(Path.Combine(options.WebRoot, "assets"));
            File.WriteAllText(Path.Combine(options.WebRoot, "assets", "index-B2x9Qk7a.js"), "export {};");
            return options with
            {
                ProxyMode = true,
                TrustedProxies = ["192.0.2.1"],
                Hostnames = ["bullseye.test"],
                BasePath = "/bullseye",
            };
        });
        HttpClient proxy = host.NewBrowser(IPAddress.Parse("192.0.2.1"));

        using HttpResponseMessage bundle = await proxy.GetAsync("bullseye/assets/index-B2x9Qk7a.js");

        Assert.Equal(HttpStatusCode.OK, bundle.StatusCode);
        CacheControlHeaderValue? cache = bundle.Headers.CacheControl;
        Assert.NotNull(cache);
        Assert.True(cache.Public);
        Assert.Equal(TimeSpan.FromDays(365), cache.MaxAge);
        Assert.Contains("immutable", cache.ToString(), StringComparison.Ordinal);
    }
}
