using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Zones;

/// <summary>Excluded is true while the ground point is inside an exclude zone, with the enter and leave inertia of D10 (D9); Entered lists the zones entered by this step, Left those left.</summary>
public sealed record ZoneStep(bool Excluded, IReadOnlyList<string> Entered, IReadOnlyList<string> Left);

/// <summary>
/// Per camera: which zones each track is in, tested on the ground point, with the inertia of D10:
/// a track enters a zone after <see cref="EnterAfter"/> consecutive detections inside and leaves after
/// <see cref="LeaveAfter"/> outside. A track whose first detection is inside an exclude zone is excluded from the start.
/// A visit's In and Out are the times of the first detection of the run that confirmed it.
/// </summary>
public sealed class ZoneTracker
{
    public const int EnterAfter = 3, LeaveAfter = 3;

    private static readonly string[] None = [];

    private readonly ZoneSpec[] _zones;
    private readonly Dictionary<long, TrackState> _tracks = [];

    public ZoneTracker(IReadOnlyList<ZoneSpec> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        _zones = [.. zones.Where(z => z.Kind is "alert" or "exclude")];
    }

    public ZoneStep Step(long track, DateTimeOffset at, Box box)
    {
        if (!_tracks.TryGetValue(track, out TrackState? state))
        {
            state = new TrackState(_zones.Length);
            _tracks[track] = state;
        }

        (float x, float y) = box.GroundPoint;
        List<string>? entered = null;
        List<string>? left = null;
        bool excluded = false;

        for (int i = 0; i < _zones.Length; i++)
        {
            ZoneSpec zone = _zones[i];
            ZoneState zs = state.Zones[i];
            bool inside = zone.Shape.Contains(x, y);

            if (!zs.Started)
            {
                zs.Started = true;
                if (inside && zone.Kind == "exclude")
                {
                    // Excluded from its start: no inertia on the way in.
                    zs.In = true;
                    state.Visits.Add(new ZoneVisit(zone.Id, at, null));
                    zs.VisitIndex = state.Visits.Count - 1;
                    (entered ??= []).Add(zone.Id);
                }
            }

            if (inside)
            {
                zs.Outside = 0;
                if (!zs.In)
                {
                    if (zs.Inside == 0)
                    {
                        zs.RunStart = at;
                    }

                    zs.Inside++;
                    if (zs.Inside >= EnterAfter)
                    {
                        zs.In = true;
                        zs.Inside = 0;
                        state.Visits.Add(new ZoneVisit(zone.Id, zs.RunStart, null));
                        zs.VisitIndex = state.Visits.Count - 1;
                        (entered ??= []).Add(zone.Id);
                    }
                }
            }
            else
            {
                zs.Inside = 0;
                if (zs.In)
                {
                    if (zs.Outside == 0)
                    {
                        zs.RunStart = at;
                    }

                    zs.Outside++;
                    if (zs.Outside >= LeaveAfter)
                    {
                        zs.In = false;
                        zs.Outside = 0;
                        state.Visits[zs.VisitIndex] = state.Visits[zs.VisitIndex] with { Out = zs.RunStart };
                        (left ??= []).Add(zone.Id);
                    }
                }
            }

            if (zs.In && zone.Kind == "exclude")
            {
                excluded = true;
            }
        }

        return new ZoneStep(excluded, entered ?? (IReadOnlyList<string>)None, left ?? (IReadOnlyList<string>)None);
    }

    public IReadOnlyList<ZoneVisit> Visits(long track) =>
        _tracks.TryGetValue(track, out TrackState? state) ? [.. state.Visits] : [];

    public void Forget(long track) => _tracks.Remove(track);

    private sealed class ZoneState
    {
        public bool Started { get; set; }

        public bool In { get; set; }

        public int Inside { get; set; }

        public int Outside { get; set; }

        public DateTimeOffset RunStart { get; set; }

        public int VisitIndex { get; set; }
    }

    private sealed class TrackState
    {
        public TrackState(int zones)
        {
            Zones = new ZoneState[zones];
            for (int i = 0; i < zones; i++)
            {
                Zones[i] = new ZoneState();
            }
        }

        public ZoneState[] Zones { get; }

        public List<ZoneVisit> Visits { get; } = [];
    }
}
