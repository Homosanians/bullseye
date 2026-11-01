using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Events;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>The event-recording settings through the API: listed per kind, set globally and per camera, reset, and audited.</summary>
public sealed class EventRecordSettingsApiTests
{
    private const string Motion = "events.record.onvif_profile_t.motion";
    private const string Tamper = "events.record.onvif_profile_t.tamper";
    private const string Person = "events.record.onvif_profile_m.person";
    private const string ProcessorUsage = "vendor.Monitoring/ProcessorUsage";
    private const string OurMotion = "events.record.server_motion.motion";
    private const string OurPerson = "events.record.server_analytics.person";
    private const string OurVehicle = "events.record.server_analytics.vehicle";
    private const string OurAnimal = "events.record.server_analytics.animal";
    private static readonly string[] InheritMotion = [Motion];

    private static async Task<ControlHostFixture> HostAsync(bool audit = false)
    {
        ControlHostFixture host = await (audit ? ControlHostFixture.StartAsync(services => services.AddHostedService<LogServices>()) : ControlHostFixture.StartAsync());
        await host.SignInAsync();
        CameraStore cameras = host.Services.GetRequiredService<CameraStore>();
        foreach ((string id, string name, string address) in new[] { ("gate", "Gate", "192.0.2.10"), ("yard", "Yard", "192.0.2.11") })
        {
            cameras.Add(
                new CameraRecord(id, name, "CameraSim", "H264 Dual", address, null, null, null, host.Time.GetUtcNow()),
                new CameraSecret(string.Empty, string.Empty, new Uri($"rtsp://{address}/main"), new Uri($"rtsp://{address}/sub")));
        }

        // The gate has sent motion and a status report, the yard a person. A status report is always recorded, and the server's own
        // events are not the camera's to switch off: neither is listed.
        OpenEvents events = host.Services.GetRequiredService<OpenEvents>();
        events.Ensure(CameraEventSources.ProfileT, CameraEventKinds.Motion, "gate", "a", EventSeverity.Info, "Gate: motion");
        events.Ensure(CameraEventSources.ProfileT, ProcessorUsage, "gate", "d", EventSeverity.Info, "Gate: processor usage");
        events.Ensure(CameraEventSources.ProfileM, CameraEventKinds.Person, "yard", "b", EventSeverity.Info, "Yard: person");
        events.Ensure(EventSources.System, SystemEventKinds.CameraOffline, "gate", "c", EventSeverity.Warning, "Gate stopped sending video.");
        return host;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PatchAsync(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PatchAsJsonAsync("api/v1/" + path, body);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path) =>
        JsonDocument.Parse(await client.GetStringAsync("api/v1/" + path)).RootElement.Clone();

    /// <summary>The paths of the family listed for the camera's sources; ours are listed whatever the log holds (<see cref="Ours"/>).</summary>
    private static string[] Family(JsonElement settings) =>
        [.. All(settings).Where(path => path.StartsWith("events.record.onvif_", StringComparison.Ordinal))];

    private static string[] Ours(JsonElement settings) =>
        [.. All(settings).Where(path => path.StartsWith("events.record.server_", StringComparison.Ordinal))];

    private static IEnumerable<string> All(JsonElement settings) =>
        settings.GetProperty("values").EnumerateArray().Select(value => value.GetProperty("path").GetString()!);

    private static (bool On, string? Source) Of(JsonElement settings, string path)
    {
        JsonElement value = settings.GetProperty("values").EnumerateArray().Single(item => item.GetProperty("path").GetString() == path);
        return (value.GetProperty("value").GetBoolean(), value.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Each_camera_lists_the_kinds_it_has_sent_and_the_global_layer_every_cameras()
    {
        await using ControlHostFixture host = await HostAsync();

        JsonElement global = await GetAsync(host.Client, "settings");
        JsonElement gate = await GetAsync(host.Client, "devices/gate/settings");

        Assert.Equal([Person, Motion], Family(global));
        Assert.Equal([Motion], Family(gate));
        Assert.Equal((true, "default"), Of(gate, Motion));
        JsonElement row = global.GetProperty("values").EnumerateArray().Single(item => item.GetProperty("path").GetString() == Motion);
        Assert.Equal("on/off", row.GetProperty("unit").GetString());
    }

    [Fact]
    public async Task A_kind_a_camera_sent_with_detect_off_is_listed_off_by_default_for_that_camera_and_globally_only()
    {
        await using ControlHostFixture host = await HostAsync();
        const string TooDark = "vendor.VideoSource/ImageTooDark/ImagingService";
        const string TooDarkPath = "events.record.onvif_profile_t." + TooDark;
        SeenKindStore seen = host.Services.GetRequiredService<SeenKindStore>();
        seen.Saw("gate", CameraEventSources.ProfileT, TooDark);
        seen.Saw("gate", CameraEventSources.ProfileT, ProcessorUsage);

        JsonElement global = await GetAsync(host.Client, "settings");
        JsonElement gate = await GetAsync(host.Client, "devices/gate/settings");
        JsonElement yard = await GetAsync(host.Client, "devices/yard/settings");

        // Listed with the camera's case, off from the default; a status report is never listed, and the yard never sent it.
        Assert.Equal([Person, Motion, TooDarkPath], Family(global));
        Assert.Equal([Motion, TooDarkPath], Family(gate));
        Assert.Equal((false, "default"), Of(gate, TooDarkPath));
        Assert.Equal([Person], Family(yard));
    }

    [Fact]
    public async Task A_global_off_shows_on_every_camera_as_inherited_and_a_camera_on_overrides_it()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement global) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object> { [Motion] = false } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((false, "global"), Of(global, Motion));
        Assert.Equal((false, "global"), Of(await GetAsync(host.Client, "devices/gate/settings"), Motion));

        (status, JsonElement gate) = await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object> { [Motion] = true } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((true, "camera"), Of(gate, Motion));

        // The yard has never sent motion, but a kind the global layer names is listed for it, so it can be set there too.
        Assert.Equal((false, "global"), Of(await GetAsync(host.Client, "devices/yard/settings"), Motion));
        Assert.True(host.Services.GetRequiredService<SettingsStore>().Resolve("gate").Settings.RecordsEvent(CameraEventSources.ProfileT, CameraEventKinds.Motion));
        Assert.False(host.Services.GetRequiredService<SettingsStore>().Resolve("yard").Settings.RecordsEvent(CameraEventSources.ProfileT, CameraEventKinds.Motion));
    }

    [Fact]
    public async Task A_camera_off_overrides_a_global_on_and_inherit_returns_it_to_the_global_value()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement gate) = await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object> { [Motion] = false, [Tamper] = false } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((false, "camera"), Of(gate, Motion));
        Assert.Equal((true, "default"), Of(await GetAsync(host.Client, "settings"), Motion));

