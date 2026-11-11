using System.Net;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Microsoft.AspNetCore.Routing;
using Xunit.Abstractions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// Every route that states an access action, as every preset of user (admin, editor, view only, live only, custom) meets it on a
/// camera in their scope (<c>gate</c>) and on one outside it (<c>yard</c>). The routes are enumerated from the host's endpoints.
/// <para>
/// The expectation is the access decision for the action the route states, so a route that is wired to another action, to none, or
/// behind a second check that refuses more than it should, fails here. A refused request answers 403 and does nothing: it is sent
/// with every kind of method. A request the decision allows is sent only when it reads (GET), so that the rows do not delete the
/// cameras they ask about; it must not be refused for access (401 or 403).
/// </para>
/// </summary>
public sealed class RoutePermissionMatrixTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Every_route_gives_every_kind_of_user_the_answer_its_action_decides_on_a_camera_in_and_out_of_scope()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "gate");
        MediaLinkTests.AddCamera(host, "yard");
        RouteEndpoint[] routes = [.. RouteRequests.ApiRoutes(host).Where(route => route.Metadata.GetMetadata<Access.ActionMetadata>() is not null)];
        Assert.NotEmpty(routes);

        int rows = 0;
        int octet = 40;
        foreach (ScopedUser user in ScopedUser.Presets())
        {
            HttpClient client = host.NewBrowser(IPAddress.Parse($"192.0.2.{octet++}"));
            await user.SignInAsync(host, client);
            var principal = new Principal(new User("matrix", user.Role, user.ViewScope, user.EditScope) { Permissions = user.Permissions });

            foreach (RouteEndpoint route in routes)
            {
                AccessAction action = route.Metadata.GetMetadata<Access.ActionMetadata>()!.Action;
                bool socket = RouteRequests.MethodOf(route) == "CONNECT";
                if (socket)
                {
                    continue;
                }

                // A route that hides cameras (1d Tasks 12a, 13 and 15) answers a camera outside the user's view as one that does not exist,
                // and may be allowed by a second action too.
                Access.HidesCameraMetadata? hides = route.Metadata.GetMetadata<Access.HidesCameraMetadata>();
                foreach (string camera in new[] { "gate", "yard" })
                {
                    // A feature level on top of the action (permissions layer 1) must allow it as well.
                    Access.FeatureMetadata? feature = route.Metadata.GetMetadata<Access.FeatureMetadata>();
                    bool allowed = (AccessControl.Decide(principal, action, AccessControl.ConcernsCamera(action) ? camera : null).Allowed
                        || (hides?.Alternative is { } alternative && AccessControl.Decide(principal, alternative, camera).Allowed))
                        && (feature is null || AccessControl.DecideFeature(principal, feature.Feature, feature.Level).Allowed);
                    HttpStatusCode refusal = hides is not null && !AccessControl.Decide(principal, AccessAction.ViewLive, camera).Allowed ? HttpStatusCode.NotFound : HttpStatusCode.Forbidden;
                    string method = RouteRequests.MethodOf(route);
                    if (allowed && method != "GET")
                    {
                        continue;
                    }

                    using HttpRequestMessage request = RouteRequests.RequestFor(route, camera);
                    using HttpResponseMessage response = await client.SendAsync(request);
                    rows++;
                    string row = $"{user.Name} {RouteRequests.KeyOf(route)} [{camera}] -> {(int)response.StatusCode}";
                    if (allowed)
                    {
                        Assert.True(response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized), row + ", but the decision allows it");
                    }
                    else
                    {
                        Assert.True(response.StatusCode == refusal, row + $", but the decision refuses it with {(int)refusal}");
                    }
                }
            }
        }

        output.WriteLine($"{rows} rows over {routes.Length} routes");
        Assert.True(rows > 300, "the matrix should cover hundreds of rows");
    }

    [Fact]
    public async Task An_allowed_change_goes_through_for_an_admin_and_for_an_editor_on_a_camera_they_may_edit_and_not_on_another()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        MediaLinkTests.AddCamera(host, "scratch");
        MediaLinkTests.AddCamera(host, "gate");
        await host.SignInAsync();
        HttpClient editor = host.NewBrowser(IPAddress.Parse("192.0.2.60"));
        await ScopedUser.Editor("ed", "scratch").SignInAsync(host, editor);

        async Task<HttpStatusCode> RenameAsync(HttpClient client, string camera, string name)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"api/v1/devices/{camera}") { Content = System.Net.Http.Json.JsonContent.Create(new { name }) };
            using HttpResponseMessage response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await RenameAsync(editor, "scratch", "Scratch by editor"));
        Assert.Equal(HttpStatusCode.Forbidden, await RenameAsync(editor, "gate", "Gate by editor"));
        Assert.Equal(HttpStatusCode.OK, await RenameAsync(host.Client, "scratch", "Scratch by admin"));
    }
}
