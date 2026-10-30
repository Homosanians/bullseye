using System.Net;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>Every list answer is cut to the signed-in user's cameras on the server (Review Focus 3): no id outside the scope appears in any of them.</summary>
public sealed class ListFilteringTests
{
    /// <summary>The host with <c>gate</c> and <c>yard</c>, and a media core that says something is wrong with each, and with the box.</summary>
    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 900, UsedBytes = 300, FilesystemBytes = 1000, ReachDays = 12.5, Strategy = Wire.RetentionStrategy.Space };
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "gate", Role = Wire.StreamRole.Main, BudgetBytes = 400, UsedBytes = 350 });
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "yard", Role = Wire.StreamRole.Main, BudgetBytes = 500, UsedBytes = 50 });
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = "disk-too-slow", Severity = Wire.AlertSeverity.Error, Message = "Footage was dropped.", CameraId = "yard" });
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = "camera-clock-drift", Severity = Wire.AlertSeverity.Warning, Message = "The clock is off.", CameraId = "yard" });
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = "disk-too-slow", Severity = Wire.AlertSeverity.Warning, Message = "Footage was dropped.", CameraId = "gate" });
        host.Media.Status.Alerts.Add(new Wire.Alert { Kind = AlertKinds.RetentionLimitNotMet, Severity = Wire.AlertSeverity.Warning, Message = "The limit holds 12 days." });
        await host.SyncAsync();
        return host;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static string[] Ids(JsonElement devices) => [.. devices.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!)];

    private static (string Kind, string? Camera)[] Alerts(JsonElement health) =>
        [.. health.GetProperty("alerts").EnumerateArray().Select(alert => (alert.GetProperty("kind").GetString()!, alert.GetProperty("cameraId").GetString()))];

    [Fact]
    public async Task Lists_leave_out_cameras_outside_the_view_scope()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient ben = host.NewBrowser(IPAddress.Parse("192.0.2.31"));
        await ScopedUser.LiveOnly("ben", "gate").SignInAsync(host, ben);

        JsonElement devices = await GetAsync(ben, "api/v1/devices");
        JsonElement health = await GetAsync(ben, "api/v1/health");

        Assert.Equal(["gate"], Ids(devices));
        Assert.Equal([("disk-too-slow", "gate")], Alerts(health));

        // The status is that of the alerts he is told of: the yard's error does not colour it, and nothing of the box's does.
        Assert.Equal("warning", health.GetProperty("status").GetString());

        // Footage facts are for whoever may play footage back: a live-only user has no stream row and no reach.
        Assert.Equal(0, health.GetProperty("storage").GetProperty("streams").GetArrayLength());
        Assert.True(!health.GetProperty("storage").TryGetProperty("reachDays", out JsonElement reach) || reach.ValueKind == JsonValueKind.Null);

        // The storage figures are the box's and stay.
        Assert.Equal(900, health.GetProperty("storage").GetProperty("limitBytes").GetInt64());
        Assert.DoesNotContain("yard", JsonSerializer.Serialize(health), StringComparison.Ordinal);
        Assert.DoesNotContain("yard", JsonSerializer.Serialize(devices), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_view_only_user_sees_the_storage_row_and_reach_of_the_camera_they_may_play_back()
    {
        await using ControlHostFixture host = await HostAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement storage = (await GetAsync(vic, "api/v1/health")).GetProperty("storage");

        Assert.Equal(["gate"], storage.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("cameraId").GetString()!));
        Assert.Equal(12.5, storage.GetProperty("reachDays").GetDouble());
    }

    [Fact]
    public async Task A_deleted_camera_with_footage_is_named_only_to_whoever_may_play_its_footage_back()
    {
        await using ControlHostFixture host = await HostAsync();
        MediaLinkTests.AddCamera(host, "shed");
        host.Services.GetRequiredService<CameraStore>().Delete("shed");
        host.Media.Status.Storage.Estimates.Add(new Wire.StreamEstimate { CameraId = "shed", Role = Wire.StreamRole.Main, BudgetBytes = 100, UsedBytes = 90, Settled = true });
        await host.SyncAsync();
        await host.SignInAsync();
        HttpClient vic = host.NewBrowser(IPAddress.Parse("192.0.2.35"));
        await ScopedUser.ViewOnly("vic", "gate").SignInAsync(host, vic);

        JsonElement admin = (await GetAsync(host.Client, "api/v1/health")).GetProperty("storage").GetProperty("deletedCameras");
        JsonElement scoped = (await GetAsync(vic, "api/v1/health")).GetProperty("storage").GetProperty("deletedCameras");

        Assert.Equal("shed", Assert.Single(admin.EnumerateArray()).GetProperty("cameraId").GetString());
        Assert.Equal(0, scoped.GetArrayLength());
    }

    [Fact]
    public async Task Everyone_is_told_when_the_recorder_does_not_answer_and_a_user_outside_every_scope_is_told_nothing_else()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Media.Down = true;
        await host.SyncAsync();
        HttpClient nobody = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await ScopedUser.LiveOnly("nina").SignInAsync(host, nobody);

        JsonElement health = await GetAsync(nobody, "api/v1/health");

        Assert.Equal([(AlertKinds.MediaCoreUnreachable, (string?)null)], Alerts(health));
        Assert.Equal("error", health.GetProperty("status").GetString());
        Assert.Empty((await GetAsync(nobody, "api/v1/devices")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_user_who_may_not_edit_a_camera_sees_no_address_for_it()
    {
        await using ControlHostFixture host = await HostAsync();
        await host.SignInAsync();
        HttpClient ed = host.NewBrowser(IPAddress.Parse("192.0.2.33"));
        await new ScopedUser("ed", Role.Editor, PermissionRules.DefaultFor(Role.Editor), CameraScope.NoneExcept("gate", "yard"), CameraScope.NoneExcept("gate")).SignInAsync(host, ed);

        JsonElement editors = await GetAsync(ed, "api/v1/devices");
        JsonElement admins = await GetAsync(host.Client, "api/v1/devices");
        string AddressOf(JsonElement list, string id) => list.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("id").GetString() == id).GetProperty("address").GetString()!;

        Assert.Equal(["gate", "yard"], Ids(editors).Order(StringComparer.Ordinal));
        Assert.NotEmpty(AddressOf(editors, "gate"));
        Assert.Empty(AddressOf(editors, "yard"));
        Assert.NotEmpty(AddressOf(admins, "yard"));

        foreach (JsonElement item in editors.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("id").GetString() == "yard"))
        {
            Assert.True(!item.TryGetProperty("certificate", out JsonElement pinned) || pinned.ValueKind == JsonValueKind.Null);
            Assert.True(!item.TryGetProperty("offeredCertificate", out JsonElement offered) || offered.ValueKind == JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task An_admin_sees_every_camera_and_every_alert()
    {
        await using ControlHostFixture host = await HostAsync();
        await host.SignInAsync();

        JsonElement devices = await GetAsync(host.Client, "api/v1/devices");
        JsonElement health = await GetAsync(host.Client, "api/v1/health");

        Assert.Equal(["gate", "yard"], Ids(devices).Order(StringComparer.Ordinal));
        Assert.Equal(
            [("camera-clock-drift", "yard"), ("disk-too-slow", "gate"), ("disk-too-slow", "yard"), (AlertKinds.RetentionLimitNotMet, null)],
            Alerts(health).OrderBy(alert => alert.Kind, StringComparer.Ordinal).ThenBy(alert => alert.Camera, StringComparer.Ordinal).ToArray());
        Assert.Equal("error", health.GetProperty("status").GetString());
        Assert.Equal(2, health.GetProperty("storage").GetProperty("streams").GetArrayLength());
    }
}
