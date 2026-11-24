using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The footage of a deleted camera: what deleting it would take, and the deletion. The media core is a fake that records
/// what it was asked: the tests pin that nothing is asked for a camera that exists or an id that is no deleted camera's,
/// that the stored id is the one sent, and that the clips of open cases are sent to be kept.
/// </summary>
public class DeletedCamerasApiTests
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static CameraRecord Record(string id, string name) =>
        new(id, name, "CameraSim", "H264 Dual", "192.0.2.10", new Uri("http://192.0.2.10/onvif/device_service"), "main", "sub", Noon);

    private static CameraSecret Secret() => new("viewer", "a-password-nobody-else-uses", new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub"));

    /// <summary>A host with "nvt-3" deleted (its footage kept), "nvt-30" and "nvt" live, and an open case holding a clip of nvt-3.</summary>
    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        cameras.Add(Record("nvt-3", "Dune"), Secret());
        cameras.Add(Record("nvt-30", "Dune"), Secret());
        cameras.Add(Record("nvt", "Porch"), Secret());
        CaseStore cases = host.Services.GetRequiredService<CaseStore>();
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        CaseRecord made = cases.Create("Parcel", admin.Id, admin.Name);
        cases.AddClip(made.Id, "nvt-3", "main", Noon, Noon.AddMinutes(2), string.Empty, "admin");
        cases.AddClip(made.Id, "nvt-30", "main", Noon, Noon.AddMinutes(3), string.Empty, "admin");
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync("api/v1/devices/nvt-3")).StatusCode);
        await host.SyncAsync();
        host.Media.DeleteFootage = request => request.DryRun
            ? new Wire.DeleteCameraFootageReply { Segments = 5, DeletedBytes = 228_000_000, KeptSegments = 1, KeptBytes = 12_000_000, LeftSegments = 6, LeftBytes = 240_000_000 }
            : new Wire.DeleteCameraFootageReply { Segments = 5, DeletedBytes = 228_000_000, KeptSegments = 1, KeptBytes = 12_000_000, LeftSegments = 1, LeftBytes = 12_000_000 };
        return host;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task Asking_first_names_what_would_go_and_what_open_cases_keep_and_deletes_nothing()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        JsonElement body = await JsonAsync(response);
        Assert.Equal(("nvt-3", "Dune", 228_000_000L, 5, 12_000_000L, 1, 1, 240_000_000L), (
            body.GetProperty("cameraId").GetString(), body.GetProperty("name").GetString(), body.GetProperty("deletedBytes").GetInt64(),
            body.GetProperty("deletedSegments").GetInt32(), body.GetProperty("keptBytes").GetInt64(), body.GetProperty("keptSegments").GetInt32(),
            body.GetProperty("cases").GetInt32(), body.GetProperty("leftBytes").GetInt64()));
        Wire.DeleteCameraFootageRequest asked = Assert.Single(host.Media.FootageDeletions);
        Assert.True(asked.DryRun);
    }

    [Fact]
    public async Task Deleting_asks_the_media_core_by_the_stored_id_and_keeps_the_clips_of_open_cases_of_that_camera_only()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(12_000_000L, (await JsonAsync(response)).GetProperty("leftBytes").GetInt64());
        Wire.DeleteCameraFootageRequest asked = Assert.Single(host.Media.FootageDeletions, request => !request.DryRun);
        Assert.Equal(("nvt-3", false), (asked.CameraId, asked.DryRun));
        Wire.LockedRange kept = Assert.Single(asked.Keep);
        Assert.Equal(("nvt-3", Noon.ToUnixTimeMilliseconds(), Noon.AddMinutes(2).ToUnixTimeMilliseconds()), (kept.CameraId, kept.StartUnixMs, kept.EndUnixMs));
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("5 segment(s)", StringComparison.Ordinal));
        Assert.DoesNotContain(host.Logs.Lines, line => line.Message.Contains("footage of", StringComparison.Ordinal) && line.Message.Contains("Dune", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_camera_that_still_exists_is_409_and_nothing_is_asked_of_the_media_core()
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage preview = await host.Client.GetAsync("api/v1/deleted-cameras/nvt-30/footage");
        using HttpResponseMessage delete = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-30/footage");

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (preview.StatusCode, delete.StatusCode));
        Assert.Empty(host.Media.FootageDeletions);
    }

    [Theory]
    [InlineData("nvt-")]
    [InlineData("nvt-3x")]
    [InlineData("NVT-3")]
    [InlineData("unknown")]
    [InlineData("..")]
    [InlineData("nvt-3%2F..%2Fnvt-30")]
    [InlineData("%20")]
    public async Task An_id_that_is_no_deleted_camera_s_is_404_and_nothing_is_asked_of_the_media_core(string id)
    {
        await using ControlHostFixture host = await HostAsync();

        using HttpResponseMessage preview = await host.Client.GetAsync($"api/v1/deleted-cameras/{id}/footage");
        using HttpResponseMessage delete = await host.Client.DeleteAsync($"api/v1/deleted-cameras/{id}/footage");

        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (preview.StatusCode, delete.StatusCode));
        Assert.Empty(host.Media.FootageDeletions);
    }

    [Fact]
    public async Task A_media_core_that_still_runs_the_camera_refuses_and_the_answer_is_409()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.DeleteFootage = static _ => throw new MediaRefusedException("The camera is configured: only the footage of a deleted camera can be deleted.");

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Footage_left_behind_by_a_failure_is_503_so_the_button_says_so_and_asking_again_finishes()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.DeleteFootage = static _ => new Wire.DeleteCameraFootageReply { Segments = 3, DeleteFailures = 2, LeftSegments = 2, LeftBytes = 2_000 };

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task A_deletion_stopped_midway_is_logged_and_audited_with_what_went_so_far()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        bool asked = false;

        // Its deadline passes while files go: before it, 5 segments would go; after it, 2 still would.
        host.Media.DeleteFootage = request =>
        {
            if (!request.DryRun)
            {
                asked = true;
                throw new MediaUnavailableException("The media core did not answer within 300 s.");
            }

            return asked
                ? new Wire.DeleteCameraFootageReply { Segments = 2, DeletedBytes = 200_000_000, LeftSegments = 3, LeftBytes = 212_000_000 }
                : new Wire.DeleteCameraFootageReply { Segments = 5, DeletedBytes = 500_000_000, LeftSegments = 6, LeftBytes = 512_000_000 };
        };

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(host.Logs.Lines, line => line.Message.Contains("stopped", StringComparison.Ordinal) && line.Message.Contains("3 segment(s)", StringComparison.Ordinal) && line.Message.Contains("300000000", StringComparison.Ordinal));
        StoredAudit row = Assert.Single(await AuditHooksTests.FlushAuditAsync(host), row => row.Action == AuditActions.FootageDeleted);
        Assert.Equal("nvt-3", row.CameraId);
        Assert.Contains("admin", row.Description, StringComparison.Ordinal);
        Assert.Contains("Dune", row.Description, StringComparison.Ordinal);
        Assert.Contains("stopped", row.Description, StringComparison.Ordinal);
        Assert.Contains("300 MB", row.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_deletion_that_runs_to_its_end_is_audited_with_the_user_the_camera_and_the_size()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        StoredAudit row = Assert.Single(await AuditHooksTests.FlushAuditAsync(host), row => row.Action == AuditActions.FootageDeleted);
        Assert.Equal("admin deleted 228 MB of the footage of Dune, a deleted camera; what cases hold stays.", row.Description);
    }

    [Fact]
    public async Task A_media_core_that_does_not_answer_is_503()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Down = true;

        using HttpResponseMessage response = await host.Client.DeleteAsync("api/v1/deleted-cameras/nvt-3/footage");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Only_an_admin_may_ask_or_delete_even_one_whose_permissions_include_deleting_footage()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        RouteEndpoint[] routes = [.. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.Contains("deleted-cameras/{id}/footage", StringComparison.Ordinal) == true)];
        var editor = new Principal(new User("u2", Role.Editor, CameraScope.All, CameraScope.All) { Permissions = Permissions.All });
        var admin = new Principal(new User("u1", Role.Admin, CameraScope.All, CameraScope.All));

        Assert.Equal(2, routes.Length);
        Assert.All(routes, route =>
        {
            AccessAction action = route.Metadata.GetMetadata<Access.ActionMetadata>()!.Action;
            Assert.False(AccessControl.Decide(editor, action).Allowed);
            Assert.True(AccessControl.Decide(admin, action).Allowed);
        });
    }
}
