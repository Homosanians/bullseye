using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>1h Task 10: the jurisdiction presets through the settings API (D12): suggest and warn, never lock.</summary>
public class PrivacyPresetsApiTests
{
    private static async Task<ControlHostFixture> HostAsync()
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord("gate", "Gate", "CameraSim", "H264 Dual", "192.0.2.10", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret(string.Empty, string.Empty, new Uri("rtsp://192.0.2.10/main"), new Uri("rtsp://192.0.2.10/sub")));
        return host;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PatchAsync(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PatchAsJsonAsync("api/v1/" + path, body);
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> SetAsync(HttpClient client, string path, Dictionary<string, object?> values, bool? confirm = null) =>
        PatchAsync(client, path, confirm is null ? new { values } : new { values, confirmBeyondPreset = confirm });

    private static async Task<JsonElement> GetAsync(HttpClient client, string path) =>
        JsonDocument.Parse(await client.GetStringAsync("api/v1/" + path)).RootElement.Clone();

    private static string Raw(JsonElement settings, string path) =>
        settings.GetProperty("values").EnumerateArray().Single(value => value.GetProperty("path").GetString() == path).GetProperty("value").GetRawText();

    [Fact]
    public async Task The_presets_are_listed_unverified_with_their_values_sources_and_the_notice()
    {
        await using ControlHostFixture host = await HostAsync();

        JsonElement presets = await GetAsync(host.Client, "privacy/presets");

        Assert.Contains("responsible", presets.GetProperty("notice").GetString(), StringComparison.Ordinal);
        JsonElement[] all = [.. presets.GetProperty("presets").EnumerateArray()];
        Assert.Equal(["eu-gdpr", "uk-gdpr", "us-il-bipa"], all.Select(preset => preset.GetProperty("id").GetString()));
        Assert.All(all, preset =>
        {
            Assert.False(preset.GetProperty("verified").GetBoolean());
            Assert.False(preset.GetProperty("hostedSearch").GetBoolean());
            Assert.NotEmpty(preset.GetProperty("sources").EnumerateArray());
            Assert.Equal(3, preset.GetProperty("values").GetArrayLength());
        });
    }

    [Fact]
    public async Task Choosing_a_preset_changes_only_values_still_at_their_starting_value()
    {
        await using ControlHostFixture host = await HostAsync();
        await SetAsync(host.Client, "settings", new() { [SettingPaths.FaceEmbeddingDays] = 2 });

        (HttpStatusCode status, JsonElement settings) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu-gdpr" });

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("3", Raw(settings, SettingPaths.UnknownFaceDays));
        Assert.Equal("2", Raw(settings, SettingPaths.FaceEmbeddingDays));
        Assert.Equal("false", Raw(settings, SettingPaths.Audio));

        // Moving on to another preset: the value the first one set follows; the one set by hand stays.
        (_, JsonElement moved) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "us-il-bipa" });
        Assert.Equal(("0", "2"), (Raw(moved, SettingPaths.UnknownFaceDays), Raw(moved, SettingPaths.FaceEmbeddingDays)));
    }

    [Fact]
    public async Task A_value_sent_with_the_choice_wins_over_the_preset()
    {
        await using ControlHostFixture host = await HostAsync();

        (HttpStatusCode status, JsonElement settings) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu-gdpr", [SettingPaths.UnknownFaceDays] = 1 });

        Assert.Equal((HttpStatusCode.OK, "1"), (status, Raw(settings, SettingPaths.UnknownFaceDays)));
    }

    [Fact]
    public async Task No_preset_changes_nothing()
    {
        await using ControlHostFixture host = await HostAsync();
        await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu-gdpr" });

        (_, JsonElement settings) = await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "none" });
        (HttpStatusCode longer, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.UnknownFaceDays] = "indefinite", [SettingPaths.Audio] = true });

        Assert.Equal("3", Raw(settings, SettingPaths.UnknownFaceDays));
        Assert.Equal(HttpStatusCode.OK, longer);
    }

    [Fact]
    public async Task Saving_beyond_the_preset_without_confirmation_answers_409()
    {
        await using ControlHostFixture host = await HostAsync();
        await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu-gdpr" });

        (HttpStatusCode global, JsonElement problem) = await SetAsync(host.Client, "settings", new() { [SettingPaths.UnknownFaceDays] = 30 });
        (HttpStatusCode camera, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.Audio] = true });
        (HttpStatusCode refusedConfirm, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.FaceEmbeddingDays] = 0 }, confirm: false);
        (HttpStatusCode within, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.UnknownFaceDays] = 2 });

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.Conflict, HttpStatusCode.OK), (global, camera, refusedConfirm, within));
        Assert.Equal(Problems.BeyondPreset, problem.GetProperty("type").GetString());
        Assert.Equal([SettingPaths.UnknownFaceDays], problem.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        JsonElement saved = await GetAsync(host.Client, "settings");
        Assert.Equal(("2", "3"), (Raw(saved, SettingPaths.UnknownFaceDays), Raw(saved, SettingPaths.FaceEmbeddingDays)));
        Assert.Equal("false", Raw(await GetAsync(host.Client, "devices/gate/settings"), SettingPaths.Audio));
    }

    [Fact]
    public async Task Going_beyond_is_audited_with_user_setting_and_both_values()
    {
        await using ControlHostFixture host = await HostAsync();
        await AuditHooksTests.StartAuditAsync(host);
        await SetAsync(host.Client, "settings", new() { [SettingPaths.Jurisdiction] = "eu-gdpr" });

        (HttpStatusCode global, _) = await SetAsync(host.Client, "settings", new() { [SettingPaths.UnknownFaceDays] = 30 }, confirm: true);
        (HttpStatusCode camera, _) = await SetAsync(host.Client, "devices/gate/settings", new() { [SettingPaths.Audio] = true }, confirm: true);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (global, camera));
        IReadOnlyList<StoredAudit> audit = await AuditHooksTests.FlushAuditAsync(host);
        StoredAudit days = Assert.Single(audit, entry => entry.Target == SettingPaths.UnknownFaceDays);
        Assert.Equal(("settings_changed", "admin", (string?)null), (days.Action, days.ActorName, days.CameraId));
        Assert.Contains("from 3 days to 30 days", days.Description, StringComparison.Ordinal);
        Assert.Contains("European Union (GDPR)", days.Description, StringComparison.Ordinal);
        StoredAudit sound = Assert.Single(audit, entry => entry.Target == SettingPaths.Audio);
        Assert.Equal("gate", sound.CameraId);
        Assert.Contains("from off to on", sound.Description, StringComparison.Ordinal);

        // The choice itself is audited with what it set.
        StoredAudit chosen = Assert.Single(audit, entry => entry.Target == SettingPaths.Jurisdiction);
        Assert.Contains("analysis.unknown_face_days from 14 days to 3 days", chosen.Description, StringComparison.Ordinal);
    }
}
