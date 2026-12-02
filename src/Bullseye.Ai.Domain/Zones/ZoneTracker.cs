using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Domain.Zones;

/// <summary>Excluded is true while the ground point is inside an object mask that hides the track's label, with the enter and leave inertia of the zones; Entered lists the zones entered by this step, Left those left.</summary>
public sealed record ZoneStep(bool Excluded, IReadOnlyList<string> Entered, IReadOnlyList<string> Left);

/// <summary>
/// Per camera: which zones each track is in, tested on the ground point, with the zones' inertia:
/// a track enters a zone after <see cref="EnterAfter"/> consecutive detections inside and leaves after
/// <see cref="LeaveAfter"/> outside. A track whose first detection is inside an exclude zone is excluded from the start.
/// A visit's In and Out are the times of the first detection of the run that confirmed it.
/// </summary>
public sealed class ZoneTracker
{
    public const int EnterAfter = 3, LeaveAfter = 3;

    /// <summary>The newest visits kept per track; older closed ones are dropped.</summary>
    public const int MaxVisitsPerTrack = 64;

    private static readonly string[] None = [];

    private readonly ZoneSpec[] _zones;
    private readonly Dictionary<long, TrackState> _tracks = [];

    public ZoneTracker(IReadOnlyList<ZoneSpec> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        _zones = [.. zones.Where(z => ZoneKinds.IsZone(z.Kind) || ZoneKinds.IsObjectMask(z.Kind))];
    }

    /// <summary>
    /// One detection of a track. <paramref name="label"/> is this detection's: an object mask that names labels hides only those,
    /// and one that names none hides every label. What a mask hides is decided by the track's stable label, the one most of its
    /// detections named so far (the first on a tie), so a label that flickers between steps never flips the hiding; a track with no
    /// known label yet is hidden by every object mask.
    /// </summary>
    public ZoneStep Step(long track, DateTimeOffset at, Box box, string? label = null)
    {
        if (!_tracks.TryGetValue(track, out TrackState? state))
        {
            state = new TrackState(_zones.Length);
            _tracks[track] = state;
        }

        label = state.Vote(label);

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
                if (inside && Hides(zone, label))
                {
                    // Excluded from its start: no inertia on the way in.
                    zs.In = true;
                    AddVisit(state, zs, new ZoneVisit(zone.Id, at, null));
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
                        AddVisit(state, zs, new ZoneVisit(zone.Id, zs.RunStart, null));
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

            if (zs.In && Hides(zone, label))
            {
                excluded = true;
            }
        }

        return new ZoneStep(excluded, entered ?? (IReadOnlyList<string>)None, left ?? (IReadOnlyList<string>)None);
    }

    /// <summary>True when the zone is an object mask that hides this label: it names none (every label), or names this one.</summary>
    private static bool Hides(ZoneSpec zone, string? label) =>
        ZoneKinds.IsObjectMask(zone.Kind)
        && (zone.Labels.Count == 0 || label is null || zone.Labels.Contains(label, StringComparer.Ordinal));

    public IReadOnlyList<ZoneVisit> Visits(long track) =>
        _tracks.TryGetValue(track, out TrackState? state) ? [.. state.Visits] : [];

    /// <summary>Drops a track without closing its visits. Use <see cref="Close"/> when the track ended, so an open visit gets its Out.</summary>
    public void Forget(long track) => _tracks.Remove(track);

    /// <summary>Ends a track: stamps <paramref name="at"/> as Out on every open visit, forgets the track and returns its visits.</summary>
    public IReadOnlyList<ZoneVisit> Close(long track, DateTimeOffset at)
    {
        if (!_tracks.Remove(track, out TrackState? state))
        {
            return [];
        }

        for (int i = 0; i < state.Visits.Count; i++)
        {
            if (state.Visits[i].Out is null)
            {
                state.Visits[i] = state.Visits[i] with { Out = at };
            }
        }

        return [.. state.Visits];
    }

    private static void AddVisit(TrackState state, ZoneState zs, ZoneVisit visit)
    {
        // Bounded: past MaxVisitsPerTrack the oldest closed visit goes. Open visits (at most one per zone) are never evicted.
        if (state.Visits.Count >= MaxVisitsPerTrack)
        {
            int oldest = state.Visits.FindIndex(v => v.Out is not null);
            if (oldest >= 0)
            {
                state.Visits.RemoveAt(oldest);
                foreach (ZoneState other in state.Zones)
                {
                    if (other.In && other.VisitIndex > oldest)
                    {
                        other.VisitIndex--;
                    }
                }
            }
        }

        state.Visits.Add(visit);
        zs.VisitIndex = state.Visits.Count - 1;
    }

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

        private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
        private string? _stable;

        /// <summary>Counts this detection's label and gives back the track's stable one: the most counted, the earlier on a tie.</summary>
        public string? Vote(string? label)
        {
            if (label is not null)
            {
                int count = _labels.GetValueOrDefault(label) + 1;
                _labels[label] = count;
                if (_stable is null || count > _labels[_stable])
                {
                    _stable = label;
                }
            }

            return _stable;
        }
    }
}
