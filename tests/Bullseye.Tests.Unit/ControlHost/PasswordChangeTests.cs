using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class PasswordChangeTests
{
    private const string Admin = ControlHostFixture.AdminUser;
    private const string Old = ControlHostFixture.AdminPassword;
    private const string New = "a-brand-new-password";

    private static Task<HttpResponseMessage> Change(HttpClient client, string current, string next) =>
        client.PutAsJsonAsync("api/v1/session/password", new { currentPassword = current, newPassword = next });

    [Fact]
    public async Task A_user_changes_their_password_with_the_current_one_and_keeps_this_session_only()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        HttpClient other = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAdminAsync(host, other);

        using HttpResponseMessage changed = await Change(host.Client, Old, New);

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("api/v1/devices")).StatusCode);
        HttpClient fresh = host.NewBrowser(IPAddress.Parse("192.0.2.21"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fresh.PostAsJsonAsync("api/v1/session", new { username = Admin, password = Old })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fresh.PostAsJsonAsync("api/v1/session", new { username = Admin, password = New })).StatusCode);
    }

    [Fact]
    public async Task A_new_password_the_rules_refuse_is_a_422_on_new_password_and_changes_nothing()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await Change(host.Client, Old, "short"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("newPassword", problem.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.Equal(HttpStatusCode.OK, (await host.NewBrowser(IPAddress.Parse("192.0.2.21")).PostAsJsonAsync("api/v1/session", new { username = Admin, password = Old })).StatusCode);
    }

    [Fact]
    public async Task A_wrong_current_password_is_refused_and_counted_by_the_throttle()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await Change(host.Client, "not-the-password-1", New));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "urn:bullseye:problem:sign-in-refused"), (status, problem.GetProperty("type").GetString()));

        // The browser has signed in before, so its attempts are counted apart from its address; enough wrong ones are turned away with Retry-After.
        HttpResponseMessage? turnedAway = null;
        for (int attempt = 0; attempt < 12 && turnedAway is null; attempt++)
        {
            HttpResponseMessage response = await Change(host.Client, "not-the-password-1", New);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                turnedAway = response;
            }
            else
            {
                response.Dispose();
            }
        }

        Assert.NotNull(turnedAway);
        Assert.True(turnedAway.Headers.RetryAfter is not null);

        // The right one is turned away too while the wait lasts, and the password is unchanged.
        using HttpResponseMessage right = await Change(host.Client, Old, New);
        Assert.Equal(HttpStatusCode.TooManyRequests, right.StatusCode);
        Assert.DoesNotContain("not-the-password-1", host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_who_must_change_their_password_can_reach_only_the_session_routes()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "first-set-by-admin" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        (_, JsonElement session) = await UsersApiTests.ReadAsync(await userf.PostAsJsonAsync("api/v1/session", new { username = "Userf", password = "first-set-by-admin" }));
        Assert.True(session.GetProperty("me").GetProperty("mustChangePassword").GetBoolean());

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/devices"));
        Assert.Equal((HttpStatusCode.Forbidden, "urn:bullseye:problem:password-change-required"), (status, problem.GetProperty("type").GetString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await userf.GetAsync("api/v1/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await userf.GetAsync("api/v1/session")).StatusCode);

        // The change-password screen's own words.
        Assert.Equal(HttpStatusCode.OK, (await userf.GetAsync("api/v1/i18n/en/core.json")).StatusCode);

        // A write is refused by the gate, not by what Userf may do: the answer is the gate's.
        (HttpStatusCode created, JsonElement createdProblem) = await UsersApiTests.ReadAsync(await userf.PostAsJsonAsync("api/v1/users", new { name = "Mallory", level = "viewOnly", password = "some-long-password" }));
        Assert.Equal((HttpStatusCode.Forbidden, "urn:bullseye:problem:password-change-required"), (created, createdProblem.GetProperty("type").GetString()));
        (HttpStatusCode deleted, JsonElement deletedProblem) = await UsersApiTests.ReadAsync(await userf.DeleteAsync("api/v1/devices/gate"));
        Assert.Equal((HttpStatusCode.Forbidden, "urn:bullseye:problem:password-change-required"), (deleted, deletedProblem.GetProperty("type").GetString()));

        using HttpResponseMessage changed = await Change(userf, "first-set-by-admin", "chosen-by-userf-1");
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await userf.GetAsync("api/v1/devices")).StatusCode);
        (_, JsonElement after) = await UsersApiTests.ReadAsync(await userf.GetAsync("api/v1/session"));
        Assert.False(after.GetProperty("me").GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(made.GetProperty("user").GetProperty("id").GetString(), after.GetProperty("me").GetProperty("id").GetString());
    }

    [Fact]
    public async Task A_user_who_must_change_their_password_can_still_sign_out()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await UsersApiTests.SignInAdminAsync(host);
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "liveOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = "first-set-by-admin" });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        (await userf.PostAsJsonAsync("api/v1/session", new { username = "Userf", password = "first-set-by-admin" })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.NoContent, (await userf.DeleteAsync("api/v1/session")).StatusCode);
        Assert.NotNull(SessionMiddleware.CookieName);
    }

    [Fact]
    public async Task The_session_answer_says_who_is_signed_in_with_every_permission_for_an_admin()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        (_, JsonElement signedOut) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/session"));
        Assert.Equal(JsonValueKind.Null, signedOut.GetProperty("me").ValueKind);

        await UsersApiTests.SignInAdminAsync(host);
        (_, JsonElement session) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/session"));
        JsonElement me = session.GetProperty("me");

        Assert.Equal(("admin", "full", true, false), (me.GetProperty("name").GetString(), me.GetProperty("level").GetString(), me.GetProperty("isAdmin").GetBoolean(), me.GetProperty("mustChangePassword").GetBoolean()));
        Assert.Equal(Bullseye.Control.Domain.Access.PermissionRules.WireNames(Bullseye.Control.Domain.Access.Permissions.All), me.GetProperty("permissions").EnumerateArray().Select(name => name.GetString()!));
        Assert.Equal(JsonValueKind.Null, me.GetProperty("email").ValueKind);
    }
}
