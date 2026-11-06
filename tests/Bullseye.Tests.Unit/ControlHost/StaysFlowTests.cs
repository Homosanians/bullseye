using Bullseye.Ai.Domain.Paths;
using Bullseye.Contracts.Ai;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Store;
using Google.Protobuf;
using Microsoft.Extensions.DependencyInjection;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// The triggers of a project decision on a real host (1d Task 15c): Enters only for a moving object, and Stays N seconds with the detector kept
/// awake. The walk's changes carry real ground-point paths (D8) and zone visits with their in and out times (D10), as the AI host sends them.
/// </summary>
public sealed class StaysFlowTests
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(2);

    [Fact]
    public async Task A_car_first_seen_standing_in_the_zone_does_not_fire_enters()
    {
        // Seen at dawn in the drive: its box grows with the light, which moved its ground point enough to be confirmed, and then it stands.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        var car = new Walker(walk, 1, "vehicle");
        DateTimeOffset inAt = walk.Host.Time.GetUtcNow();

        await walk.WalkAsync(car.Confirmed(0.5f, 0.7f, entered: [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, inAt)));
        for (int i = 0; i < 10; i++)
        {
            walk.Host.Time.Advance(Step);
            await walk.WalkAsync(car.Updated(0.5f + (i % 2 * 0.004f), 0.7f, entered: [], new Visit(AlertWalk.DriveZone, inAt)));
        }

        await walk.WalkAsync(car.Ended(0.5f, 0.7f, new Visit(AlertWalk.DriveZone, inAt, walk.Host.Time.GetUtcNow())));

        Assert.Empty(walk.Push.Calls);
        Assert.Empty(car.Matches());
        Assert.Equal(ObjectStore.Detection, car.Severity());
    }

    [Fact]
    public async Task A_car_driving_in_fires_enters_once()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        var car = new Walker(walk, 1, "vehicle");

        await walk.WalkAsync(car.Confirmed(0.5f, 0.3f, entered: []));
        walk.Host.Time.Advance(Step);
        DateTimeOffset inAt = walk.Host.Time.GetUtcNow();
        await walk.WalkAsync(car.Updated(0.5f, 0.45f, entered: [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, inAt)));
        walk.Host.Time.Advance(Step);
        await walk.WalkAsync(car.Updated(0.5f, 0.6f, entered: [], new Visit(AlertWalk.DriveZone, inAt)));
        await walk.WalkAsync(car.Ended(0.5f, 0.6f, new Visit(AlertWalk.DriveZone, inAt, walk.Host.Time.GetUtcNow())));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal(walk.RuleTrigger(AlertWalk.DriveZone), call.Notice.Trigger);
        AlertMatchRow row = Assert.Single(car.Matches());
        Assert.Equal((MatchTriggers.Enters, inAt), (row.Trigger, row.Start));
    }

    [Fact]
    public async Task A_car_confirmed_at_the_zone_edge_fires_enters_at_its_next_step_once_it_moves_on()
    {
        // The AI host confirms a track only once it moved (D23), so one first seen inside counts from there: the next step that moves on fires.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        var car = new Walker(walk, 1, "vehicle");
        DateTimeOffset inAt = walk.Host.Time.GetUtcNow();

        await walk.WalkAsync(car.Confirmed(0.5f, 0.52f, entered: [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, inAt)));
        Assert.Empty(walk.Push.Calls);

        walk.Host.Time.Advance(Step);
        await walk.WalkAsync(car.Updated(0.5f, 0.6f, entered: [], new Visit(AlertWalk.DriveZone, inAt)));
        walk.Host.Time.Advance(Step);
        await walk.WalkAsync(car.Updated(0.5f, 0.7f, entered: [], new Visit(AlertWalk.DriveZone, inAt)));

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal(walk.RuleTrigger(AlertWalk.DriveZone), call.Notice.Trigger);
        Assert.Equal(MatchTriggers.Enters, Assert.Single(car.Matches()).Trigger);
    }

    [Fact]
    public async Task A_car_parked_in_the_zone_that_drives_off_does_not_fire_enters()
    {
        // It was seen standing there: leaving is no entry. Driving back in afterwards is.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        var car = new Walker(walk, 1, "vehicle");
        DateTimeOffset inAt = walk.Host.Time.GetUtcNow();
        await walk.WalkAsync(car.Confirmed(0.5f, 0.7f, entered: [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, inAt)));
        for (int i = 0; i < 10; i++)
        {
            walk.Host.Time.Advance(Step);
            await walk.WalkAsync(car.Updated(0.5f + (i % 2 * 0.004f), 0.7f, entered: [], new Visit(AlertWalk.DriveZone, inAt)));
        }

        walk.Host.Time.Advance(Step);
        await walk.WalkAsync(car.Updated(0.5f, 0.8f, entered: [], new Visit(AlertWalk.DriveZone, inAt)));
        walk.Host.Time.Advance(Step);
        DateTimeOffset outAt = walk.Host.Time.GetUtcNow();
        await walk.WalkAsync(car.Updated(0.5f, 0.95f, entered: [], new Visit(AlertWalk.DriveZone, inAt, outAt)));
        Assert.Empty(walk.Push.Calls);
        Assert.Empty(car.Matches());

        // Back into the drive, moving: that is an entry.
        walk.Host.Time.Advance(TimeSpan.FromSeconds(6));
        DateTimeOffset backAt = walk.Host.Time.GetUtcNow();
        await walk.WalkAsync(car.Updated(0.5f, 0.8f, entered: [AlertWalk.DriveZone], new Visit(AlertWalk.DriveZone, inAt, outAt), new Visit(AlertWalk.DriveZone, backAt)));
        Assert.Equal((MatchTriggers.Enters, backAt), (Assert.Single(car.Matches()).Trigger, car.Matches()[0].Start));
        Assert.Single(walk.Push.Calls);
    }

    [Fact]
    public async Task Stays_fires_once_per_visit_after_n_seconds()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        MakeStays(walk, AlertWalk.GateZone, 30);
        var person = new Walker(walk, 1);
        DateTimeOffset inAt = await person.WalkInAsync(AlertWalk.GateZone);

        while (walk.Host.Time.GetUtcNow() < inAt.AddSeconds(60))
        {
            Assert.True(walk.Host.Time.GetUtcNow() >= inAt.AddSeconds(30) || person.Matches().Count == 0);
            await person.StandAsync(new Visit(AlertWalk.GateZone, inAt));
        }

        AlertMatchRow row = Assert.Single(person.Matches());
        Assert.Equal((MatchTriggers.Stays, inAt.AddSeconds(30), inAt.ToUnixTimeMilliseconds()), (row.Trigger, row.Start, row.VisitMs));
        Assert.Equal(AlertWalk.GateZone, Assert.Single(row.Zones));
        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal(walk.RuleTrigger(AlertWalk.GateZone), call.Notice.Trigger);
        Assert.Equal(ObjectStore.Alert, person.Severity());
    }

    [Fact]
    public async Task A_short_occlusion_does_not_restart_the_clock()
    {
        // The AI host's leave inertia (D10) keeps the visit open while the person is hidden for a moment: its in time stays.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        MakeStays(walk, AlertWalk.GateZone, 30);
        var person = new Walker(walk, 1);
        DateTimeOffset inAt = await person.WalkInAsync(AlertWalk.GateZone);
        for (int i = 0; i < 5; i++)
        {
            await person.StandAsync(new Visit(AlertWalk.GateZone, inAt));
        }

        // Hidden behind a passing van for 6 s: no change comes.
        for (int i = 0; i < 3; i++)
        {
            walk.Host.Time.Advance(Step);
            await person.SweepAsync();
        }

        while (walk.Host.Time.GetUtcNow() < inAt.AddSeconds(40))
        {
            await person.StandAsync(new Visit(AlertWalk.GateZone, inAt));
        }

        AlertMatchRow row = Assert.Single(person.Matches());
        Assert.Equal(inAt.AddSeconds(30), row.Start);
    }

    [Fact]
    public async Task Leaving_and_coming_back_is_a_new_visit()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        MakeStays(walk, AlertWalk.GateZone, 30);
        var person = new Walker(walk, 1);
        DateTimeOffset firstIn = await person.WalkInAsync(AlertWalk.GateZone);
        while (walk.Host.Time.GetUtcNow() < firstIn.AddSeconds(34))
        {
            await person.StandAsync(new Visit(AlertWalk.GateZone, firstIn));
        }

        walk.Host.Time.Advance(Step);
        DateTimeOffset firstOut = walk.Host.Time.GetUtcNow();
        await walk.WalkAsync(person.Updated(0.5f, 0.3f, entered: [], new Visit(AlertWalk.GateZone, firstIn, firstOut)));
        walk.Host.Time.Advance(TimeSpan.FromSeconds(4));
        DateTimeOffset secondIn = walk.Host.Time.GetUtcNow();
        Visit[] back = [new(AlertWalk.GateZone, firstIn, firstOut), new(AlertWalk.GateZone, secondIn)];
        await walk.WalkAsync(person.Updated(0.5f, 0.6f, entered: [AlertWalk.GateZone], back));
        while (walk.Host.Time.GetUtcNow() < secondIn.AddSeconds(34))
        {
            await person.StandAsync(back);
        }

        Assert.Equal([firstIn.ToUnixTimeMilliseconds(), secondIn.ToUnixTimeMilliseconds()], person.Matches().Select(row => row.VisitMs).Order());
        Assert.All(person.Matches(), row => Assert.Equal(MatchTriggers.Stays, row.Trigger));
        // One push per track: the second visit is a row of the feed, not a second push.
        Assert.Single(walk.Push.Calls);
    }

    [Fact]
    public async Task A_stays_rule_without_zones_counts_from_the_first_sighting()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync(alertZones: false);
        AlertRuleStore rules = walk.Host.Services.GetRequiredService<AlertRuleStore>();
        Edit(walk, rules.List().Single(ZoneRuleShim.IsObjectsAnywhere), rule => rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, 30) });
        var person = new Walker(walk, 1);

        await walk.WalkAsync(person.Confirmed(0.5f, 0.3f, entered: []));
        Assert.Empty(walk.Push.Calls);
        Assert.Contains(person.Wakes(), wake => wake.Until == person.Start.AddSeconds(30) + AlertRules.StaysWakeMargin);
        while (walk.Host.Time.GetUtcNow() < person.Start.AddSeconds(40))
        {
            Assert.True(walk.Host.Time.GetUtcNow() >= person.Start.AddSeconds(30) || person.Matches().Count == 0);
            await person.StandAsync();
        }

        AlertMatchRow row = Assert.Single(person.Matches());
        Assert.Equal((MatchTriggers.Stays, person.Start.AddSeconds(30), person.Start.ToUnixTimeMilliseconds()), (row.Trigger, row.Start, row.VisitMs));
        Assert.Empty(row.Zones);
        Assert.Single(walk.Push.Calls);
    }

    [Fact]
    public async Task Entering_a_stays_zone_keeps_the_detector_awake_for_n_seconds_and_a_margin()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        MakeStays(walk, AlertWalk.GateZone, 30);
        var person = new Walker(walk, 1);

        await walk.WalkAsync(person.Confirmed(0.5f, 0.3f, entered: []));
        Assert.Empty(person.Wakes());
        DateTimeOffset inAt = await person.WalkInAsync(AlertWalk.GateZone);

        (string camera, DateTimeOffset until, string source, string kind) = Assert.Single(person.Wakes());
        Assert.Equal(("gate", inAt.AddSeconds(40), AnalysisSources.ServerAnalytics, MatchTriggers.Stays), (camera, until, source, kind));
    }

    [Fact]
    public async Task The_keep_awake_is_never_renewed_past_its_limit()
    {
        await using AlertWalk walk = await AlertWalk.StartAsync();
        MakeStays(walk, AlertWalk.GateZone, 30);
        var person = new Walker(walk, 1);
        DateTimeOffset inAt = await person.WalkInAsync(AlertWalk.GateZone);
        while (walk.Host.Time.GetUtcNow() < inAt.AddSeconds(40))
        {
            await person.StandAsync(new Visit(AlertWalk.GateZone, inAt));
        }

        int renewals = person.Wakes().Count;
        Assert.True(renewals > 10, $"Renewed {renewals} times while inside.");
        for (int i = 0; i < 20; i++)
        {
            await person.StandAsync(new Visit(AlertWalk.GateZone, inAt));
        }

        Assert.Equal(renewals, person.Wakes().Count);
        Assert.All(person.Wakes(), wake => Assert.Equal(inAt.AddSeconds(40), wake.Until));
    }

    [Fact]
    public async Task A_stays_match_follows_the_one_push_rule()
    {
        // The Porch (Enters) and the Gate (Stays 30 s) cover the same ground: the porch pushes, the stay is a row of the feed and no push.
        await using AlertWalk walk = await AlertWalk.StartAsync();
        MakeStays(walk, AlertWalk.GateZone, 30);
        var person = new Walker(walk, 1);
        await walk.WalkAsync(person.Confirmed(0.5f, 0.3f, entered: []));
        walk.Host.Time.Advance(Step);
        DateTimeOffset inAt = walk.Host.Time.GetUtcNow();
        Visit[] inside = [new(AlertWalk.GateZone, inAt), new(AlertWalk.PorchZone, inAt)];
        await walk.WalkAsync(person.Updated(0.5f, 0.6f, entered: [AlertWalk.GateZone, AlertWalk.PorchZone], inside));
        while (walk.Host.Time.GetUtcNow() < inAt.AddSeconds(36))
        {
            await person.StandAsync(inside);
        }

        FakeNotificationChannel.Call call = Assert.Single(walk.Push.Calls);
        Assert.Equal(walk.RuleTrigger(AlertWalk.PorchZone), call.Notice.Trigger);
        Assert.Equal([MatchTriggers.Enters, MatchTriggers.Stays], person.Matches().Select(row => row.Trigger).Order());
        BoxEvent e = person.Event();
        Assert.Contains(walk.Host.Services.GetRequiredService<AlertRuleStore>().List().Single(rule => rule.FromZoneId == AlertWalk.GateZone).Id,
            e.Data[AlertData.Rules].Split(','));
    }

    private static void MakeStays(AlertWalk walk, string zoneId, int seconds) =>
        walk.EditRule(zoneId, rule => rule with { Trigger = new RuleTrigger(RuleTriggerKind.Stays, seconds) });

    private static void Edit(AlertWalk walk, Rule rule, Func<Rule, Rule> change)
    {
        AlertRuleStore rules = walk.Host.Services.GetRequiredService<AlertRuleStore>();
        walk.Host.Services.GetRequiredService<ControlDatabase>().Write((connection, transaction) =>
        {
            rules.Update(connection, transaction, change(rule));
            return 0;
        });
    }

    /// <summary>A zone visit as the AI host sends it: open while <paramref name="Out"/> is null.</summary>
    internal sealed record Visit(string Zone, DateTimeOffset In, DateTimeOffset? Out = null);

    /// <summary>One tracked object of the walk, started now, whose changes carry its ground-point path: the whole path when confirmed, then each tail.</summary>
    internal sealed class Walker(AlertWalk walk, int n, string label = "person")
    {
        private int _ms;
        private float _x = 0.5f, _y = 0.3f;

        public DateTimeOffset Start { get; } = walk.Host.Time.GetUtcNow();

        public TrackChange Confirmed(float x, float y, string[] entered, params Visit[] visits)
        {
            // The AI host confirms a track once its ground point moved (D23): from 0.05 above to here.
            _ms = 400;
            return Change("confirmed", entered, visits, [(0, x, y - 0.05f), (_ms, x, y)], x, y);
        }

        public TrackChange Updated(float x, float y, string[] entered, params Visit[] visits)
        {
            _ms += 2000;
            return Change("updated", entered, visits, [(_ms, x, y)], x, y);
        }

        public TrackChange Ended(float x, float y, params Visit[] visits)
        {
            TrackChange change = Change("ended", [], visits, [(0, x, y), (_ms + 100, x, y)], x, y);
            change.EndUnixMs = walk.Host.Time.GetUtcNow().ToUnixTimeMilliseconds();
            return change;
        }

        /// <summary>Confirmed outside, then walks into the zone two seconds later; returns the visit's in time.</summary>
        public async Task<DateTimeOffset> WalkInAsync(string zone)
        {
            if (_ms == 0)
            {
                await walk.WalkAsync(Confirmed(0.5f, 0.3f, entered: []));
            }

            walk.Host.Time.Advance(Step);
            DateTimeOffset inAt = walk.Host.Time.GetUtcNow();
            await walk.WalkAsync(Updated(0.5f, 0.6f, entered: [zone], new Visit(zone, inAt)));
            return inAt;
        }

        /// <summary>Two seconds later, standing where it was (a jitter well under the moving distance), then a pass of the stays sweep.</summary>
        public async Task StandAsync(params Visit[] visits)
        {
            walk.Host.Time.Advance(Step);
            _ms += 2000;
            float jitter = _ms % 4000 == 0 ? 0.002f : 0;
            await walk.WalkAsync(Change("updated", [], visits, [(_ms, _x + jitter, _y)], _x, _y));
            await SweepAsync();
        }

        /// <summary>One pass of the stays sweep, as its timer runs it, with what it put on the bus handed to the dispatcher.</summary>
        public async Task SweepAsync()
        {
            walk.Host.Services.GetRequiredService<AnalysisResultsIngest>().SweepStays();
            await walk.WalkAsync();
        }

        public ObjectRow Object() => walk.Host.Services.GetRequiredService<ObjectStore>().ByTrack("gate", walk.TrackId(n), Start)!;

        public BoxEvent Event() => walk.Host.Events.Find(Object().EventId!)!;

        public IReadOnlyList<AlertMatchRow> Matches() => walk.Host.Services.GetRequiredService<AlertMatchStore>().ForEvent(Object().EventId!);

        public string Severity()
        {
            ObjectRow row = Object();
            return walk.Host.Services.GetRequiredService<ObjectStore>().ItemsAround("gate", row.Start).AtOrBefore!.Severity;
        }

        /// <summary>The detector wakes asked for this walk's stays rules.</summary>
        public IReadOnlyList<(string CameraId, DateTimeOffset Until, string Source, string Kind)> Wakes() =>
            [.. ((FakeAiHost)walk.Host.Services.GetRequiredService<IAiHost>()).Triggers.Where(wake => wake.Kind == MatchTriggers.Stays)];

        private TrackChange Change(string phase, string[] entered, Visit[] visits, (int Ms, float X, float Y)[] ground, float x, float y)
        {
            (_x, _y) = (x, y);
            TrackChange change = walk.Track(phase, n, label, entered);
            change.StartUnixMs = Start.ToUnixTimeMilliseconds();
            change.GroundPointPath = ByteString.CopyFrom(PathCodec.WriteGround(ground));
            change.Zones.Clear();
            foreach (Visit visit in visits)
            {
                change.Zones.Add(new ZoneVisit { ZoneId = visit.Zone, InUnixMs = visit.In.ToUnixTimeMilliseconds(), OutUnixMs = visit.Out?.ToUnixTimeMilliseconds() ?? 0 });
            }

            return change;
        }
    }
}
