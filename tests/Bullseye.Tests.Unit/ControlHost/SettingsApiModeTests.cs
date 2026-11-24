using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// <c>/api/v1/settings/modes/{modeId}</c> (modes plan, Task 4): a mode's own values, for admins. Only <c>autotrack.enabled</c> varies by mode. The other
/// settings screens show the stored values, never the active mode's.
/// </summary>
public sealed class SettingsApiModeTests
{
    private const string Away = "api/v1/settings/modes/away";
    private const string Home = "api/v1/settings/modes/home";

    private static StringContent Body(object values) => new(JsonSerializer.Serialize(new { values }), System.Text.Encoding.UTF8, "application/json");

    private static JsonElement Setting(JsonElement model, string path) =>
        model.GetProperty("values").EnumerateArray().Single(setting => setting.GetProperty("path").GetString() == path);

    [Fact]
    public async Task A_new_server_has_no_mode_values()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement home) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Home));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("home", home.GetProperty("mode").GetString());
        Assert.Empty(home.GetProperty("values").EnumerateObject());
    }

    [Fact]
    public async Task A_put_replaces_the_modes_values_and_leaving_one_out_takes_it_away()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode saved, JsonElement away) = await UsersApiTests.ReadAsync(await host.Client.PutAsync(Away, Body(new Dictionary<string, object> { ["autotrack.enabled"] = true })));
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.True(away.GetProperty("values").GetProperty("autotrack.enabled").GetBoolean());
        Assert.True(host.Services.GetRequiredService<ModeStore>().Layer(BuiltInModes.Away)!.AutotrackEnabled);

        (_, JsonElement read) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Away));
        Assert.True(read.GetProperty("values").GetProperty("autotrack.enabled").GetBoolean());

        (_, JsonElement cleared) = await UsersApiTests.ReadAsync(await host.Client.PutAsync(Away, Body(new Dictionary<string, object>())));
        Assert.Empty(cleared.GetProperty("values").EnumerateObject());
        Assert.Null(host.Services.GetRequiredService<ModeStore>().Layer(BuiltInModes.Away)!.AutotrackEnabled);
    }

    [Fact]
    public async Task ShowsLayerValuesWithoutMode()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await host.Client.PutAsync(Away, Body(new Dictionary<string, object> { ["autotrack.enabled"] = true }));
        host.Services.GetRequiredService<ModeClock>().Switch(BuiltInModes.Away, ManualHold.Indefinite, new ModeActor(ModeActor.User, "user-anna", "Anna"));

        (_, JsonElement global) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/settings"));

        // Away is on and switches autotrack on, yet the global layer shows its own value: off, by default.
        JsonElement enabled = Setting(global, SettingPaths.AutotrackEnabled);
        Assert.False(enabled.GetProperty("value").GetBoolean());
        Assert.Equal("default", enabled.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Only_autotrack_enabled_varies_by_mode_and_a_value_is_checked()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode other, JsonElement otherProblem) = await UsersApiTests.ReadAsync(await host.Client.PutAsync(Away, Body(new Dictionary<string, object> { ["recording.mode"] = "never" })));
        (HttpStatusCode wrong, JsonElement wrongProblem) = await UsersApiTests.ReadAsync(await host.Client.PutAsync(Away, Body(new Dictionary<string, object> { ["autotrack.enabled"] = "yes" })));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, other);
        Assert.Equal("recording.mode", otherProblem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong);
        Assert.Equal("autotrack.enabled", wrongProblem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Null(host.Services.GetRequiredService<ModeStore>().Layer(BuiltInModes.Away));
    }

    [Fact]
    public async Task An_unknown_mode_is_not_found_and_only_admins_may_read_or_save()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "Vera",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient vera = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(vera, "Vera");

        (HttpStatusCode unknown, _) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/settings/modes/night"));
        (HttpStatusCode unknownPut, _) = await UsersApiTests.ReadAsync(await host.Client.PutAsync("api/v1/settings/modes/night", Body(new Dictionary<string, object>())));
        (HttpStatusCode read, _) = await UsersApiTests.ReadAsync(await vera.GetAsync(Away));
        (HttpStatusCode save, _) = await UsersApiTests.ReadAsync(await vera.PutAsync(Away, Body(new Dictionary<string, object> { ["autotrack.enabled"] = true })));

        Assert.Equal(HttpStatusCode.NotFound, unknown);
        Assert.Equal(HttpStatusCode.NotFound, unknownPut);
        Assert.Equal(HttpStatusCode.Forbidden, read);
        Assert.Equal(HttpStatusCode.Forbidden, save);
    }
}