        (status, gate) = await PatchAsync(host.Client, "devices/gate/settings", new { inherit = InheritMotion });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((true, "default"), Of(gate, Motion));
        Assert.Equal((false, "camera"), Of(gate, Tamper));
    }

    [Fact]
    public async Task Our_motion_and_each_label_the_detector_looks_for_are_listed_at_both_layers_with_motion_off_where_the_detector_is_on()
    {
        await using ControlHostFixture host = await HostAsync();
        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { DetectionEnabled = true, DetectionLabels = ["person"] });

        JsonElement global = await GetAsync(host.Client, "settings");
        JsonElement gate = await GetAsync(host.Client, "devices/gate/settings");
        JsonElement yard = await GetAsync(host.Client, "devices/yard/settings");

        Assert.Equal([OurAnimal, OurPerson, OurVehicle, OurMotion], Ours(global));
        Assert.Equal([OurPerson, OurMotion], Ours(gate));
        Assert.Equal((true, "default"), Of(global, OurMotion));
        Assert.Equal((false, "default"), Of(gate, OurMotion));
        Assert.Equal((true, "default"), Of(yard, OurMotion));
        Assert.Equal((true, "default"), Of(gate, OurPerson));

        (HttpStatusCode status, gate) = await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object> { [OurMotion] = true, [OurPerson] = false } });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal((true, "camera"), Of(gate, OurMotion));
        Assert.Equal((false, "camera"), Of(gate, OurPerson));
    }

    [Theory]
    [InlineData("events.record.server_motion.person")]
    [InlineData("events.record.server_analytics.dragon")]
    public async Task A_kind_our_detector_does_not_make_is_a_422(string path)
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object> { [path] = false } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal(path, problem.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_path_that_names_no_camera_source_and_kind_is_a_422()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement problem) = await PatchAsync(host.Client, "settings", new { values = new Dictionary<string, object> { ["events.record.system.camera_offline"] = false } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("events.record.system.camera_offline", problem.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task A_camera_status_report_the_camera_sent_is_never_listed_and_switching_it_off_is_a_422()
    {
        await using ControlHostFixture host = await HostAsync();
        string path = "events.record.onvif_profile_t." + ProcessorUsage;

        Assert.DoesNotContain(path, Family(await GetAsync(host.Client, "devices/gate/settings")));
        (HttpStatusCode status, JsonElement problem) = await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object> { [path] = false } });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        JsonElement error = problem.GetProperty("errors")[0];
        Assert.Equal(path, error.GetProperty("path").GetString());
        Assert.Contains("always recorded", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Switching_a_kind_off_and_back_is_audited_with_the_camera_and_the_path()
    {
        await using ControlHostFixture host = await HostAsync(audit: true);

        await PatchAsync(host.Client, "devices/gate/settings", new { values = new Dictionary<string, object> { [Motion] = false } });
        await PatchAsync(host.Client, "devices/gate/settings", new { inherit = InheritMotion });
        await host.StopAsync();

        StoredAudit[] rows =
        [
            .. host.Services.GetRequiredService<AuditStore>().List(new AuditQuery(null, null, null, null, null, null, null, 1000))
                .Reverse()
                .Where(row => row.Action == AuditActions.SettingsChanged),
        ];
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal($"{ControlHostFixture.AdminUser} changed settings for Gate: {Motion}.", row.Description));
    }
}
