using System.Net;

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
}
