using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class InvitesApiTests
{
    private const string Password = "a-long-enough-password";

    private static async Task<(string Id, string Token)> InviteAsync(ControlHostFixture host, string name = "Userf")
    {
        await UsersApiTests.SignInAdminAsync(host);
        JsonElement made = await UsersApiTests.CreateAsync(host.Client, new { name, level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() } });
        string link = made.GetProperty("invite").GetProperty("link").GetString()!;
        await host.Client.DeleteAsync("api/v1/session");
        return (made.GetProperty("user").GetProperty("id").GetString()!, link[(link.LastIndexOf('/') + 1)..]);
    }

    [Fact]
    public async Task An_invite_opens_once_and_signs_the_user_in()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        (_, string token) = await InviteAsync(host);
        HttpClient person = host.NewBrowser(IPAddress.Parse("192.0.2.30"));

        (HttpStatusCode status, JsonElement inspected) = await UsersApiTests.ReadAsync(await person.PostAsJsonAsync("api/v1/invites/inspect", new { token }));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Userf", inspected.GetProperty("userName").GetString());
        Assert.Equal(host.Time.GetUtcNow().AddHours(72), inspected.GetProperty("expiresAt").GetDateTimeOffset());

        // A password the rules refuse is a 422 and does not use the invite.
        (HttpStatusCode weak, JsonElement problem) = await UsersApiTests.ReadAsync(await person.PostAsJsonAsync("api/v1/invites/accept", new { token, password = "short" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weak);
        Assert.Equal("password", problem.GetProperty("errors")[0].GetProperty("path").GetString());

        using HttpResponseMessage accepted = await person.PostAsJsonAsync("api/v1/invites/accept", new { token, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
        Assert.NotNull(SetCookie.Named(accepted, Bullseye.Control.Host.Hosting.SessionMiddleware.CookieName));
        (_, JsonElement session) = await UsersApiTests.ReadAsync(await person.GetAsync("api/v1/session"));
        Assert.Equal("signedIn", session.GetProperty("state").GetString());
        Assert.Equal("Userf", session.GetProperty("me").GetProperty("name").GetString());
        Assert.False(session.GetProperty("me").GetProperty("mustChangePassword").GetBoolean());

        (HttpStatusCode again, JsonElement used) = await UsersApiTests.ReadAsync(await host.NewBrowser().PostAsJsonAsync("api/v1/invites/accept", new { token, password = Password }));
        Assert.Equal((HttpStatusCode.NotFound, "urn:bullseye:problem:invite-not-valid"), (again, used.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task An_expired_invite_is_not_valid()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        (_, string token) = await InviteAsync(host);
        HttpClient person = host.NewBrowser(IPAddress.Parse("192.0.2.30"));
        // Wall clock only: Advance would fire every timer of the running host (200 ms autotrack ticks) over the span and take minutes.
        host.Time.StepWallClock(TimeSpan.FromHours(72));

        (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await person.PostAsJsonAsync("api/v1/invites/inspect", new { token }));

        Assert.Equal((HttpStatusCode.NotFound, "urn:bullseye:problem:invite-not-valid"), (status, problem.GetProperty("type").GetString()));
    }

    [Fact]
    public async Task A_wrong_a_used_and_an_expired_invite_get_the_same_answer()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        (string id, string used) = await InviteAsync(host);
        HttpClient person = host.NewBrowser(IPAddress.Parse("192.0.2.30"));
        (await person.PostAsJsonAsync("api/v1/invites/accept", new { token = used, password = Password })).EnsureSuccessStatusCode();
        await UsersApiTests.SignInAdminAsync(host);
        // Wall clock only: Advance would fire every timer of the running host (200 ms autotrack ticks) over the span and take minutes.
        host.Time.StepWallClock(TimeSpan.FromHours(100));
        await UsersApiTests.SignInAdminAsync(host);
        string link = (await UsersApiTests.ReadAsync(await host.Client.PostAsync($"api/v1/users/{id}/invite", null))).Body.GetProperty("link").GetString()!;
        string expiring = link[(link.LastIndexOf('/') + 1)..];
        // Wall clock only: Advance would fire every timer of the running host (200 ms autotrack ticks) over the span and take minutes.
        host.Time.StepWallClock(TimeSpan.FromHours(100));

        var answers = new List<string>();
        foreach (string token in new[] { new string('x', 43), used, expiring })
        {
            using HttpResponseMessage response = await host.NewBrowser(IPAddress.Parse("192.0.2.31")).PostAsJsonAsync("api/v1/invites/inspect", new { token });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            // The trace id is the one part that is meant to differ from request to request.
            JsonElement problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
            answers.Add($"{problem.GetProperty("type")}|{problem.GetProperty("title")}|{problem.GetProperty("status")}|{problem.GetProperty("detail")}");
        }

        Assert.Single(answers.Distinct());
    }

    [Fact]
    public async Task Guessing_invites_is_throttled_like_signing_in()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        HttpClient guesser = host.NewBrowser(IPAddress.Parse("192.0.2.66"));

        HttpResponseMessage? turnedAway = null;
        for (int guess = 0; guess < 30 && turnedAway is null; guess++)
        {
            HttpResponseMessage response = await guesser.PostAsJsonAsync("api/v1/invites/inspect", new { token = new string((char)('a' + (guess % 26)), 43) });
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                turnedAway = response;
            }
            else
            {
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                response.Dispose();
            }
        }

        Assert.NotNull(turnedAway);
        Assert.True(turnedAway.Headers.RetryAfter is not null);
        Assert.Equal("urn:bullseye:problem:too-many-attempts", (await UsersApiTests.ReadAsync(turnedAway)).Body.GetProperty("type").GetString());

        // Accepting is counted with inspecting, and another address is not held back.
        using HttpResponseMessage accept = await guesser.PostAsJsonAsync("api/v1/invites/accept", new { token = new string('z', 43), password = Password });
        Assert.Equal(HttpStatusCode.TooManyRequests, accept.StatusCode);
        using HttpResponseMessage other = await host.NewBrowser(IPAddress.Parse("192.0.2.67")).PostAsJsonAsync("api/v1/invites/inspect", new { token = new string('y', 43) });
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
    }

    [Fact]
    public async Task The_invite_routes_are_open_and_answer_nothing_about_users_without_a_valid_token()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await InviteAsync(host);
        HttpClient person = host.NewBrowser(IPAddress.Parse("192.0.2.30"));

        foreach (object body in new object[] { new { token = "Userf" }, new { token = (string?)null }, new { }, new { token = new string('q', 200) } })
        {
            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await person.PostAsJsonAsync("api/v1/invites/inspect", body));
            Assert.Equal(HttpStatusCode.NotFound, status);
            Assert.DoesNotContain("Userf", problem.GetRawText(), StringComparison.Ordinal);
        }

        // Nothing else is open to a person without a session.
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.GetAsync("api/v1/users")).StatusCode);
    }
}
