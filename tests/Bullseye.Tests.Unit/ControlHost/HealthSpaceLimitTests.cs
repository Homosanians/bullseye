using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>retention-limit-unreachable</c> for a fixed size is a health warning only when the size fit the disk when it was saved
/// a size that was already over when saved is the Settings row's to say. The figures all differ: the disk
/// holds 508.7 GB when saved, then 450 GB once other data grew; the sizes are 500 and 512 GB.
/// </summary>
public sealed class HealthSpaceLimitTests
{
    private const long Holds = 508_700_000_000;
    private const long HoldsLater = 450_000_000_000;
    private const long Fits = 500_000_000_000;
    private const long Over = 512_000_000_000;
    private static readonly string[] InheritBytes = [SettingPaths.SpaceLimitBytes];

    private static async Task<ControlHostFixture> HostAsync(long? holds)
    {
        ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        host.Media.Status.Storage = holds is long figure
            ? new Wire.StorageStatus { LimitBytes = 400_000_000_000, UsedBytes = 300_000_000_000, FilesystemBytes = figure }
            : new Wire.StorageStatus { LimitBytes = 400_000_000_000, UsedBytes = 300_000_000_000 };
        await host.SyncAsync();
        return host;
    }

    private static async Task SaveAsync(ControlHostFixture host, object body)
    {
        using HttpResponseMessage response = await host.Client.PatchAsJsonAsync("api/v1/settings", body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task SaveBytesAsync(ControlHostFixture host, long bytes) =>
        SaveAsync(host, new { values = new Dictionary<string, object> { [SettingPaths.SpaceLimitBytes] = bytes } });

    /// <summary>The disk now holds less than the limit: the media core caps it and says so.</summary>
    private static async Task DiskShrinksAsync(ControlHostFixture host, long limit, long holds = HoldsLater)
    {
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = holds, UsedBytes = holds, FilesystemBytes = holds, LimitCapped = true };
        host.Media.Status.Alerts.Add(new Wire.Alert
        {
            Kind = AlertKinds.RetentionLimitUnreachable,
            Severity = Wire.AlertSeverity.Warning,
            Message = $"The space limit is {limit / 1_000_000_000} GB, but this disk holds at most {holds / 1_000_000_000} GB of recordings.",
        });
        await host.SyncAsync();
    }

    private static async Task<bool> WarnsAsync(ControlHostFixture host)
    {
        JsonElement health = JsonDocument.Parse(await host.Client.GetStringAsync("api/v1/health")).RootElement;
        return health.GetProperty("alerts").EnumerateArray().Any(alert => alert.GetProperty("kind").GetString() == AlertKinds.RetentionLimitUnreachable);
    }

    [Fact]
    public async Task A_size_that_fit_when_saved_is_a_health_warning_once_other_data_leaves_less_room()
    {
        await using ControlHostFixture host = await HostAsync(Holds);
        await SaveBytesAsync(host, Fits);

        await DiskShrinksAsync(host, Fits);

        Assert.True(await WarnsAsync(host));
    }

    [Fact]
    public async Task A_size_with_no_record_of_fitting_counts_as_over_when_saved_and_is_no_health_warning()
    {
        // The ruling: the owner's 512 GB was saved before any record was kept, so it counts as over when saved.
        await using ControlHostFixture host = await HostAsync(Holds);
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(new Dictionary<string, JsonElement> { [SettingPaths.SpaceLimitBytes] = JsonSerializer.SerializeToElement(Over) });

        await DiskShrinksAsync(host, Over, Holds);

        Assert.False(await WarnsAsync(host));
    }

    [Fact]
    public async Task A_size_saved_while_the_disk_figure_is_not_known_has_no_record_of_fitting()
    {
        await using ControlHostFixture host = await HostAsync(Holds);
        await SaveBytesAsync(host, Fits);
        host.Media.Status.Storage = new Wire.StorageStatus { LimitBytes = 400_000_000_000, UsedBytes = 300_000_000_000 };
        await host.SyncAsync();

        // Saved again, the record of the 500 GB that fit goes: this save is not known to fit.
        await SaveBytesAsync(host, 490_000_000_000);
        await DiskShrinksAsync(host, 490_000_000_000);

        Assert.False(await WarnsAsync(host));
    }

    [Fact]
    public async Task A_record_of_fitting_does_not_outlive_its_size_when_the_same_size_comes_back_unchecked()
    {
        await using ControlHostFixture host = await HostAsync(Holds);
        await SaveBytesAsync(host, Fits);
        await SaveAsync(host, new { inherit = InheritBytes });

        // The same 500 GB again, through a save that measured nothing: the old record must not vouch for it.
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(new Dictionary<string, JsonElement> { [SettingPaths.SpaceLimitBytes] = JsonSerializer.SerializeToElement(Fits) });
        await DiskShrinksAsync(host, Fits);

        Assert.False(await WarnsAsync(host));
    }

    [Fact]
    public async Task A_share_of_the_disk_keeps_its_health_warning_with_no_record()
    {
        await using ControlHostFixture host = await HostAsync(Holds);
        await SaveAsync(host, new { values = new Dictionary<string, object> { [SettingPaths.SpaceLimitPercent] = 95 } });

        await DiskShrinksAsync(host, 483_000_000_000);

        Assert.True(await WarnsAsync(host));
    }

    [Fact]
    public async Task No_room_at_all_beside_the_other_data_is_a_health_warning_whatever_size_was_saved()
    {
        // Finding 1: the disk keeps nothing for recordings. That is never the size being too big; it is the disk.
        await using ControlHostFixture host = await HostAsync(Holds);
        host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(new Dictionary<string, JsonElement> { [SettingPaths.SpaceLimitBytes] = JsonSerializer.SerializeToElement(Over) });

        await DiskShrinksAsync(host, Over, 0);

        Assert.True(await WarnsAsync(host));
    }
}
