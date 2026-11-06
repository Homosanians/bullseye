namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// One step of a track as the fact writer sees it (F2): a change from the AI host, or a pass of the sweep.
/// </summary>
/// <param name="NowMs">The moment of the step.</param>
/// <param name="EndMs">The track's end, on its last change; null while it goes on.</param>
/// <param name="Visits">The zone visits the step knows: a change's all (D10), the sweep's open ones. An out time of 0 is still inside.</param>
/// <param name="Entered">The zones that count as entered at this step: those entered now, and on the step the track is first seen moving
/// those it is inside (as an alert rule's Enters counts them).</param>
/// <param name="Moving">The track is moving (or has moved) by now.</param>
/// <param name="FirstStep">This is the track's first confirmed step, for a label the detector looks for.</param>
/// <param name="Away">A PTZ camera is away from home (D26): the zones pause, and their dwell with them.</param>
/// <param name="LookedFor">The camera's detector is on and looks for the track's label: the dwell anywhere in the picture counts.</param>
/// <param name="Thresholds">The distinct dwells the live filters ask for (<see cref="LiveFilters.Thresholds"/>).</param>
/// <param name="OthersInside">How many other open objects of ours are inside a zone now.</param>
/// <param name="Score">The track's best score by this step, as the alert rules read it at this step (F3: a least score at the match).</param>
/// <param name="LeastScores">The distinct least scores the live filters ask for (<see cref="LiveFilters.LeastScores"/>): a better score is written
/// only when it reaches one of them, so the writes follow those, never every rise.</param>
public sealed record TrackStep(
    long NowMs,
    long? EndMs,
    IReadOnlyList<(string Zone, long InMs, long OutMs)> Visits,
    IReadOnlyList<string> Entered,
    bool Moving,
    bool FirstStep,
    bool Away,
    bool LookedFor,
    IReadOnlyList<DwellThreshold> Thresholds,
    Func<string, int> OthersInside,
    double Score = 0,
    IReadOnlyList<double>? LeastScores = null)
{
    /// <summary>True when a score rising from <paramref name="written"/> to this step's reaches one of the least scores asked for.</summary>
    public bool Reaches(double written) => LeastScores is { } least && least.Any(min => written < min && min <= Score);
}

/// <summary>
/// The facts of one track as the box writes them into its event (R3; F2), kept between steps so that each step writes only what
/// changed. A dwell is written when it comes of age for one of the thresholds (each distinct one once, however many filters ask for it) and,
/// final, when the visit or the track ends; never per filter, never every second. Pure.
/// </summary>
public sealed class TrackFacts
{
    private readonly Dictionary<string, List<ZoneVisitFact>> _visits = new(StringComparer.Ordinal);
    private TrackFact _track;

    private TrackFacts(TrackFact track) => _track = track;

    /// <summary>The facts the event holds already (none for a new one), for a track that started at <paramref name="start"/>.</summary>
    public static TrackFacts Read(IReadOnlyDictionary<string, string> data, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(data);
        var facts = new TrackFacts(EventFacts.Track(data) ?? new TrackFact(start.ToUnixTimeMilliseconds(), 0, null, null, null));
        foreach (string key in data.Keys.Where(key => key.StartsWith(EventFacts.ZonePrefix, StringComparison.Ordinal)))
        {
            string zone = key[EventFacts.ZonePrefix.Length..];
            facts._visits[zone] = [.. EventFacts.Visits(data, zone)];
        }

        return facts;
    }

    /// <summary>The track's facts now.</summary>
    public TrackFact Track => _track;

    /// <summary>The visits of a zone as written so far.</summary>
    public IReadOnlyList<ZoneVisitFact> Visits(string zoneId) => _visits.TryGetValue(zoneId, out List<ZoneVisitFact>? list) ? list : [];

