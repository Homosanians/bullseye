using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A person's own preferences: the theme and the language follow the account, one row per user, read and written only
/// under the signed-in user. No route takes a user id, so one user can neither read nor change another's.
/// </summary>
public sealed class PreferencesApiTests
{
    private const string Preferences = "api/v1/me/preferences";

    private static async Task<HttpClient> UserAsync(ControlHostFixture host, string name = "usera", string address = "192.0.2.30")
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
        HttpClient userA = await UserAsync(host);
        HttpClient userB = await UserAsync(host, "userb", "192.0.2.31");

        (HttpStatusCode saved, JsonElement userAs) = await UsersApiTests.ReadAsync(await userA.PutAsJsonAsync(Preferences, new { theme = "dark" }));
        Assert.Equal(HttpStatusCode.OK, saved);
        Assert.Equal("dark", userAs.GetProperty("theme").GetString());
        await userB.PutAsJsonAsync(Preferences, new { theme = "light" });

        // Each reads their own; the admin, who saved nothing, still has none.
        (_, JsonElement again) = await UsersApiTests.ReadAsync(await userA.GetAsync(Preferences));
        Assert.Equal("dark", again.GetProperty("theme").GetString());
        (_, JsonElement userBs) = await UsersApiTests.ReadAsync(await userB.GetAsync(Preferences));
        Assert.Equal("light", userBs.GetProperty("theme").GetString());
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
            name = "usera",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        string userAId = made.GetProperty("user").GetProperty("id").GetString()!;

        // Not even an admin: a user id in the path or the body is no way in.
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync($"api/v1/users/{userAId}/preferences")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PutAsJsonAsync($"api/v1/users/{userAId}/preferences", new { theme = "dark" })).StatusCode);
        await host.Client.PutAsJsonAsync(Preferences, new { theme = "dark", userId = userAId });
        HttpClient userA = host.NewBrowser(IPAddress.Parse("192.0.2.32"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userA, "usera");
        (_, JsonElement userAs) = await UsersApiTests.ReadAsync(await userA.GetAsync(Preferences));
        Assert.Equal(JsonValueKind.Null, userAs.GetProperty("theme").ValueKind);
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

    [Fact]
    public async Task A_body_over_the_limit_is_413()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        using var body = new StringContent($$"""{"theme":"dark","pad":"{{new string('x', 8 * 1024)}}"}""", System.Text.Encoding.UTF8, "application/json");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await host.Client.PutAsync(Preferences, body)).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_user_deletes_their_row()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new
        {
            name = "usera",
            level = "viewOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
            password = "a-long-enough-password",
        });
        string id = made.GetProperty("user").GetProperty("id").GetString()!;
        HttpClient userA = host.NewBrowser(IPAddress.Parse("192.0.2.34"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userA, "usera");
        await userA.PutAsJsonAsync(Preferences, new { theme = "dark" });
        Assert.Equal(1, Rows(host, id));

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.DeleteAsync($"api/v1/users/{id}")).StatusCode);

        Assert.Equal(0, Rows(host, id));
    }

    [Fact]
    public async Task The_session_carries_the_account_theme_so_the_first_paint_has_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        (_, JsonElement before) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/session"));
        Assert.Equal(JsonValueKind.Null, before.GetProperty("me").GetProperty("theme").ValueKind);

        await host.Client.PutAsJsonAsync(Preferences, new { theme = "dark" });

        (_, JsonElement after) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/session"));
        Assert.Equal("dark", after.GetProperty("me").GetProperty("theme").GetString());
    }

    [Fact]
    public async Task Saves_of_different_fields_at_once_keep_both()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        for (int round = 0; round < 10; round++)
        {
            string theme = round % 2 == 0 ? "dark" : "light";
            await Task.WhenAll(
                host.Client.PutAsJsonAsync(Preferences, new { theme }),
                host.Client.PutAsJsonAsync(Preferences, new { language = "en" }));

            (_, JsonElement mine) = await UsersApiTests.ReadAsync(await host.Client.GetAsync(Preferences));
            Assert.Equal(theme, mine.GetProperty("theme").GetString());
            Assert.Equal("en", mine.GetProperty("language").GetString());
        }
    }

    private static long Rows(ControlHostFixture host, string userId)
    {
        using Microsoft.Data.Sqlite.SqliteConnection connection = host.Services.GetRequiredService<Bullseye.Control.Host.Store.ControlDatabase>().Connect();
        using Microsoft.Data.Sqlite.SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM user_preferences WHERE user_id = $user;";
        command.Parameters.AddWithValue("$user", userId);
        return (long)command.ExecuteScalar()!;
    }
}
