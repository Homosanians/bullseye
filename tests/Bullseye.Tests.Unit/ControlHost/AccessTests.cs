using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>How the access decision is applied to the routes, for every task that adds one.</summary>
public class AccessTests
{
    /// <summary>The routes that answer without a session. Nothing is added here without a reason in the report.</summary>
    private static readonly string[] Open = ["GET api/v1/session", "POST api/v1/session", "POST api/v1/setup"];

    private static string KeyOf(RouteEndpoint endpoint) =>
        $"{string.Join(",", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {endpoint.RoutePattern.RawText}";

    [Fact]
    public async Task Every_api_route_states_its_access_action_or_is_one_of_the_three_open_ones()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        RouteEndpoint[] routes =
        [
            .. host.Services.GetRequiredService<EndpointDataSource>().Endpoints
                .OfType<RouteEndpoint>()
                .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("api/v1/", StringComparison.Ordinal) == true)
                .Where(endpoint => endpoint.Metadata.GetMetadata<Access.FallbackMetadata>() is null),
        ];

        Assert.NotEmpty(routes);
        foreach (RouteEndpoint route in routes)
        {
            bool open = route.Metadata.GetMetadata<Access.OpenRouteMetadata>() is not null;
            bool states = route.Metadata.GetMetadata<Access.ActionMetadata>() is not null;
            Assert.True(open != states, $"{KeyOf(route)} must either state an access action or be open, and not both");
            Assert.Equal(open, Open.Contains(KeyOf(route)));
        }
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
        });

        foreach (string path in new[] { "api/v1/forgotten", "api/v1/raw" })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(path)).StatusCode);
        }

        await host.SignInAsync();
        foreach (string path in new[] { "api/v1/forgotten", "api/v1/raw" })
        {
            Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync(path)).StatusCode);
        }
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
