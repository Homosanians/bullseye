using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A person's own preferences: the theme and the language follow the account, one row per user, read and written only
/// under the signed-in user. No route takes a user id, so one user can neither read nor change another's.
/// </summary>
public sealed class PreferencesApiTests
{
    private const string Preferences = "api/v1/me/preferences";

    private static async Task<HttpClient> VeraAsync(ControlHostFixture host, string name = "Vera", string address = "192.0.2.30")
    {
        await UsersApiTests.CreateAsync(host.Client, new
        {
            name,
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        HttpClient client = host.NewBrowser(IPAddress.Parse(address));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(client, name);
        return client;
    }

    [Fact]
    public async Task A_user_with_none_saved_reads_no_theme_and_no_language()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement mine) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Preferences));

        Assert.Equal(HttpStatusCode.OK, status);
        // Null: never chosen on the server, so the first browser's choice is moved here once.
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("theme").ValueKind);
        Assert.Equal(JsonValueKind.Null, mine.GetProperty("language").ValueKind);
    }

    [Fact]
    public async Task Each_user_reads_and_writes_only_their_own_row()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient vera = await VeraAsync(host);
        HttpClient ivan = await VeraAsync(host, "Ivan", "192.0.2.31");

        (HttpStatusCode saved, JsonElement veras) = await UsersApiTests.ReadAsync(await vera.PutAsJsonAsync(Preferences, new { theme = "dark" }));
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.Equal("dark", veras.GetProperty("theme").GetString());
        await ivan.PutAsJsonAsync(Preferences, new { theme = "light" });

        // Each reads their own; the admin, who saved nothing, still has none.
        (_, JsonElement again) = await UsersApiTests.ReadAsync(await vera.GetAsync(Preferences));
        Assert.Equal("dark", again.GetProperty("theme").GetString());
        (_, JsonElement ivans) = await UsersApiTests.ReadAsync(await ivan.GetAsync(Preferences));
        Assert.Equal("light", ivans.GetProperty("theme").GetString());
        (_, JsonElement admins) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Preferences));
        Assert.Equal(JsonValueKind.Null, admins.GetProperty("theme").ValueKind);
    }

    [Fact]
    public async Task No_route_reaches_another_users_preferences()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "Vera",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        string veraId = made.GetProperty("user").GetProperty("id").GetString()!;

        // Not even an admin: a user id in the path or the body is no way in.
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"api/v1/users/{veraId}/preferences")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PutAsJsonAsync($"api/v1/users/{veraId}/preferences", new { theme = "dark" })).StatusCode);
        await host.Client.PutAsJsonAsync(Preferences, new { theme = "dark", userId = veraId });
        HttpClient vera = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(vera, "Vera");
        (_, JsonElement veras) = await UsersApiTests.ReadAsync(await vera.GetAsync(Preferences));
        Assert.Equal(JsonValueKind.Null, veras.GetProperty("theme").ValueKind);
    }

    [Fact]
    public async Task Signed_out_is_401()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        HttpClient stranger = host.NewBrowser(IPAddress.Parse("192.0.2.33"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(Preferences)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PutAsJsonAsync(Preferences, new { theme = "dark" })).StatusCode);
    }

    [Fact]
    public async Task What_a_save_leaves_out_is_kept_and_an_unknown_value_is_422_by_field()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await host.Client.PutAsJsonAsync(Preferences, new { theme = "dark", language = "en" });

        (_, JsonElement kept) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Preferences, new { theme = "system" }));
        Assert.Equal("system", kept.GetProperty("theme").GetString());
        Assert.Equal("en", kept.GetProperty("language").GetString());

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await host.Client.PutAsJsonAsync(Preferences, new { theme = "purple", language = "klingon" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Contains("theme", problem.GetRawText(), StringComparison.Ordinal);
        Assert.Contains("language", problem.GetRawText(), StringComparison.Ordinal);
    }
}
