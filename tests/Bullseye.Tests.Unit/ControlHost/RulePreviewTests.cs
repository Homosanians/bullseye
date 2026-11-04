using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The preview of a drafted rule (1d Task 15b): what it would have matched in the last 24 hours, read from the stored objects and
/// the zones they were in, never from the detector; and only on cameras the one asking may see.
/// </summary>
public sealed class RulePreviewTests
{
    private static Rule GateRule(AlertWalk walk) => walk.Host.Services.GetRequiredService<AlertRuleStore>().List().Single(rule => rule.FromZoneId == AlertWalk.GateZone);

    /// <summary>A change of a new track that starts now, so it is inside the preview's last 24 hours.</summary>
    private static TrackChange Fresh(AlertWalk walk, int n, string[]? entered = null)
    {
        TrackChange change = walk.Track("confirmed", n, entered: entered);
        change.StartUnixMs = walk.Host.Time.GetUtcNow().ToUnixTimeMilliseconds();
        return change;
    }

    [Fact]
    public async Task The_preview_counts_matches_of_the_last_24_hours_from_stored_objects()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(walk.Track("confirmed", 1, entered: [AlertWalk.GateZone]));
        walk.Host.Time.Advance(TimeSpan.FromHours(25));
        DateTimeOffset now = walk.Host.Time.GetUtcNow();
        await walk.WalkAsync(Fresh(walk, 2, [AlertWalk.GateZone]), Fresh(walk, 3, [AlertWalk.PorchZone]), Fresh(walk, 4));
        Rule gate = GateRule(walk);

        PreviewResult preview = walk.Host.Services.GetRequiredService<RulePreview>().Run(gate, _ => true);

        // Only the fresh track at the gate: the first is older than 24 hours, the others were not at the gate.
        Assert.Equal((1, false), (preview.Count, preview.Estimated));
        ObjectRow fresh = walk.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", walk.TrackId(2), now)!;
        PreviewRow row = Assert.Single(preview.Rows);
        AlertMatchRow kept = Assert.Single(walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(fresh.EventId!), match => match.RuleId == gate.Id);
        Assert.Equal((fresh.Id, kept.Start, kept.Trigger), (row.ObjectId, row.At, row.Trigger));
        Assert.Equal(kept.Zones, row.Zones);

        // The route answers the same for the rule as an admin drafts it.
        await walk.Host.SignInAsync();
        JsonElement drafted = JsonDocument.Parse(await walk.Host.Client.GetStringAsync("api/v1/alert-rules")).RootElement.EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == gate.Id);
        using HttpResponseMessage answer = await walk.Host.Client.PostAsJsonAsync("api/v1/alert-rules/preview", drafted);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        JsonElement body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(1, body.GetProperty("count").GetInt32());
        Assert.Equal(fresh.Id, body.GetProperty("rows")[0].GetProperty("objectId").GetString());
    }

    [Fact]
    public async Task The_preview_of_a_stays_rule_counts_the_objects_that_entered_its_zones_and_says_the_stay_is_not_checked()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(Fresh(walk, 1, [AlertWalk.GateZone]), Fresh(walk, 2, [AlertWalk.GateZone]), Fresh(walk, 3, [AlertWalk.PorchZone]));
        Rule gate = GateRule(walk);
        RulePreview previews = walk.Host.Services.GetRequiredService<RulePreview>();

        PreviewResult stays = previews.Run(gate with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) }, _ => true);
        PreviewResult enters = previews.Run(gate, _ => true);

        // Only the zones an object was in are stored, not how long it stayed: the count is an upper bound, and the answer says so.
        Assert.Equal((2, true), (stays.Count, stays.StaysApproximate));
        Assert.All(stays.Rows, row => Assert.Equal(MatchTriggers.Stays, row.Trigger));
        Assert.All(stays.Rows, row => Assert.Equal([AlertWalk.GateZone], row.Zones));
        Assert.Equal((2, false), (enters.Count, enters.StaysApproximate));
    }

    [Fact]
    public async Task The_preview_never_shows_cameras_the_admin_cannot_see()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        await walk.WalkAsync(Fresh(walk, 1, [AlertWalk.GateZone]));
        RulePreview previews = walk.Host.Services.GetRequiredService<RulePreview>();

        PreviewResult hidden = previews.Run(GateRule(walk), camera => camera != "gate");
        PreviewResult seen = previews.Run(GateRule(walk), _ => true);

        Assert.Equal((0, 0), (hidden.Count, hidden.Rows.Count));
        Assert.Equal((1, 1), (seen.Count, seen.Rows.Count));
    }
}
