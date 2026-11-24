using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

public class SessionApiTests
{
    private const string Session = SessionMiddleware.CookieName;
    private const string Browser = SessionMiddleware.BrowserCookieName;

    private static readonly IPAddress Guesser = IPAddress.Parse("192.0.2.66");

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement);
    }

    private static Task<HttpResponseMessage> SignIn(HttpClient client, string user, string password) =>
        client.PostAsJsonAsync("api/v1/session", new { username = user, password });

    private static async Task<string?> StateOf(HttpClient client)
    {
        (_, JsonElement body) = await ReadAsync(await client.GetAsync("api/v1/session"));
        return body.GetProperty("state").GetString();
    }

    [Fact]
    public async Task Without_a_session_every_route_but_the_session_answers_401_with_the_problem_type()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        (HttpStatusCode status, JsonElement body) = await ReadAsync(await host.Client.GetAsync("api/v1/session"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("signedOut", JsonValueKind.Null), (body.GetProperty("state").GetString(), body.GetProperty("userName").ValueKind));

        using HttpResponseMessage refused = await host.Client.DeleteAsync("api/v1/session");
        (status, body) = await ReadAsync(refused);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("urn:bullseye:problem:session-required", body.GetProperty("type").GetString());
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType!.MediaType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Signing_in_sets_both_cookies_with_exactly_their_attributes_and_signing_out_drops_only_the_session(bool https)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https);

        using HttpResponseMessage signedIn = await SignIn(host.Client, "Admin", ControlHostFixture.AdminPassword);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        SetCookie session = SetCookie.Named(signedIn, Session)!;
        SetCookie browser = SetCookie.Named(signedIn, Browser)!;

        Assert.Equal(43, session.Value.Length);
        Assert.Equal("/", session["path"]);
        Assert.Equal(((long)AccountStore.SessionLifetime.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture), session["max-age"]);
        Assert.Equal(43, browser.Value.Length);
        Assert.NotEqual(session.Value, browser.Value);
        Assert.Equal("/api/v1/session", browser["path"]);
        Assert.Equal(((long)AccountStore.KnownBrowserLifetime.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture), browser["max-age"]);
        foreach (SetCookie cookie in new[] { session, browser })
        {
            Assert.True(cookie.Has("httponly"));
            Assert.Equal("strict", cookie["samesite"], ignoreCase: true);
            Assert.False(cookie.Has("domain"));
            Assert.Equal(https, cookie.Has("secure"));
        }

        (_, JsonElement state) = await ReadAsync(await host.Client.GetAsync("api/v1/session"));
        Assert.Equal(("signedIn", "admin"), (state.GetProperty("state").GetString(), state.GetProperty("userName").GetString()));

        using HttpResponseMessage signedOut = await host.Client.DeleteAsync("api/v1/session");
        Assert.Equal(HttpStatusCode.NoContent, signedOut.StatusCode);
        SetCookie dropped = Assert.Single(SetCookie.Of(signedOut));
        Assert.Equal(Session, dropped.Name);
        Assert.True(dropped.Deletes);
        Assert.Equal("/", dropped["path"]);
        Assert.True(dropped.Has("httponly"));
        Assert.Equal("strict", dropped["samesite"], ignoreCase: true);
        Assert.Equal(https, dropped.Has("secure"));

        Assert.Equal("signedOut", await StateOf(host.Client));
        Assert.Equal(browser.Value, host.CookieValue(host.Cookies, Browser));
    }

    [Fact]
    public async Task The_known_browser_cookie_goes_only_to_the_session_route()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        Assert.NotNull(host.CookieValue(host.Cookies, Browser, "api/v1/session"));
        Assert.Null(host.CookieValue(host.Cookies, Browser, "api/v1/devices"));
        Assert.NotNull(host.CookieValue(host.Cookies, Session, "api/v1/devices"));
    }

    [Fact]
    public async Task A_wrong_password_is_a_422_never_a_401_and_the_attempt_after_five_is_told_how_long_to_wait()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        for (int attempt = 0; attempt < 5; attempt++)
        {
            using HttpResponseMessage wrong = await SignIn(host.Client, "admin", "wrong-password-typed");
            (HttpStatusCode status, JsonElement body) = await ReadAsync(wrong);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
            Assert.Equal("urn:bullseye:problem:sign-in-refused", body.GetProperty("type").GetString());
            Assert.Empty(SetCookie.Of(wrong));
        }

        using HttpResponseMessage blocked = await SignIn(host.Client, "admin", ControlHostFixture.AdminPassword);
        (HttpStatusCode blockedStatus, JsonElement blockedBody) = await ReadAsync(blocked);
        Assert.Equal(HttpStatusCode.TooManyRequests, blockedStatus);
        Assert.Equal("urn:bullseye:problem:too-many-attempts", blockedBody.GetProperty("type").GetString());
        TimeSpan wait = blocked.Headers.RetryAfter!.Delta!.Value;
        Assert.True(wait > TimeSpan.Zero);
        Assert.Equal(wait.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture), blocked.Headers.GetValues("Retry-After").Single());

        host.Time.Advance(wait);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(host.Client, "admin", ControlHostFixture.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task A_wrong_name_and_a_wrong_password_get_the_same_answer()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        string wrongName = await (await SignIn(host.Client, "nobody-of-that-name", ControlHostFixture.AdminPassword)).Content.ReadAsStringAsync();
        string wrongPassword = await (await SignIn(host.Client, "admin", "not-the-password")).Content.ReadAsStringAsync();

        static string WithoutTrace(string text)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
            node.Remove("traceId");
            return node.ToJsonString();
        }

        Assert.Equal(WithoutTrace(wrongName), WithoutTrace(wrongPassword));
    }

    [Fact]
    public async Task When_every_password_check_is_busy_the_sign_in_is_told_to_come_back_in_a_second()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        SignInService service = host.Services.GetRequiredService<SignInService>();
        int held = 0;
        while (service.TryOccupyCheck())
        {
            held++;
        }

        try
        {
            using HttpResponseMessage busy = await SignIn(host.Client, "admin", ControlHostFixture.AdminPassword);
            (HttpStatusCode status, JsonElement body) = await ReadAsync(busy);
            Assert.Equal(HttpStatusCode.TooManyRequests, status);
            Assert.Equal("urn:bullseye:problem:too-many-attempts", body.GetProperty("type").GetString());
            Assert.Equal("1", busy.Headers.GetValues("Retry-After").Single());
        }
        finally
        {
            for (int i = 0; i < held; i++)
            {
                service.ReleaseCheck();
            }
        }

        Assert.Equal(HttpStatusCode.OK, (await SignIn(host.Client, "admin", ControlHostFixture.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task A_guesser_on_the_same_address_cannot_keep_out_a_browser_that_has_signed_in_before()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        HttpClient owner = host.Client;
        await host.SignInAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("api/v1/session")).StatusCode);

        // Another browser on the owner's own address, guessing for an hour.
        HttpClient guesser = host.NewBrowser(ControlHostFixture.DefaultAddress);
        var answers = new List<HttpStatusCode>();
        for (int minute = 0; minute < 60; minute++)
        {
            answers.Add((await SignIn(guesser, "admin", $"guess-{minute}")).StatusCode);
            host.Time.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, answers);

        // A browser that never signed in, on that address, waits with the guesser.
        HttpClient stranger = host.NewBrowser(ControlHostFixture.DefaultAddress);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(stranger, "admin", ControlHostFixture.AdminPassword)).StatusCode);

        // The owner's browser carries its known-browser cookie and is let in.
        Assert.Equal(HttpStatusCode.OK, (await SignIn(owner, "admin", ControlHostFixture.AdminPassword)).StatusCode);
        Assert.Equal("signedIn", await StateOf(owner));

        // And someone on another address was never affected.
        Assert.Equal(HttpStatusCode.OK, (await SignIn(host.NewBrowser(IPAddress.Parse("192.0.2.20")), "admin", ControlHostFixture.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task Guesses_from_another_address_do_not_make_the_owner_wait()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        HttpClient guesser = host.NewBrowser(Guesser);
        for (int attempt = 0; attempt < 30; attempt++)
        {
            await SignIn(guesser, "admin", $"guess-{attempt}");
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(guesser, "admin", ControlHostFixture.AdminPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(host.Client, "admin", ControlHostFixture.AdminPassword)).StatusCode);
    }

    [Fact]
    public async Task A_sign_in_that_brings_a_session_ends_that_session_first()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        string first = host.CookieValue(host.Cookies, Session)!;

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SignIn(host.Client, "admin", "not-the-password")).StatusCode);

        AccountStore accounts = host.Services.GetRequiredService<AccountStore>();
        Assert.Null(accounts.FindSession(first));
        Assert.Null(host.CookieValue(host.Cookies, Session));
        Assert.Equal("signedOut", await StateOf(host.Client));
    }

    [Fact]
    public async Task A_session_that_ended_by_time_is_signed_out_and_its_cookie_dropped_but_the_known_browser_kept()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        string browser = host.CookieValue(host.Cookies, Browser)!;

        // The limit is read on the wall clock. Advance would fire every timer of the running host for 30 days (millions of 200 ms autotrack
        // ticks) and never finish, so the wall clock jumps instead.
        host.Time.StepWallClock(AccountStore.SessionIdleLimit + TimeSpan.FromMinutes(1));

        using HttpResponseMessage answer = await host.Client.GetAsync("api/v1/session");
        (_, JsonElement body) = await ReadAsync(answer);
        Assert.Equal("signedOut", body.GetProperty("state").GetString());
        SetCookie dropped = Assert.Single(SetCookie.Of(answer));
        Assert.Equal((Session, true, "/"), (dropped.Name, dropped.Deletes, dropped["path"]));

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.DeleteAsync("api/v1/session")).StatusCode);
        Assert.Equal(browser, host.CookieValue(host.Cookies, Browser));
    }

    [Fact]
    public async Task A_request_without_a_live_session_is_logged_once_and_counted_by_why()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using var measured = new MeterReadings(host.Services.GetRequiredService<System.Diagnostics.Metrics.Meter>());
        const string Refused = "bullseye.control.sessions.refused";

        // No cookie and an answer that is not a 401 (the sign-in screen asking who is signed in): nothing to say.
        Assert.Equal("signedOut", await StateOf(host.Client));
        Assert.Equal(0, measured.Sum(Refused));

        // No cookie and a 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("api/v1/devices")).StatusCode);
        Assert.Equal(1, measured.Sum(Refused, "reason", "no_cookie"));

        // Counted, never said at Information: every signed-out page and probe comes without a cookie.
        Assert.DoesNotContain("had no live session", host.Logs.Text, StringComparison.Ordinal);

        // An hour of inactivity, so the clock moves little (a long move runs every timer of the host many times).
        Assert.True(host.Services.GetRequiredService<SettingsStore>().UpdateGlobal(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "sessions.idle_limit": 3600 }""")!).IsSaved);
        await host.SignInAsync();
        string token = host.CookieValue(host.Cookies, Session)!;
        host.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("api/v1/devices")).StatusCode);

        Assert.Equal(1, measured.Sum(Refused, "reason", "idle"));
        Assert.Equal(2, measured.Sum(Refused));
        string line = Assert.Single(host.Logs.Text.Split('\n'), text => text.Contains("had no live session: idle", StringComparison.Ordinal));
        Assert.Contains("/api/v1/devices", line, StringComparison.Ordinal);
        Assert.Contains("last used 1 h 1 min ago", line, StringComparison.Ordinal);
        Assert.Contains("sign out after inactivity 1 h 0 min", line, StringComparison.Ordinal);

        // The same ended session again (a burst before the cookie is dropped) is counted, and not said again.
        using var again = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices");
        again.Headers.Add("Cookie", $"{Session}={token}");
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.SendAsync(again)).StatusCode);
        Assert.Equal(2, measured.Sum(Refused, "reason", "idle"));
        Assert.Single(host.Logs.Text.Split('\n'), text => text.Contains("had no live session", StringComparison.Ordinal));

        // A made-up token is anyone's to send: counted, never said at Information.
        using var invented = new HttpRequestMessage(HttpMethod.Get, "api/v1/devices");
        invented.Headers.Add("Cookie", $"{Session}=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.SendAsync(invented)).StatusCode);
        Assert.Equal(1, measured.Sum(Refused, "reason", "unknown_token"));
        Assert.Single(host.Logs.Text.Split('\n'), text => text.Contains("had no live session", StringComparison.Ordinal));
        Assert.DoesNotContain(token, host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refusal_is_said_once_per_session_in_the_window_and_the_memory_stays_bounded()
    {
        var at = new DateTimeOffset(2026, 11, 19, 8, 0, 0, TimeSpan.Zero);
        var said = new SessionMiddleware.RecentKeys(TimeSpan.FromMinutes(10), 4);

        Assert.True(said.FirstIn("ann:1", at));
        Assert.False(said.FirstIn("ann:1", at.AddMinutes(9)));
        Assert.True(said.FirstIn("ann:1", at.AddMinutes(10)));

        for (int i = 0; i < 100; i++)
        {
            said.FirstIn($"flood:{i}", at.AddMinutes(10));
            Assert.True(said.Count <= 4);
        }
    }

    [Fact]
    public async Task The_session_settings_end_open_sessions_at_their_next_request_and_set_the_cookies_life()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        SettingsStore settings = host.Services.GetRequiredService<SettingsStore>();
        Assert.True(settings.UpdateGlobal(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""{ "sessions.idle_limit": 3600, "sessions.longest": 604800 }""")!).IsSaved);

        using HttpResponseMessage signedIn = await SignIn(host.Client, "Admin", ControlHostFixture.AdminPassword);
        Assert.Equal("604800", SetCookie.Named(signedIn, Session)!["max-age"]);

        host.Time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal("signedIn", await StateOf(host.Client));
        host.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal("signedOut", await StateOf(host.Client));
    }

    [Fact]
    public async Task An_invented_session_cookie_signs_nobody_in()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session");
        request.Headers.Add("Cookie", $"{Session}=AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");

        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task On_a_box_without_an_account_the_first_one_is_made_once_and_signs_in()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        Assert.Equal("setup", await StateOf(host.Client));

        (HttpStatusCode status, JsonElement body) = await ReadAsync(await host.Client.PostAsJsonAsync("api/v1/setup", new { username = "owner", password = "short", setupCode = ControlHostFixture.SetupCode }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        Assert.Equal("urn:bullseye:problem:validation", body.GetProperty("type").GetString());
        JsonElement error = Assert.Single(body.GetProperty("errors").EnumerateArray());
        Assert.Equal("password", error.GetProperty("path").GetString());
        Assert.Contains(PasswordHasher.MinPasswordLength.ToString(System.Globalization.CultureInfo.InvariantCulture), error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal("setup", await StateOf(host.Client));

        using HttpResponseMessage made = await host.Client.PostAsJsonAsync("api/v1/setup", new { username = "owner", password = "a-long-enough-password", setupCode = ControlHostFixture.SetupCode });
        Assert.Equal(HttpStatusCode.OK, made.StatusCode);
        Assert.NotNull(SetCookie.Named(made, Session));
        Assert.Equal("/api/v1/session", SetCookie.Named(made, Browser)!["path"]);
        Assert.Equal("signedIn", await StateOf(host.Client));

        (status, body) = await ReadAsync(await host.NewBrowser().PostAsJsonAsync("api/v1/setup", new { username = "intruder", password = "another-long-password", setupCode = ControlHostFixture.SetupCode }));
        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("urn:bullseye:problem:setup-done", body.GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SignIn(host.NewBrowser(), "intruder", "another-long-password")).StatusCode);
    }

    [Fact]
    public async Task Setup_is_refused_once_the_admin_came_from_the_environment()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        (HttpStatusCode status, JsonElement body) = await ReadAsync(await host.Client.PostAsJsonAsync("api/v1/setup", new { username = "intruder", password = "another-long-password", setupCode = ControlHostFixture.SetupCode }));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("urn:bullseye:problem:setup-done", body.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Two_browsers_that_race_to_set_up_make_one_admin()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);

        HttpClient[] browsers = [.. Enumerable.Range(0, 8).Select(i => host.NewBrowser(IPAddress.Parse($"192.0.2.{30 + i}")))];
        HttpResponseMessage[] answers = await Task.WhenAll(browsers.Select((browser, i) =>
            browser.PostAsJsonAsync("api/v1/setup", new { username = $"owner-{i}", password = "a-long-enough-password", setupCode = ControlHostFixture.SetupCode })));

        Assert.Equal(1, answers.Count(answer => answer.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, answers.Count(answer => answer.StatusCode == HttpStatusCode.Conflict));
        Assert.All(answers.Where(answer => answer.StatusCode == HttpStatusCode.Conflict), answer => Assert.Empty(SetCookie.Of(answer)));
        int winner = Array.FindIndex(answers, answer => answer.StatusCode == HttpStatusCode.OK);
        Assert.Equal("signedIn", await StateOf(browsers[winner]));
        Assert.Equal(HttpStatusCode.OK, (await SignIn(host.NewBrowser(), $"owner-{winner}", "a-long-enough-password")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SignIn(host.NewBrowser(), $"owner-{(winner + 1) % 8}", "a-long-enough-password")).StatusCode);
    }

    [Theory]
    [InlineData("DELETE", "api/v1/session", "https://evil.example")]
    [InlineData("DELETE", "api/v1/session", "null")]
    [InlineData("DELETE", "api/v1/session", "http://bullseye.test:8080")]
    [InlineData("DELETE", "api/v1/session", "https://bullseye.test")]
    [InlineData("POST", "api/v1/session", "https://evil.example")]
    [InlineData("POST", "api/v1/setup", "https://evil.example")]
    [InlineData("PATCH", "api/v1/settings", "https://evil.example")]
    public async Task A_change_asked_for_by_another_site_is_refused_whatever_cookie_comes_with_it(string method, string path, string origin)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }),
        };
        request.Headers.Add("Origin", origin);
        using HttpResponseMessage refused = await host.Client.SendAsync(request);
        (HttpStatusCode status, JsonElement body) = await ReadAsync(refused);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("urn:bullseye:problem:cross-origin", body.GetProperty("type").GetString());
        Assert.Empty(SetCookie.Of(refused));
        Assert.Equal("signedIn", await StateOf(host.Client));
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]
    public async Task A_change_from_another_site_that_hides_its_origin_is_refused_by_fetch_metadata(string fetchSite)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        // same-site is another port of the box or a sibling name (a camera's or the router's page):
        // SameSite=Strict cookies go along there, so only this check stands in the way.
        using var request = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session");
        request.Headers.Add("Sec-Fetch-Site", fetchSite);

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client.SendAsync(request)).StatusCode);
        Assert.Equal("signedIn", await StateOf(host.Client));
    }

    [Fact]
    public async Task A_change_from_the_site_itself_goes_through()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using var own = new HttpRequestMessage(HttpMethod.Delete, "api/v1/session");
        own.Headers.Add("Origin", "http://bullseye.test");
        own.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.SendAsync(own)).StatusCode);

        await host.SignInAsync();
        using var fetchMetadataOnly = ControlHostFixture.Bare(new HttpRequestMessage(HttpMethod.Delete, "api/v1/session"));
        fetchMetadataOnly.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.SendAsync(fetchMetadataOnly)).StatusCode);
    }

    [Fact]
    public async Task A_change_that_brings_the_session_cookie_but_says_nothing_of_where_it_came_from_is_refused()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage refused = await host.Client.SendAsync(ControlHostFixture.Bare(new HttpRequestMessage(HttpMethod.Delete, "api/v1/session")));
        (HttpStatusCode status, JsonElement body) = await ReadAsync(refused);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("urn:bullseye:problem:cross-origin", body.GetProperty("type").GetString());
        Assert.Equal("signedIn", await StateOf(host.Client));
    }

    [Fact]
    public async Task A_client_without_a_cookie_may_sign_in_without_saying_where_it_came_from()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using var request = ControlHostFixture.Bare(new HttpRequestMessage(HttpMethod.Post, "api/v1/session")
        {
            Content = JsonContent.Create(new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword }),
        });

        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData("api/v1/session")]
    [InlineData("api/v1/setup")]
    public async Task An_empty_object_is_refused_as_credentials(string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: path.EndsWith("session", StringComparison.Ordinal));

        // Setup looks at its code first: with the right one, and nothing else, it names the two missing fields.
        bool setup = path.EndsWith("setup", StringComparison.Ordinal);
        string json = setup ? $"{{\"setupCode\":\"{ControlHostFixture.SetupCode}\"}}" : "{}";
        using HttpResponseMessage answer = await host.Client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
        (HttpStatusCode status, JsonElement body) = await ReadAsync(answer);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        if (setup)
        {
            Assert.Equal(["username", "password"], body.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("path").GetString()));
        }
        else
        {
            Assert.Equal("urn:bullseye:problem:sign-in-refused", body.GetProperty("type").GetString());
        }
    }

    [Theory]
    [InlineData("GET", "api/v1/no-such-thing")]
    [InlineData("GET", "api/v1/devices/gate/recordings/main/1.mp4")]
    [InlineData("GET", "api/v1/openapi.json")]
    [InlineData("GET", "api/v2/session")]
    [InlineData("GET", "api")]
    [InlineData("POST", "api/v1/no-such-thing")]
    [InlineData("PUT", "api/v1/session")]
    public async Task An_unknown_api_route_is_a_problem_not_a_web_page(string method, string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();

        using HttpResponseMessage answer = await host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        (HttpStatusCode status, JsonElement body) = await ReadAsync(answer);

        Assert.True(status is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{status}");
        Assert.Equal("application/problem+json", answer.Content.Headers.ContentType!.MediaType);
        if (status == HttpStatusCode.NotFound)
        {
            Assert.Equal("urn:bullseye:problem:not-found", body.GetProperty("type").GetString());
        }
    }

    [Theory]
    [InlineData("api/v1/session")]
    [InlineData("api/v1/setup")]
    public async Task A_body_with_a_lone_surrogate_is_refused_with_a_4xx(string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: path.EndsWith("session", StringComparison.Ordinal));

        foreach (string json in new[]
        {
            """{"username":"\ud800","password":"a-long-enough-password"}""",
            """{"username":"owner","password":"\udc00a-long-enough-password"}""",
        })
        {
            using HttpResponseMessage answer = await host.Client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
            (HttpStatusCode status, JsonElement body) = await ReadAsync(answer);
            Assert.InRange((int)status, 400, 499);
            Assert.Equal("application/problem+json", answer.Content.Headers.ContentType!.MediaType);
            Assert.StartsWith("urn:bullseye:problem:", body.GetProperty("type").GetString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("api/v1/session")]
    [InlineData("api/v1/setup")]
    public async Task Bodies_that_are_not_credentials_are_refused_without_repeating_what_was_sent(string path)
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        const string Secret = "pasted-secret-7f3a";

        (string Body, string Type, HttpStatusCode Expected)[] cases =
        [
            ($"{{\"username\":\"{Secret}\",", "application/json", HttpStatusCode.BadRequest),
            ($"{{\"username\":5,\"password\":\"{Secret}\"}}", "application/json", HttpStatusCode.BadRequest),
            ($"[\"{Secret}\"]", "application/json", HttpStatusCode.BadRequest),
            ("null", "application/json", HttpStatusCode.BadRequest),
            ($"username={Secret}&password={Secret}", "application/x-www-form-urlencoded", HttpStatusCode.UnsupportedMediaType),
            ($"{{\"username\":\"{Secret}\",\"password\":\"{new string('x', 5000)}\"}}", "application/json", HttpStatusCode.RequestEntityTooLarge),
        ];
        foreach ((string text, string type, HttpStatusCode expected) in cases)
        {
            using var content = new StringContent(text, Encoding.UTF8);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(type);
            using HttpResponseMessage answer = await host.Client.PostAsync(path, content);
            string answered = await answer.Content.ReadAsStringAsync();
            Assert.Equal(expected, answer.StatusCode);
            Assert.Equal("application/problem+json", answer.Content.Headers.ContentType!.MediaType);
            Assert.DoesNotContain(Secret, answered, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Secret, host.Logs.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_too_large_is_refused_also_without_a_length_given_beforehand()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        using var content = new PushContent(Encoding.UTF8.GetBytes($"{{\"username\":\"admin\",\"password\":\"{new string('x', 100_000)}\"}}"));

        using HttpResponseMessage answer = await host.Client.PostAsync("api/v1/session", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.StatusCode);
    }

    [Fact]
    public async Task A_validation_problem_does_not_repeat_the_submitted_name_or_password()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        string name = "typed-name-" + new string('n', 80);
        const string Password = "pw-typed";

        string answered = await (await host.Client.PostAsJsonAsync("api/v1/setup", new { username = name, password = Password, setupCode = ControlHostFixture.SetupCode })).Content.ReadAsStringAsync();

        Assert.Contains("urn:bullseye:problem:validation", answered, StringComparison.Ordinal);
        Assert.DoesNotContain("typed-name", answered, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, answered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_log_line_holds_a_password_a_token_or_a_name_typed_at_a_failed_sign_in()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(withAdmin: false);
        const string Owner = "owner-name";
        const string OwnerPassword = "owner-password-91c2";
        const string TypedName = "typed-wrong-name-55e1";
        const string TypedPassword = "typed-wrong-password-a0b7";
        var tokens = new List<string>();

        void Keep(HttpResponseMessage answer) => tokens.AddRange(SetCookie.Of(answer).Where(cookie => !cookie.Deletes).Select(cookie => cookie.Value));

        await host.Client.PostAsJsonAsync("api/v1/setup", new { username = Owner, password = "short-pw", setupCode = ControlHostFixture.SetupCode });
        Keep(await host.Client.PostAsJsonAsync("api/v1/setup", new { username = Owner, password = OwnerPassword, setupCode = ControlHostFixture.SetupCode }));
        await host.Client.DeleteAsync("api/v1/session");
        HttpClient other = host.NewBrowser(Guesser);
        for (int attempt = 0; attempt < 8; attempt++)
        {
            await SignIn(other, TypedName, TypedPassword);
            await SignIn(other, Owner, TypedPassword);
        }

        await host.Client.PostAsync("api/v1/session", new StringContent($"{{\"username\":\"{TypedName}\",\"password\":\"{TypedPassword}\"", Encoding.UTF8, "application/json"));
        Keep(await SignIn(host.Client, Owner, OwnerPassword));
        Keep(await SignIn(host.Client, Owner, OwnerPassword));
        await host.Client.DeleteAsync("api/v1/session");

        string logs = host.Logs.Text;
        Assert.Contains("signed in", logs, StringComparison.Ordinal);
        Assert.NotEmpty(tokens);
        foreach (string secret in tokens.Concat([OwnerPassword, "short-pw", TypedName, TypedPassword]))
        {
            Assert.DoesNotContain(secret, logs, StringComparison.Ordinal);
        }
    }

    /// <summary>A body sent in chunks, with no Content-Length, as a client that streams it would.</summary>
    private sealed class PushContent : HttpContent
    {
        private readonly byte[] _bytes;

        public PushContent(byte[] bytes)
        {
            _bytes = bytes;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (int at = 0; at < _bytes.Length; at += 1024)
            {
                await stream.WriteAsync(_bytes.AsMemory(at, Math.Min(1024, _bytes.Length - at)));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

    }
}
