using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The session answer anyone can read, before a sign-in, names neither the version nor the commit: that would tell an attacker which
/// known bugs fit this build. The source link of the sign-in page points at the repository, not at a commit.
/// </summary>
public class SessionVersionTests
{
    [Fact]
    public async Task The_session_without_a_sign_in_names_no_version_and_no_commit()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();

        using HttpResponseMessage response = await host.Client.GetAsync("api/v1/session");
        string body = await response.Content.ReadAsStringAsync();
        JsonElement session = JsonSerializer.Deserialize<JsonElement>(body);

        Assert.Equal("signedOut", session.GetProperty("state").GetString());
        Assert.True(!session.TryGetProperty("version", out JsonElement version) || version.ValueKind == JsonValueKind.Null);
        ProductVersion running = ProductVersion.Current;
        Assert.DoesNotContain(running.ToString(), body, StringComparison.Ordinal);
        if (running.Commit is not null)
        {
            Assert.DoesNotContain(running.Commit, body, StringComparison.Ordinal);
        }
    }
}
