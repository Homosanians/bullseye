using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The face coverage measurement's API: an admin starts one (<c>POST faces/coverage</c>) and reads the latest
/// (<c>GET faces/coverage</c>); anyone else is refused both. Like every faces route, they answer only with the faces module on.
/// </summary>
public sealed class FaceCoverageApiTests
{
    [Fact]
    public async Task An_admin_starts_a_measurement_and_reads_the_latest()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        FacesOn(host);
        await host.SignInAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/faces/coverage")).StatusCode);
        using HttpResponseMessage started = await host.Client.PostAsJsonAsync("api/v1/faces/coverage", new { days = 7, sample = 0 });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);

        using JsonDocument latest = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/faces/coverage"));
        Assert.Equal(0, latest.RootElement.GetProperty("sampled").GetInt32());
        Assert.Equal(JsonValueKind.Array, latest.RootElement.GetProperty("cameras").ValueKind);
    }

    [Fact]
    public async Task A_measurement_out_of_bounds_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        FacesOn(host);
        await host.SignInAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync("api/v1/faces/coverage", new { days = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync("api/v1/faces/coverage", new { days = 7, sample = 201 })).StatusCode);
    }

    [Fact]
    public async Task A_user_who_is_not_an_admin_may_neither_start_nor_read_one()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false);
        MediaLinkTests.AddCamera(host, "gate");
        FacesOn(host);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.66"));
        await ScopedUser.ViewOnly("userf", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage start = await viewer.PostAsJsonAsync("api/v1/faces/coverage", new { days = 7, sample = 0 });
        using HttpResponseMessage read = await viewer.GetAsync("api/v1/faces/coverage");

        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
    }

    [Fact]
    public async Task A_measurement_is_refused_while_measure_jobs_from_before_a_restart_are_queued()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        FacesOn(host);
        host.Services.GetRequiredService<Bullseye.Control.Host.Tier2.Tier2JobStore>().Enqueue(null, "gate", "faces", Bullseye.Control.Domain.Tier2.Tier2Classes.Measure,
            LogsHarness.Start, LogsHarness.Start.AddSeconds(1), [LogsHarness.Start]);
        await host.SignInAsync();

        using HttpResponseMessage refused = await host.Client.PostAsJsonAsync("api/v1/faces/coverage", new { days = 7, sample = 0 });

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(Problems.MeasureRunning, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task The_host_starts_without_the_faces_manifest_and_has_no_measurement()
    {
        var registry = new Bullseye.Control.Host.Modules.ModuleRegistry(
            [("plates.json", Bullseye.Tests.Unit.Control.ModuleManifestTests.Plates().ToJsonString())],
            Bullseye.Control.Host.Modules.ManifestSchema.Builtin());
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(services => services.AddSingleton(registry));
        await host.SignInAsync();

        Assert.NotNull(host.Services.GetRequiredService<Bullseye.Control.Host.Tier2.Tier2Dispatcher>());
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/faces/coverage")).StatusCode);
    }

    /// <summary>The faces module on: its routes answer only then.</summary>
    private static void FacesOn(ControlHostFixture host) =>
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { FaceRecognition = true }).IsSaved);
}
