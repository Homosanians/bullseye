using Bullseye.Control.Domain.Filters;

namespace Bullseye.Tests.Unit.Filters;

/// <summary>The fact writer of one track (F2): what each step writes, and what it must not write again.</summary>
public sealed class TrackFactsTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 6, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Past_the_cap_the_older_visits_the_ai_host_sends_again_write_nothing_and_the_newest_stays()
    {
        // A person jittering on the zone's edge: 40 short visits, which the AI host sends whole with every change (up to 64 per track).
        TrackFacts facts = TrackFacts.Read(new Dictionary<string, string>(), Start);
        long startMs = Start.ToUnixTimeMilliseconds();
        var visits = new List<(string Zone, long InMs, long OutMs)>();
        for (int i = 0; i < 40; i++)
        {
            visits.Add(("z", startMs + (i * 2000), startMs + (i * 2000) + 1000));
            facts.Step(StepAt(startMs + (i * 2000) + 1500, [.. visits], entered: ["z"]));
        }

        facts.Step(StepAt(startMs + 80_000, [.. visits], entered: []));
        for (int n = 0; n < 5; n++)
        {
            Assert.Empty(facts.Step(StepAt(startMs + 82_000 + (n * 2000), [.. visits], entered: [])));
        }

        ZoneVisitFact newest = facts.Visits("z")[^1];
        Assert.Equal(EventFacts.MaxVisits, facts.Visits("z").Count);
        Assert.Equal((startMs + 78_000, 1000L, true), (newest.InMs, newest.DwellMs, newest.Moving));
    }

    [Fact]
    public void A_dwell_comes_of_age_once_for_each_threshold_however_many_steps()
    {
        TrackFacts facts = TrackFacts.Read(new Dictionary<string, string>(), Start);
        long startMs = Start.ToUnixTimeMilliseconds();
        (string, long, long)[] open = [("z", startMs, 0)];
        int writes = 0;
        for (int s = 1; s <= 60; s++)
        {
            writes += facts.Step(StepAt(startMs + (s * 1000), open, entered: [], thresholds: [new DwellThreshold("z", 30_000)])).ContainsKey("fact.zone.z") ? 1 : 0;
        }

        // The visit made at the first step, and its 30 s.
        Assert.Equal(2, writes);
    }

    private static TrackStep StepAt(long nowMs, IReadOnlyList<(string Zone, long InMs, long OutMs)> visits, string[] entered, IReadOnlyList<DwellThreshold>? thresholds = null) =>
        new(nowMs, null, visits, entered, Moving: true, FirstStep: false, Away: false, LookedFor: true, thresholds ?? [], _ => 0);
}
