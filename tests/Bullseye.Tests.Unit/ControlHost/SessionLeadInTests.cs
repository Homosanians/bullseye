using System.Net;
using System.Text.Json;

namespace Bullseye.Tests.Unit.ControlHost;

public sealed class SessionLeadInTests
{
    private const string Password = "a-long-enough-password";

    [Fact]
    public async Task A_viewer_s_session_carries_the_event_lead_in_the_admin_set_and_the_default_is_two_seconds()
    {
        await using ControlHostFixture host = await ControlHostFixture.StartAsync();
        await host.SignInAsync();
        await UsersApiTests.CreateAsync(host.Client, new { name = "Userf", level = "viewOnly", viewScope = new { kind = "allExcept", cameras = Array.Empty<string>() }, password = Password });
        HttpClient userf = host.NewBrowser(IPAddress.Parse("192.0.2.20"));
        await UsersApiTests.SignInAndChooseOwnPasswordAsync(userf, "Userf");

        Assert.Equal(2, await LeadInAsync(userf));

        (HttpStatusCode saved, _, _) = await AdoptionApiTests.SendAsync(host.Client, HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["playback.event_lead_in"] = 7 } });
        Assert.Equal(HttpStatusCode.OK, saved);

        Assert.Equal(7, await LeadInAsync(userf));
        Assert.Equal(7, await LeadInAsync(host.Client));

        // A viewer may not change it, and a value past 30 s is refused.
        (HttpStatusCode refused, _, _) = await AdoptionApiTests.SendAsync(userf, HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["playback.event_lead_in"] = 1 } });
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        (HttpStatusCode tooLong, _, _) = await AdoptionApiTests.SendAsync(host.Client, HttpMethod.Patch, "settings", new { values = new Dictionary<string, object> { ["playback.event_lead_in"] = 31 } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong);
    }

    private static async Task<int> LeadInAsync(HttpClient client)
    {
        (_, JsonElement session) = await UsersApiTests.ReadAsync(await client.GetAsync("api/v1/session"));
        return session.GetProperty("me").GetProperty("playback").GetProperty("eventLeadInSeconds").GetInt32();
    }
}
