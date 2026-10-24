using System.Net;
using System.Net.Http.Json;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Time;
using Bullseye.Tests.Unit.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The composition root as production builds it, with nothing swapped but the server: the real
/// clock, the console logger, passwords at full cost, the real wait for a password check. One
/// sign-in here costs a real hash, about a fifth of a second.
/// </summary>
public class ProductionRootTests
{
    /// <summary>The test server, and no NTP server asked: nothing else is swapped, but no unit test reaches a network.</summary>
    private static void NoNetwork(WebApplicationBuilder builder)
    {
        builder.WebHost.UseTestServer();
        builder.Services.RemoveAll<NtpQuery>();
        builder.Services.AddSingleton<NtpQuery>(_ => (_, _) => Task.FromResult<NtpAnswer?>(null));
    }

    [Fact]
    public async Task The_root_as_built_for_production_makes_the_admin_and_signs_in()
    {
        using var directory = new TempDirectory();
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: true);
        var output = new StringWriter();
        await using WebApplication app = ControlApp.Build(options, NoNetwork, output);
        await app.StartAsync();
        using HttpClient client = app.GetTestClient();
        client.BaseAddress = new Uri("http://bullseye.test/");

        using HttpResponseMessage signedIn = await client.PostAsJsonAsync("api/v1/session", new { username = ControlHostFixture.AdminUser, password = ControlHostFixture.AdminPassword });
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.NotNull(SetCookie.Named(signedIn, SessionMiddleware.CookieName));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync("api/v1/session", new { username = "admin", password = "wrong-password" })).StatusCode);

        string written = output.ToString();
        Assert.Contains("signed in", written, StringComparison.Ordinal);
        Assert.DoesNotContain(ControlHostFixture.AdminPassword, written, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_openapi_document_is_served_only_when_asked_for()
    {
        using var directory = new TempDirectory();
        ControlOptions options = ControlHostFixture.OptionsFor(directory.Path, withAdmin: false) with { ExposeOpenApi = false };
        await using WebApplication app = ControlApp.Build(options, NoNetwork, TextWriter.Null);
        await app.StartAsync();
        using HttpClient client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("openapi/v1.json")).StatusCode);
    }
}
