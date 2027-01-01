using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>How the access decision is applied to the routes, for every task that adds one.</summary>
public class AccessTests
{
    /// <summary>The routes that answer without a session. Nothing is added here without a reason in the report.</summary>
    /// <remarks><c>GET health/ready</c>: the container's health check has no session, and the answer names no camera.</remarks>
    /// <remarks>
    /// <c>GET health/update</c>: the update gate runs inside the container with no session. It answers only
    /// the loopback with the token written at start to a file only the control plane's user may read, and 404 to anything else.
    /// </remarks>
    /// <remarks>
    /// <c>POST invites/inspect</c> and <c>POST invites/accept</c>: the person opening an invite has no account yet; the
    /// token is the credential, guessing is throttled like a sign-in, and a token that is wrong, used or expired gets one answer.
    /// </remarks>
    /// <remarks>
    /// The five shared routes: a share link's recipient has no account; the token in X-Bullseye-Share is the proof. The
    /// MAC is checked before any row is read, unknown, expired and revoked links get one answer, guessing is stopped per address, and
    /// <c>GET shared/download</c> takes a one-use ticket that only a request with the token can get.
    /// </remarks>
    /// <remarks>
    /// <c>POST camera-events/{subscriptionId}</c>: a camera that has no PullPoint posts its Basic Notifications here, and a camera
    /// has no session. It is the only open route a camera's network reaches, and the only one plain HTTP passes to. The id is 32 random bytes
    /// made for one subscription and dropped with it; the sender must be the address of the camera it was made for; the body is SOAP or XML
    /// of at most 64 KB; an unknown id, an ended one and a wrong sender get the same bytes; and the answer says nothing about the box.
    /// </remarks>
    /// <remarks>
    /// <c>GET network/ca.crt</c> (local CA, 2026-10-28): a phone opens it outside the app, with no session, to install the server's
    /// local CA. It is a public certificate and nothing else (the key stays in the key directory), only over HTTPS (plain HTTP is
    /// redirected), and 404 when the server serves the user's own certificate. <c>GET network/ca.pem</c> is the same certificate as
    /// text, for the program that calls the API: it has no session either, and needs the file before it can trust the server.
    /// </remarks>
    /// <remarks>
    /// <c>GET i18n/{locale}/{ns}.json</c>: the sign-in form needs its words before anyone is signed in. A catalog is the
    /// app's own text, the same on every box, and names nothing of this one; the locale and namespace are checked against a pattern.
    /// </remarks>
    private static readonly string[] Open =
    [
        "GET api/v1/network/ca.crt",
        "GET api/v1/network/ca.pem",
        "GET api/v1/session",
        "POST api/v1/session",
        "POST api/v1/setup",
        "GET api/v1/health/ready",
        "GET api/v1/health/update",
        "POST api/v1/invites/inspect",
        "POST api/v1/invites/accept",
        "GET api/v1/shared",
        "GET api/v1/shared/clips/{clipId}/segments",
        "GET api/v1/shared/clips/{clipId}/recordings/{start:long}.mp4",
        "POST api/v1/shared/download",
        "GET api/v1/shared/download",
        "POST api/v1/camera-events/{subscriptionId}",
        "GET api/v1/i18n/{locale}/{ns}.json",
    ];