    /// <summary>Applies one step; returns the facts it changed, by key, as the event keeps them (none: nothing to write).</summary>
    public IReadOnlyDictionary<string, string> Step(TrackStep step)
    {
        ArgumentNullException.ThrowIfNull(step);
        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string zone, long inMs, long outMs) in step.Visits)
        {
            if (EventFacts.ZoneKey(zone) is null)
            {
                continue;
            }

            if (Visit(zone, inMs, step, touched) is not (List<ZoneVisitFact> list, int at))
            {
                continue;
            }

            ZoneVisitFact visit = list[at];
            if (outMs == 0 && step.EndMs is null && step.Score > 0 && (visit.Best is not { } best || step.Reaches(best)))
            {
                // The best score while inside: a Stays rule reads its least score at any sweep while the visit is open.
                visit = visit with { Best = step.Score };
                list[at] = visit;
                touched.Add(zone);
            }

            long? final = outMs > 0 ? outMs - inMs : step.EndMs is { } end ? end - inMs : null;
            long dwell = final ?? (step.Away ? visit.DwellMs : step.NowMs - inMs);
            if (dwell > visit.DwellMs && (final is not null || ComesOfAge(step, zone, visit.DwellMs, dwell)))
            {
                list[at] = visit with { DwellMs = dwell };
                touched.Add(zone);
            }
        }

        if (step.Moving)
        {
            foreach (string zone in step.Entered.Where(zone => EventFacts.ZoneKey(zone) is not null))
            {
                long inMs = step.Visits.Where(visit => visit.Zone == zone).Select(visit => (long?)visit.InMs).LastOrDefault() ?? step.NowMs;
                if (Visit(zone, inMs, step, touched) is (List<ZoneVisitFact> list, int at) && !list[at].Moving)
                {
                    list[at] = list[at] with { Moving = true, Score = step.Score };
                    touched.Add(zone);
                }
            }
        }

        TrackFact track = _track;
        if (step.FirstStep && track.FirstStepMs is null)
        {
            track = track with
            {
                FirstStepMs = step.NowMs,
                FirstScore = step.Score,
                FirstZones = [.. step.Entered.Concat(Inside(step)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            };
        }

        if (step.Moving && track.MovingMs is null)
        {
            track = track with { MovingMs = step.NowMs };
        }

        if (step.Moving && step.Away && track.AwayMovingMs is null)
        {
            track = track with { AwayMovingMs = step.NowMs };
        }

        if (step.EndMs is null && NextStep(track.Steps, step) is { } kept)
        {
            track = track with { Steps = kept };
        }

        if (step.LookedFor)
        {
            long? final = step.EndMs is { } end ? end - track.StartMs : null;
            long seen = final ?? step.NowMs - track.StartMs;
            if (seen > track.DwellMs && (final is not null || ComesOfAge(step, null, track.DwellMs, seen)))
            {
                track = track with { DwellMs = seen };
            }
        }

        var changed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string zone in touched)
        {
            changed[EventFacts.ZonePrefix + zone] = EventFacts.VisitsJson(_visits[zone]);
        }

        if (track != _track)
        {
            _track = track;
            changed[EventFacts.TrackKey] = track.ToJson();
        }

        return changed;
    }

    /// <summary>
    /// The visit of the zone with this in time, made when new (with the objects inside counted). Past <see cref="EventFacts.MaxVisits"/> a newer
    /// visit replaces the last; an older one, which the AI host sends again with every change (up to 64 per track), is none: null, so it writes
    /// nothing and never overwrites the newest.
    /// </summary>
    private (List<ZoneVisitFact> List, int At)? Visit(string zone, long inMs, TrackStep step, HashSet<string> touched)
    {
        if (!_visits.TryGetValue(zone, out List<ZoneVisitFact>? list))
        {
            list = [];
            _visits[zone] = list;
        }

        int at = list.FindIndex(visit => visit.InMs == inMs);
        if (at >= 0)
        {
            return (list, at);
        }

        var visit = new ZoneVisitFact(inMs, 0, false, 1 + step.OthersInside(zone));
        if (list.Count >= EventFacts.MaxVisits)
        {
            if (inMs < list[^1].InMs)
            {
                return null;
            }

            list[^1] = visit;
        }
        else
        {
            list.Add(visit);
        }

        touched.Add(zone);
        return (list, list.Count - 1);
    }

    /// <summary>The zones the track is inside at this step: its visits with no out time.</summary>
    private static IEnumerable<string> Inside(TrackStep step) =>
        step.Visits.Where(visit => visit.OutMs == 0 && EventFacts.ZoneKey(visit.Zone) is not null).Select(visit => visit.Zone);

    /// <summary>
    /// The steps with this one kept (F3), when it differs from the last in its zones, the camera away, moving or a score that reaches a least
    /// score asked for, or, while it moves
    /// with the camera away, starts another quarter of an hour; null when the last still stands for it.
    /// </summary>
    private static List<StepFact>? NextStep(IReadOnlyList<StepFact>? steps, TrackStep step)
    {
        string[] inside = [.. Inside(step).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var now = new StepFact(step.NowMs, inside, step.Away, step.Moving, step.Score);
        StepFact? last = steps is { Count: > 0 } ? steps[^1] : null;
        if (last is not null && last.Zones.SequenceEqual(inside, StringComparer.Ordinal) && last.Away == step.Away && last.Moving == step.Moving
            && !step.Reaches(last.Score) && !(step.Away && step.Moving && last.AtMs / EventFacts.StepSlotMs != step.NowMs / EventFacts.StepSlotMs))
        {
            return null;
        }

        List<StepFact> kept = [.. steps ?? []];
        if (kept.Count >= EventFacts.MaxSteps)
        {
            kept[^1] = now;
        }
        else
        {
            kept.Add(now);
        }

        return kept;
    }

    /// <summary>A dwell that passed one of the zone's thresholds since it was last written.</summary>
    private static bool ComesOfAge(TrackStep step, string? zone, long written, long now) =>
        step.Thresholds.Any(threshold => threshold.ZoneId == zone && written < threshold.Ms && threshold.Ms <= now);
}
