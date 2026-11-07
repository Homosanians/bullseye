using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// "Mute this rule for 1 h" (1d Task 15b; question 9) on the alert flow: it holds notices only; the feed collects every match
/// either way. Armed was removed: a rule stored as armed-only pushes like any other.
/// </summary>
public sealed class RuleMuteTests
{
    private static string GateRule(AlertWalk walk) =>
        walk.Host.Services.GetRequiredService<AlertRuleStore>().List().Single(rule => rule.FromZoneId == AlertWalk.GateZone).Id;

    private static UserRecord AddVera(AlertWalk walk) => walk.Host.Services.GetRequiredService<AccountStore>().CreateUser(
        new NewUser("Vera", null, Role.Viewer, PermissionRules.DefaultFor(Role.Viewer), CameraScope.All, CameraScope.None, "a-long-enough-password"));

    private static string Admin(AlertWalk walk) =>
        walk.Host.Services.GetRequiredService<AccountStore>().ListUsers().Single(user => user.Role == Role.Admin).Id;

    [Fact]
    public async Task A_muted_rule_does_not_push_to_that_user_and_still_makes_rows()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.Host.SignInAsync();
        UserRecord vera = AddVera(walk);
        string rule = GateRule(walk);

        using HttpResponseMessage muted = await walk.Host.Client.PutAsJsonAsync($"api/v1/alert-rules/{rule}/mute", new { minutes = 60 });
        Assert.Equal(HttpStatusCode.OK, muted.StatusCode);
        Assert.Equal(walk.Host.Time.GetUtcNow().AddHours(1), JsonDocument.Parse(await muted.Content.ReadAsStringAsync()).RootElement.GetProperty("mutedUntil").GetDateTimeOffset());
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        // Muted for the admin only: Vera is pushed, and the feed has its row, marked pushed by her push.
        Assert.Equal([vera.Id], walk.Push.Calls.Select(call => call.UserId));
        AlertMatchRow row = Assert.Single(walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(walk.EventOf(1).Id), match => match.RuleId == rule);
        Assert.True(row.Pushed);

        // An hour later the mute is over.
        walk.Host.Time.Advance(TimeSpan.FromMinutes(61));
        await walk.WalkAsync(walk.Track("confirmed", 2, entered: [AlertWalk.GateZone]));
        Assert.Contains(Admin(walk), walk.Push.Calls.Skip(1).Select(call => call.UserId));
    }

    [Fact]
    public async Task Unmuting_ends_the_mute_at_once_and_a_mute_is_the_user_s_own()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.Host.SignInAsync();
        string rule = GateRule(walk);
        (await walk.Host.Client.PutAsJsonAsync($"api/v1/alert-rules/{rule}/mute", new { minutes = 60 })).EnsureSuccessStatusCode();
        RuleMuteStore mutes = walk.Host.Services.GetRequiredService<RuleMuteStore>();
        Assert.True(mutes.IsMuted(Admin(walk), rule, walk.Host.Time.GetUtcNow()));

        using HttpResponseMessage unmuted = await walk.Host.Client.DeleteAsync($"api/v1/alert-rules/{rule}/mute");
        using HttpResponseMessage tooLong = await walk.Host.Client.PutAsJsonAsync($"api/v1/alert-rules/{rule}/mute", new { minutes = 0 });
        using HttpResponseMessage unknown = await walk.Host.Client.PutAsJsonAsync("api/v1/alert-rules/no-such-rule/mute", new { minutes = 60 });

        Assert.Equal(HttpStatusCode.NoContent, unmuted.StatusCode);
        Assert.False(mutes.IsMuted(Admin(walk), rule, walk.Host.Time.GetUtcNow()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_rule_stored_as_armed_only_pushes_like_any_other()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.Host.SignInAsync();
        string rule = GateRule(walk);
        walk.EditRule(AlertWalk.GateZone, gate => gate with { ArmedOnly = true });

        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));

        Assert.Single(walk.Push.Calls);
        AlertMatchRow row = Assert.Single(walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(walk.EventOf(1).Id), match => match.RuleId == rule);
        Assert.True(row.Pushed);
    }
}
