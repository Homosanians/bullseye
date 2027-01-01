using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed partial class UsersApiTests
{
    private const string Password = "a-long-enough-password";

    private static readonly string[] LivePlaybackDownload = ["live", "playbackDownload"];
    private static readonly string[] TalkAlone = ["talk"];
    private static readonly string[] PlaybackDownloadOnly = ["playbackDownload"];
    private static readonly string[] LiveAndEditSettings = ["live", "editDeviceSettings"];
    private static readonly string[] GateAndNowhere = ["gate", "nowhere"];
    private static readonly string[] GateOnly = ["gate"];

    [GeneratedRegex(@"^https://[^#]+/#/invite/[A-Za-z0-9_-]{43}$")]
    private static partial Regex InviteLink();

    internal static async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    internal static async Task SignInAdminAsync(ControlHostFixture host, HttpClient? client = null)
    {
        using HttpResponseMessage response = await (client ?? host.Client).PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword });
        response.EnsureSuccessStatusCode();
    }

    /// <summary>Signs in a user the admin made with a password, and makes the change that password forces, so the session reaches the whole app.</summary>
    internal static async Task SignInAndChooseOwnPasswordAsync(HttpClient client, string name)
    {
        (await client.PostAsJsonAsync("api/v1/session", new { username = name, password = Password })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("api/v1/session/password", new { currentPassword = Password, newPassword = "another-long-enough-password" })).EnsureSuccessStatusCode();
    }

    internal static async Task<JsonElement> CreateAsync(HttpClient admin, object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        (HttpStatusCode status, JsonElement answer) = await ReadAsync(await admin.PostAsJsonAsync("api/v1/users", body));
        Assert.Equal(expected, status);
        return answer;
    }

    private static object ViewOnly(string name, string? password = null) => new
    {
        name,
        level = "viewOnly",
        viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
        password,
    };

    private static string ErrorMessage(JsonElement problem, string path) =>
        problem.GetProperty("errors").EnumerateArray().First(error => error.GetProperty("path").GetString() == path).GetProperty("message").GetString()!;

    private static void AddCamera(ControlHostFixture host, string id)
    {
        host.Services.GetRequiredService<CameraStore>().Add(
            new CameraRecord(id, id, "Vendor", "Model", "192.0.2.50", null, null, null, host.Time.GetUtcNow()),
            new CameraSecret("u", "p", new Uri("rtsp://192.0.2.50/live"), null));
    }

    [Fact]
    public async Task The_device_list_holds_only_the_cameras_in_the_callers_view_scope()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        AddCamera(host, "gate");
        AddCamera(host, "yard");
        await SignInAdminAsync(host);
        await CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "noneExcept", cameras = GateOnly }, password = Password });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await SignInAndChooseOwnPasswordAsync(userf, "Userf");

        (_, JsonElement mine) = await ReadAsync(await userf.GetAsync("api/v1/devices"));
        (_, JsonElement all) = await ReadAsync(await host.Client.GetAsync("api/v1/devices"));

        Assert.Equal(["gate"], mine.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()!).ToArray());
        Assert.Equal(2, all.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task A_custom_user_with_no_permission_at_all_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);

        JsonElement problem = await CreateAsync(host.Client, new { name = "Nil", level = "custom", permissions = Array.Empty<string>(), viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password }, HttpStatusCode.UnprocessableEntity);

        Assert.Equal("Choose at least one permission.", ErrorMessage(problem, "permissions"));
    }

    [Fact]
    public async Task Only_an_admin_may_list_make_change_or_delete_users()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);
        JsonElement made = await CreateAsync(host.Client, ViewOnly("Userf", Password));
        string id = made.GetProperty("user").GetProperty("id").GetString()!;
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await SignInAndChooseOwnPasswordAsync(userf, "Userf");

        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{id}") { Content = JsonContent.Create(new { name = "Veronica" }) };
        HttpResponseMessage[] answers =
        [
            await userf.GetAsync("api/v1/users"),
            await userf.PostAsJsonAsync("api/v1/users", ViewOnly("Mallory", Password)),
            await userf.SendAsync(patch),
            await userf.DeleteAsync($"api/v1/users/{id}"),
            await userf.PostAsync($"api/v1/users/{id}/invite", null),
            await userf.PutAsJsonAsync($"api/v1/users/{id}/password", new { newPassword = Password }),
        ];

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode));
        Assert.Equal(2, (await ReadAsync(await host.Client.GetAsync("api/v1/users"))).Body.GetProperty("items").GetArrayLength());

        // But signing out, the device list and the health are any signed-in user's.
        Assert.Equal(HttpStatusCode.OK, (await userf.GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await userf.GetAsync("api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await userf.DeleteAsync("api/v1/session")).StatusCode);
    }

    [Fact]
    public async Task A_user_made_without_a_password_is_invited_and_the_link_carries_the_token_in_the_fragment()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true);
        await SignInAdminAsync(host);

        JsonElement made = await CreateAsync(host.Client, ViewOnly("Userf"));

        Assert.Equal("invited", made.GetProperty("user").GetProperty("status").GetString());
        Assert.Equal("viewOnly", made.GetProperty("user").GetProperty("level").GetString());
        JsonElement invite = made.GetProperty("invite");
        Assert.Matches(InviteLink(), invite.GetProperty("link").GetString());
        Assert.False(invite.GetProperty("emailed").GetBoolean());
        Assert.Equal(host.Time.GetUtcNow().AddHours(72), invite.GetProperty("expiresAt").GetDateTimeOffset());

        // With a password: active, no invite.
        JsonElement withPassword = await CreateAsync(host.Client, ViewOnly("Wim", Password));
        Assert.Equal(JsonValueKind.Null, withPassword.GetProperty("invite").ValueKind);
        Assert.Equal("active", withPassword.GetProperty("user").GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_invite_link_uses_the_public_address_when_one_is_set()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true);
        await SignInAdminAsync(host);
        using HttpResponseMessage saved = await host.Client.PatchAsJsonAsync("api/v1/settings", new { values = new Dictionary<string, object> { ["network.public_url"] = "https://nvr.example" } });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        JsonElement made = await CreateAsync(host.Client, ViewOnly("Userf"));

        Assert.StartsWith("https://nvr.example/#/invite/", made.GetProperty("invite").GetProperty("link").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_custom_set_of_talk_without_live_is_refused_with_a_message_that_names_talk()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.PostAsJsonAsync("api/v1/users", new
        {
            name = "Ty",
            level = "custom",
            permissions = TalkAlone,
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("Talk through the camera needs Live.", ErrorMessage(problem, "permissions"));
    }

    [Fact]
    public async Task A_custom_set_that_breaks_the_nesting_is_refused_on_permissions()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.PostAsJsonAsync("api/v1/users", new
        {
            name = "Cy",
            level = "custom",
            permissions = LivePlaybackDownload,
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("Playback download needs Playback.", ErrorMessage(problem, "permissions"));

        // A custom set may be sent for no other level to matter: a preset ignores it.
        JsonElement preset = await CreateAsync(host.Client, new
        {
            name = "Dee",
            level = "liveOnly",
            permissions = PlaybackDownloadOnly,
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
        });
        Assert.Equal(["live"], preset.GetProperty("user").GetProperty("permissions").EnumerateArray().Select(each => each.GetString()));
    }

    [Fact]
    public async Task A_scope_naming_a_camera_that_does_not_exist_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);
        AddCamera(host, "gate");

        (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.PostAsJsonAsync("api/v1/users", new
        {
            name = "Cy",
            level = "viewOnly",
            viewScope = new { kind = "noneExcept", cameras = GateAndNowhere },
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        string message = ErrorMessage(problem, "viewScope");
        Assert.DoesNotContain("nowhere", message, StringComparison.Ordinal);

        JsonElement fine = await CreateAsync(host.Client, new { name = "Dee", level = "viewOnly", viewScope = new { kind = "noneExcept", cameras = GateOnly } });
        Assert.Equal(["gate"], fine.GetProperty("user").GetProperty("viewScope").GetProperty("cameras").EnumerateArray().Select(each => each.GetString()));
    }

    [Fact]
    public async Task An_e_mail_already_used_is_refused_whatever_its_case()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);
        await CreateAsync(host.Client, new { name = "Ann", email = "ann@example.com", level = "liveOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } });

        (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.PostAsJsonAsync("api/v1/users", new
        {
            name = "Bob",
            email = "ANN@Example.COM",
            level = "liveOnly",
            viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() },
        }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.DoesNotContain("example", ErrorMessage(problem, "email"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_last_admin_cannot_be_demoted_disabled_or_deleted()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);
        string me = (await ReadAsync(await host.Client.GetAsync("api/v1/users"))).Body.GetProperty("items")[0].GetProperty("id").GetString()!;

        async Task<(HttpStatusCode, string?)> Patch(object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{me}") { Content = JsonContent.Create(body) };
            (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.SendAsync(request));
            return (status, status == HttpStatusCode.Conflict ? problem.GetProperty("type").GetString() : null);
        }

        const string lastAdmin = "urn:bullseye:problem:last-admin";
        Assert.Equal((HttpStatusCode.Conflict, lastAdmin), await Patch(new { disabled = true }));
        Assert.Equal((HttpStatusCode.Conflict, lastAdmin), await Patch(new { level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } }));
        Assert.Equal((HttpStatusCode.Conflict, lastAdmin), await Patch(new { level = "custom", permissions = LiveAndEditSettings, viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } }));
        (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.DeleteAsync($"api/v1/users/{me}"));
        Assert.Equal((HttpStatusCode.Conflict, lastAdmin), (status, problem.GetProperty("type").GetString()));

        // Still signed in and still an admin.
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("api/v1/users")).StatusCode);
    }

    [Fact]
    public async Task An_admin_cannot_delete_themselves()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);
        string me = (await ReadAsync(await host.Client.GetAsync("api/v1/users"))).Body.GetProperty("items")[0].GetProperty("id").GetString()!;
        await CreateAsync(host.Client, new { name = "Second", level = "full", password = Password });

        (HttpStatusCode status, JsonElement problem) = await ReadAsync(await host.Client.DeleteAsync($"api/v1/users/{me}"));

        Assert.Equal((HttpStatusCode.Conflict, "urn:bullseye:problem:cannot-delete-yourself"), (status, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task Changing_a_level_ends_the_sessions_and_an_e_mail_can_be_removed_with_null()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await SignInAdminAsync(host);
        JsonElement made = await CreateAsync(host.Client, new { name = "Userf", email = "userf@example.com", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password });
        string id = made.GetProperty("user").GetProperty("id").GetString()!;
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await SignInAndChooseOwnPasswordAsync(userf, "Userf");
        Assert.Equal(HttpStatusCode.OK, (await userf.GetAsync("api/v1/devices")).StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{id}") { Content = JsonContent.Create(new { level = "liveOnly" }) };
        (HttpStatusCode status, JsonElement changed) = await ReadAsync(await host.Client.SendAsync(request));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("liveOnly", changed.GetProperty("level").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await userf.GetAsync("api/v1/devices")).StatusCode);

        using var clear = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{id}") { Content = JsonContent.Create(new { email = (string?)null }) };
        (_, JsonElement cleared) = await ReadAsync(await host.Client.SendAsync(clear));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("email").ValueKind);

        using var keep = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{id}") { Content = JsonContent.Create(new { name = "Veronica" }) };
        (_, JsonElement kept) = await ReadAsync(await host.Client.SendAsync(keep));
        Assert.Equal("Veronica", kept.GetProperty("name").GetString());
        // What a change does not name stays as it was.
        Assert.Equal("liveOnly", kept.GetProperty("level").GetString());
        Assert.Equal("allExcept", kept.GetProperty("viewScope").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task An_admin_sets_a_password_and_the_user_must_change_it_and_a_new_invite_replaces_the_old()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true);
        await SignInAdminAsync(host);
        JsonElement made = await CreateAsync(host.Client, ViewOnly("Userf"));
        string id = made.GetProperty("user").GetProperty("id").GetString()!;
        string first = made.GetProperty("invite").GetProperty("link").GetString()!;

        (HttpStatusCode status, JsonElement second) = await ReadAsync(await host.Client.PostAsync($"api/v1/users/{id}/invite", null));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEqual(first, second.GetProperty("link").GetString());
        using HttpResponseMessage oldInvite = await host.NewBrowser().PostAsJsonAsync("api/v1/invites/inspect", new { token = first[(first.LastIndexOf('/') + 1)..] });
        Assert.Equal(HttpStatusCode.NotFound, oldInvite.StatusCode);

        using HttpResponseMessage set = await host.Client.PutAsJsonAsync($"api/v1/users/{id}/password", new { newPassword = Password });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        (_, JsonElement session) = await ReadAsync(await userf.PostAsJsonAsync("api/v1/session", new { username = "Userf", password = Password }));
        Assert.True(session.GetProperty("me").GetProperty("mustChangePassword").GetBoolean());

        using HttpResponseMessage weak = await host.Client.PutAsJsonAsync($"api/v1/users/{id}/password", new { newPassword = "short" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsync("api/v1/users/nobody/invite", null)).StatusCode);
    }

    [Fact]
    public async Task No_answer_or_log_line_holds_a_password_or_an_invite_token_after_creation()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: true);
        await SignInAdminAsync(host);
        const string secret = "marker-password-7QzX";

        JsonElement withPassword = await CreateAsync(host.Client, ViewOnly("Wim", secret));
        JsonElement invited = await CreateAsync(host.Client, ViewOnly("Userf"));
        string token = invited.GetProperty("invite").GetProperty("link").GetString()![(invited.GetProperty("invite").GetProperty("link").GetString()!.LastIndexOf('/') + 1)..];
        string everyAnswer = withPassword.GetRawText();
        everyAnswer += (await host.Client.GetStringAsync("api/v1/users")) + invited.GetProperty("user").GetRawText();
        using var patch = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/users/{invited.GetProperty("user").GetProperty("id").GetString()}") { Content = JsonContent.Create(new { name = "Verona" }) };
        everyAnswer += await (await host.Client.SendAsync(patch)).Content.ReadAsStringAsync();
        (await host.Client.PostAsJsonAsync("api/v1/invites/accept", new { token, password = secret + "-2" })).EnsureSuccessStatusCode();
        (await host.NewBrowser().PostAsJsonAsync("api/v1/invites/accept", new { token = "x" + token, password = secret })).Dispose();

        Assert.DoesNotContain(secret, everyAnswer, StringComparison.Ordinal);
        Assert.DoesNotContain(token, everyAnswer, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(token, host.Logs.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", host.Logs.Text, StringComparison.Ordinal);
    }
}
