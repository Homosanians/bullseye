using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Deleting a camera asks what becomes of its footage: kept until space needs it (as before, the default), or deleted with
/// it through the deletion of a deleted camera's footage. The fake media core refuses, as the real one does, to delete the
/// footage of a camera its last applied configuration still has.
/// </summary>
public class DeleteCameraFootageChoiceTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        foreach ((string id, string name) in new[] { ("nvt-3", "Dune"), ("nvt-30", "Dune") })
        {
            cameras.Add(
                new CameraRecord(id, name, "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10/onvif/device_service"), "main", "sub", Noon),
                new CameraSecret("viewer", "a-password-nobody-else-uses", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        }

        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        CaseStore cases = host.Services.GetRequiredService<CaseStore>();
        cases.AddClip(cases.Create("Parcel", admin.Id, admin.Name).Id, "nvt-3", "main", Noon, Noon.AddMinutes(2), string.Empty, "admin");
        await host.SyncAsync();

        // As the real media core: a camera the configuration it runs still has is refused.
        host.Media.DeleteFootage = request =>
            host.Media.Applied.Count > 0 && host.Media.Applied[^1].Cameras.Any(camera => camera.Id == request.CameraId)
                ? throw new MediaRefusedException("The camera is configured: only the footage of a deleted camera can be deleted.")
                : new Wire.DeleteCameraFootageReply { Segments = 4, DeletedBytes = 228_000_000 };
        return host;
    }

    [Fact]
    public async Task Without_a_choice_the_camera_goes_and_its_footage_is_kept_as_before()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/devices/nvt-3");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(host.Media.FootageDeletions);
        Assert.Contains(host.Services.GetRequiredService<CameraStore>().RetiredIds(), retired => retired.Id == "nvt-3");
    }

    [Fact]
    public async Task Keeping_the_footage_is_the_same_as_no_choice()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/devices/nvt-3?footage=keep");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(host.Media.FootageDeletions);
    }

    [Fact]
    public async Task Deleting_its_footage_too_deletes_it_by_the_stored_id_once_the_media_core_no_longer_runs_it_and_keeps_case_clips()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/devices/nvt-3?footage=delete");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(host.Services.GetRequiredService<CameraStore>().Find("nvt-3"));
        Wire.DeleteCameraFootageRequest asked = Assert.Single(host.Media.FootageDeletions, request => !request.DryRun);
        Assert.Equal(("nvt-3", false), (asked.CameraId, asked.DryRun));
        Assert.Equal(("nvt-3", Noon.ToUnixTimeMilliseconds()), (Assert.Single(asked.Keep).CameraId, asked.Keep[0].StartUnixMs));
        Assert.DoesNotContain(host.Media.Applied[^1].Cameras, camera => camera.Id == "nvt-3");
        Assert.NotNull(host.Services.GetRequiredService<CameraStore>().Find("nvt-30"));
    }

    [Fact]
    public async Task Footage_that_cannot_be_deleted_now_leaves_the_camera_deleted_and_says_so()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.DeleteFootage = static _ => new Wire.DeleteCameraFootageReply { Segments = 1, DeleteFailures = 3 };

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/devices/nvt-3?footage=delete");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("urn:bullseye:problem:footage-not-deleted", JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("type").GetString());
        Assert.Null(host.Services.GetRequiredService<CameraStore>().Find("nvt-3"));
    }

    [Fact]
    public async Task An_unknown_choice_is_refused_and_nothing_is_deleted()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/devices/nvt-3?footage=all");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.NotNull(host.Services.GetRequiredService<CameraStore>().Find("nvt-3"));
        Assert.Empty(host.Media.FootageDeletions);
    }

    [Fact]
    public async Task Only_an_admin_may_delete_the_footage_too_and_then_nothing_is_deleted_at_all()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient eddie = host.NewBrowser();
        await new ScopedUser("eddie", Role.Editor, Permissions.All, CameraScope.All, CameraScope.All).SignInAsync(host, eddie);

        using HttpResponseMessage refused = await eddie.DeleteAsync("api/v1/devices/nvt-3?footage=delete");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.NotNull(host.Services.GetRequiredService<CameraStore>().Find("nvt-3"));
        Assert.Empty(host.Media.FootageDeletions);
        Assert.Contains("Only an administrator deletes footage", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
