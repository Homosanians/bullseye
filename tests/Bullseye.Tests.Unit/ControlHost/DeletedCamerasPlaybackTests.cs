using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A deleted camera's footage is watched and exported until it is gone, by whoever could watch it before the camera was
/// deleted: its id stays in the scopes while the id is retired. Live, PTZ, talk and settings stay closed for it.
/// </summary>
public class DeletedCamerasPlaybackTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] Ids = ["nvt-3", "gate", "gone"];
    private static readonly string[] Deleted = ["nvt-3"];

    /// <summary>"nvt-3" and "gone" deleted (nvt-3 with footage, gone with none), "gate" live.</summary>
    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        foreach (string id in Ids)
        {
            cameras.Add(
                new CameraRecord(id, id == "nvt-3" ? "Dune" : id, "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10/onvif/device_service"), "main", "sub", Noon),
                new CameraSecret("viewer", "a-password-nobody-else-uses", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        }

        host.Media.Extent = request => request.CameraId is "nvt-3" or "gate"
            ? new Wire.ExtentReply { Streams = { new Wire.StreamExtent { Role = Wire.StreamRole.Main, Range = new Wire.TimeRange { StartUnixMs = Noon.ToUnixTimeMilliseconds(), EndUnixMs = Noon.AddHours(1).ToUnixTimeMilliseconds() } } } }
            : new Wire.ExtentReply();
        return host;
    }

    private static async Task DeleteAsync(ControlHostFixture host, params string[] ids)
    {
        foreach (string id in ids)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/devices/{id}")).StatusCode);
        }
    }

    private static async Task<HttpClient> SignedInAsync(ControlHostFixture host, string name, CameraScope view)
    {
        HttpClient client = host.NewBrowser();
        await new ScopedUser(name, Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly), view, CameraScope.None).SignInAsync(host, client);
        return client;
    }

    private static async Task<string[]> ListedAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync("api/v1/deleted-cameras");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return [.. body.GetProperty("items").EnumerateArray().Select(item => $"{item.GetProperty("cameraId").GetString()}:{item.GetProperty("name").GetString()}")];
    }

    [Fact]
    public async Task Deleted_cameras_that_still_hold_footage_are_listed_with_their_names()
    {
        await using ControlHostFixture host = await HostAsync();
        await DeleteAsync(host, "nvt-3", "gone");

        Assert.Equal(["nvt-3:Dune"], await ListedAsync(host.Client));
    }

    [Fact]
    public async Task A_deleted_camera_s_footage_plays_and_exports_by_its_id()
    {
        await using ControlHostFixture host = await HostAsync();
        await DeleteAsync(host, "nvt-3");
        string from = Uri.EscapeDataString(Noon.ToString("O"));
        string to = Uri.EscapeDataString(Noon.AddMinutes(30).ToString("O"));

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"api/v1/devices/nvt-3/coverage?from={from}&to={to}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"api/v1/devices/nvt-3/segments?stream=main&from={from}&to={to}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("api/v1/devices/nvt-3/footage/extent")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"api/v1/devices/nvt-3/footage/next?stream=main&after={from}")).StatusCode);
    }

    [Fact]
    public async Task Live_settings_and_ptz_stay_closed_for_a_deleted_camera()
    {
        await using ControlHostFixture host = await HostAsync();
        await DeleteAsync(host, "nvt-3");

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/nvt-3/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/nvt-3/ptz/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/nvt-3/live/main")).StatusCode);
    }

    [Fact]
    public async Task An_id_that_was_never_a_camera_still_plays_nothing()
    {
        await using ControlHostFixture host = await HostAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("api/v1/devices/never/footage/extent")).StatusCode);
    }

    [Fact]
    public async Task Someone_kept_out_of_the_camera_before_it_was_deleted_is_kept_out_of_its_footage_after()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient outside = await SignedInAsync(host, "userd", CameraScope.AllExcept("nvt-3"));
        await DeleteAsync(host, "nvt-3");

        Assert.Empty(await ListedAsync(outside));
        Assert.NotEqual(HttpStatusCode.OK, (await outside.GetAsync("api/v1/devices/nvt-3/footage/extent")).StatusCode);
    }

    [Fact]
    public async Task Someone_who_could_watch_only_that_camera_can_still_watch_its_footage()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient only = await SignedInAsync(host, "oona", CameraScope.NoneExcept("nvt-3"));
        await DeleteAsync(host, "nvt-3");

        Assert.Equal(["nvt-3:Dune"], await ListedAsync(only));
        Assert.Equal(HttpStatusCode.OK, (await only.GetAsync("api/v1/devices/nvt-3/footage/extent")).StatusCode);
    }

    [Fact]
    public async Task A_user_whose_scope_keeps_a_deleted_camera_can_still_be_edited()
    {
        await using ControlHostFixture host = await HostAsync();
        string id = await new ScopedUser("userd", Role.Viewer, PermissionRules.Preset(AccessLevel.ViewOnly), CameraScope.AllExcept("nvt-3"), CameraScope.None).SignInAsync(host, host.NewBrowser());
        await DeleteAsync(host, "nvt-3");

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{id}") { Content = JsonContent.Create(new { viewScope = new { kind = "allExcept", cameras = Deleted } }) };
        using HttpResponseMessage response = await host.Client.SendAsync(patch);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Once_its_id_is_released_a_new_camera_of_that_id_is_not_inherited_from_the_old_scope()
    {
        await using ControlHostFixture host = await HostAsync();
        await SignedInAsync(host, "oona", CameraScope.NoneExcept("nvt-3"));
        await DeleteAsync(host, "nvt-3");
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        Assert.Contains("nvt-3", accounts.ListUsers().Single(user => user.Name == "oona").ViewScope.Cameras);

        Assert.True(cameras.ReleaseRetiredId("nvt-3"));

        Assert.DoesNotContain("nvt-3", accounts.ListUsers().Single(user => user.Name == "oona").ViewScope.Cameras);
    }
}
