using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The body matching measurement's API: an admin starts one (<c>POST faces/body-matching</c>) and reads the latest
/// (<c>GET faces/body-matching</c>); anyone else is refused both. A run's planning is held here, so it stays <c>planning</c>.
/// </summary>
public sealed class BodyMatchingApiTests
{
    [Fact]
    public async Task StartAnswers202AndGetReturnsTheLatest()
    {
        await using ControlHostFixture host = await StartHeldAsync();
        FacesOn(host);
        await host.SignInAsync();

        using HttpResponseMessage started = await host.Client.PostAsJsonAsync("api/v1/faces/body-matching", new { days = 7 });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        JsonElement run = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(BodyMatchingRuns.Planning, run.GetProperty("state").GetString());

        using JsonDocument latest = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/faces/body-matching"));
        Assert.Equal(run.GetProperty("id").GetString(), latest.RootElement.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Array, latest.RootElement.GetProperty("arms").ValueKind);
        Assert.Equal(JsonValueKind.Object, latest.RootElement.GetProperty("truth").ValueKind);
    }

    [Fact]
    public async Task DaysOutsideOneToThirtyIs422()
    {
        await using ControlHostFixture host = await StartHeldAsync();
        FacesOn(host);
        await host.SignInAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync("api/v1/faces/body-matching", new { days = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await host.Client.PostAsJsonAsync("api/v1/faces/body-matching", new { days = 31 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/faces/body-matching")).StatusCode);
    }

    [Fact]
    public async Task ASecondStartWhileOnePlansIs409()
    {
        await using ControlHostFixture host = await StartHeldAsync();
        FacesOn(host);
        await host.SignInAsync();

        using HttpResponseMessage first = await host.Client.PostAsJsonAsync("api/v1/faces/body-matching", new { });
        using HttpResponseMessage second = await host.Client.PostAsJsonAsync("api/v1/faces/body-matching", new { days = 7 });

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(Problems.MeasureRunning, (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
    }

    [Fact]
    public async Task NonAdminsAreRefused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(Held, withAdmin: true, https: false);
        MediaLinkTests.AddCamera(host, "gate");
        FacesOn(host);
        HttpClient viewer = host.NewBrowser(IPAddress.Parse("192.0.2.67"));
        await ScopedUser.ViewOnly("userb", "gate").SignInAsync(host, viewer);

        using HttpResponseMessage start = await viewer.PostAsJsonAsync("api/v1/faces/body-matching", new { days = 7 });
        using HttpResponseMessage read = await viewer.GetAsync("api/v1/faces/body-matching");

        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
    }

    [Fact]
    public async Task GetBeforeTheFirstRunIs404()
    {
        await using ControlHostFixture host = await StartHeldAsync();
        FacesOn(host);
        await host.SignInAsync();

        using HttpResponseMessage read = await host.Client.GetAsync("api/v1/faces/body-matching");

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal("A body matching measurement was not found", (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
    }

    private static Task<ControlHostFixture> StartHeldAsync() => ControlHostFixture.StartAsync(Held);

    /// <summary>The faces module's body matching runs, their planning never started: a run stays <c>planning</c>.</summary>
    private static void Held(IServiceCollection services) =>
        services.AddSingleton<IReadOnlyList<BodyMatchingRuns>>(provider =>
        [
            .. provider.GetRequiredService<ModuleRegistry>().All.Where(module => module.Tier2?.Kind == FaceSightingStore.Kind).Select(module => new BodyMatchingRuns(
                module,
                provider.GetRequiredService<ObjectStore>(),
                provider.GetRequiredService<EnrichmentStore>(),
                provider.GetRequiredService<IdentityStore>(),
                provider.GetRequiredService<FaceCalibrationStore>(),
                provider.GetRequiredService<FaceSightingStore>(),
                provider.GetRequiredService<EmbeddingStore>(),
                provider.GetRequiredService<TimeProvider>(),
                background: _ => Task.CompletedTask)),
        ]);

    /// <summary>The faces module on: its routes answer only then.</summary>
    private static void FacesOn(ControlHostFixture host) =>
        Assert.True(host.Services.GetRequiredService<SettingsStore>().SaveGlobal(new SettingsLayer { FaceRecognition = true }).IsSaved);
}