    private static string PathOf(RouteEndpoint endpoint) => (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');

    private static string KeyOf(RouteEndpoint endpoint) =>
        $"{string.Join(",", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {PathOf(endpoint)}";

    private static bool IsApi(RouteEndpoint endpoint) => PathOf(endpoint) == "api" || PathOf(endpoint).StartsWith("api/", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task Every_api_route_states_its_access_action_or_is_one_of_the_open_ones()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        RouteEndpoint[] all = [.. host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()];
        RouteEndpoint[] routes = [.. all.Where(IsApi).Where(endpoint => endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null)];

        Assert.NotEmpty(routes);
        foreach (RouteEndpoint route in routes)
        {
            bool open = route.Metadata.GetMetadata<Access.OpenRouteMetadata>() is not null;
            bool states = route.Metadata.GetMetadata<Access.ActionMetadata>() is not null;

            // The routes for programs let no session in; RoutesTests holds their list, with the right of each.
            bool forPrograms = route.Metadata.GetMetadata<TokenGate.TokenRouteMetadata>() is not null;
            bool forModules = route.Metadata.GetMetadata<TokenGate.ModuleRouteMetadata>() is not null;
            Assert.True(new[] { open, states, forPrograms, forModules }.Count(one => one) == 1, $"{KeyOf(route)} must state an access action, be open, be for programs or be for modules alone, and only one of them");
            Assert.Equal(open, Open.Contains(KeyOf(route)));
            Assert.Equal(forPrograms || forModules, PathOf(route).StartsWith("api/integration/", StringComparison.OrdinalIgnoreCase));
        }

        // Outside api/ there is the OpenAPI document and nothing else; the fallback is under api/.
        Assert.Equal(["GET openapi/{documentName}.json"], all.Where(endpoint => !IsApi(endpoint)).Select(KeyOf));
        Assert.Single(all, endpoint => endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is not null && IsApi(endpoint));
    }
    [Fact]
    public async Task A_route_without_a_stated_action_still_needs_a_session_whatever_kind_of_endpoint_it_is()
    {
        // Routes a later task might add and forget to state an action for: a handler, and a plain
        // request delegate (which endpoint filters never see).
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
        {
            RouteGroupBuilder api = app.MapApi();
            api.MapGet("forgotten", () => "ok");
            api.Map("raw", (RequestDelegate)(context => context.Response.WriteAsync("ok")));

            // Mapped beside the group: on the app with a leading slash, and in a group of its own.
            app.MapGet("/api/v1/beside", () => "ok");
            app.MapGroup("/api/v1").MapGet("own-group", () => "ok");
        });

        string[] paths = ["api/v1/forgotten", "api/v1/raw", "api/v1/beside", "api/v1/own-group", "API/V1/beside"];
        foreach (string path in paths)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(path)).StatusCode);
        }

        await host.SignInAsync();
        foreach (string path in paths)
        {
            Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(path)).StatusCode);
        }
    }

    /// <summary>Two programs with one token of the admin's, for the camera gate: the second brings an admin's session too.</summary>
    private static async Task<HttpClient[]> ProgramsAsync(ControlHostFixture host, TokenRights rights, string name = "Script")
    {
        UserRecord admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0];
        string key = host.Services.GetRequiredService<AccessTokens>().Create(name, rights, ["gate"], null, admin.Id, admin.Name, out _)!.Value.Key;
        HttpClient alone = host.NewBrowser(IPAddress.Parse("192.0.2.60"));
        HttpClient both = host.NewBrowser(IPAddress.Parse("192.0.2.61"));
        await UsersApiTests.SignInAdminAsync(host, both);
        foreach (HttpClient client in new[] { alone, both })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return [alone, both];
    }

    [Fact]
    public async Task A_token_passes_no_route_that_does_not_ask_the_access_decision_about_it()
    {
        int ran = 0;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
        {
            RouteGroupBuilder api = app.MapApi();

            // No action stated; one that is stated and that no filter decides on; one that no token may do; one not marked for tokens; one
            // whose filter asks about the session alone.
            api.MapGet("forgotten", () => ++ran).AcceptsToken();
            api.MapGet("stated", () => ++ran).AcceptsToken().WithMetadata(new Access.ActionMetadata(AccessAction.SeeMode));
            api.MapGet("never", () => ++ran).AcceptsToken().RequireAccess(AccessAction.ChangeSystemSettings);
            api.MapGet("unmarked", () => ++ran).RequireAccess(AccessAction.SeeMode);
            api.MapGet("hides/{id}", () => ++ran).AcceptsToken().RequireCameraAccess(AccessAction.ViewEvents);
        });
        MediaLinkTests.AddCamera(host, "gate");

        foreach (HttpClient program in await ProgramsAsync(host, TokenRightRules.All))
        {
            foreach (string path in new[] { "api/v1/forgotten", "api/v1/stated", "api/v1/never", "api/v1/unmarked", "api/v1/hides/gate" })
            {
                Assert.Equal((path, HttpStatusCode.Unauthorized), (path, (await program.GetAsync(path)).StatusCode));
            }
        }

        Assert.Equal(0, ran);
    }

    [Fact]
    public async Task A_route_for_tokens_is_decided_for_the_tokens_maker_as_they_are_now_and_the_token()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
            app.MapApi().MapGet("tells/{id}", (HttpContext context) => Results.Ok(new
            {
                session = context.Principal() is not null,
                maker = context.TokenPrincipal()?.User.Id,
                role = context.TokenPrincipal()?.User.Role.ToString(),
                rights = (int?)context.TokenPrincipal()?.Token?.Rights,
            })).AcceptsToken().RequireAccess(AccessAction.ViewEvents));
        string admin = host.Services.GetRequiredService<AccountStore>().ListUsers()[0].Id;
        MediaLinkTests.AddCamera(host, "gate");

        foreach (HttpClient program in await ProgramsAsync(host, TokenRights.Read))
        {
            (HttpStatusCode status, JsonElement told) = await UsersApiTests.ReadAsync(await program.GetAsync("api/v1/tells/gate"));
            Assert.Equal(HttpStatusCode.OK, status);

            // The request is the token's alone, a session beside it or not.
            Assert.False(told.GetProperty("session").GetBoolean());
            Assert.Equal((admin, "Admin", (int)TokenRights.Read), (told.GetProperty("maker").GetString(), told.GetProperty("role").GetString(), told.GetProperty("rights").GetInt32()));

            // It has the right, and the camera is not one of its own: no right is missing.
            (status, JsonElement problem) = await UsersApiTests.ReadAsync(await program.GetAsync("api/v1/tells/yard"));
            Assert.Equal((HttpStatusCode.Forbidden, Problems.Forbidden), (status, problem.GetProperty("type").GetString()));
        }

        // Without a token it is a route like any other.
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync("api/v1/tells/gate")).StatusCode);
        await host.SignInAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("api/v1/tells/gate")).StatusCode);
    }

    [Fact]
    public async Task A_tokens_request_brings_no_session_though_a_browsers_cookie_came_with_it()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
            app.MapApi().MapGet("tells", (HttpContext context) => Results.Ok(new { session = SessionMiddleware.SessionToken(context) is not null }))
                .AcceptsToken().RequireAccess(AccessAction.SeeMode));
        MediaLinkTests.AddCamera(host, "gate");

        foreach (HttpClient program in await ProgramsAsync(host, TokenRightRules.All))
        {
            (HttpStatusCode status, JsonElement told) = await UsersApiTests.ReadAsync(await program.GetAsync("api/v1/tells"));
            Assert.Equal((HttpStatusCode.OK, false), (status, told.GetProperty("session").GetBoolean()));
        }

        // The cookie alone is a session as before.
        await host.SignInAsync();
        (_, JsonElement browser) = await UsersApiTests.ReadAsync(await host.Client.GetAsync("api/v1/tells"));
        Assert.True(browser.GetProperty("session").GetBoolean());
    }

    [Fact]
    public async Task A_module_that_is_off_refuses_a_tokens_change_as_it_refuses_a_users()
    {
        int ran = 0;
        await using ControlHostFixture host = await ControlHostFixture.StartAsync(null, withAdmin: true, https: false, app =>
        {
            RouteGroupBuilder api = app.MapApi();
            api.MapPut("plates/probe", () => ++ran).AcceptsToken().RequireAccess(AccessAction.SeeMode);
            api.MapPut("plates/closed", () => ++ran).AcceptsToken().RequireAccess(AccessAction.SwitchMode);
        });
        MediaLinkTests.AddCamera(host, "gate");

        foreach (HttpClient program in await ProgramsAsync(host, TokenRights.SeeMode))
        {
            (HttpStatusCode status, JsonElement problem) = await UsersApiTests.ReadAsync(await program.PutAsync("api/v1/plates/probe", null));
            Assert.Equal((HttpStatusCode.Conflict, Problems.ModuleOff), (status, problem.GetProperty("type").GetString()));

            // What the token may not do is refused as that, whether the module is on or off.
            (status, problem) = await UsersApiTests.ReadAsync(await program.PutAsync("api/v1/plates/closed", null));
            Assert.Equal((HttpStatusCode.Forbidden, Problems.TokenRightMissing), (status, problem.GetProperty("type").GetString()));
        }

        Assert.Equal(0, ran);

        host.Services.GetRequiredService<SettingsStore>().SaveCamera("gate", new SettingsLayer { Plates = true });
        Assert.Equal(HttpStatusCode.OK, (await (await ProgramsAsync(host, TokenRights.SeeMode, "Second"))[0].PutAsync("api/v1/plates/probe", null)).StatusCode);
        Assert.Equal(1, ran);
    }

    [Fact]
    public void The_principal_of_the_one_admin_is_allowed_everything_and_a_camera_action_needs_a_camera()
    {
        var context = new DefaultHttpContext();
        Assert.Null(context.Principal());

        Principal admin = new(User.Admin("u1"));
        Assert.True(AccessControl.Decide(admin, AccessAction.AddCamera).Allowed);
        Assert.False(AccessControl.Decide(admin, AccessAction.ViewLive).Allowed);
        Assert.True(AccessControl.Decide(admin, AccessAction.ViewLive, "gate").Allowed);
    }
}
