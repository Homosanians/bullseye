using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// AGPL section 13: the sign-in page links to the source of the running version, so the session the page asks for, before anyone
/// signs in, names that version (and with it the commit).
/// </summary>
public class SessionVersionTests
{
    [Fact]
    public async Task The_session_names_the_running_version_without_a_sign_in()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        JsonElement session = await host.Client.GetFromJsonAsync<JsonElement>("api/v1/session");

        Assert.Equal("signedOut",session.GetProperty("state").GetString());
        Assert.Equal(ProductVersion.Current.ToString(), session.GetProperty("version").GetString());
    }
}
