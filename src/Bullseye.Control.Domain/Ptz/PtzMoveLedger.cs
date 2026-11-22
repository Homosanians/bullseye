namespace Bullseye.Control.Domain.Ptz;

/// <summary>Which kind of move a step of the way back is.</summary>
public enum PtzUndoKind
{
    /// <summary>A relative move by <see cref="PtzUndoMove.Pan"/>, <see cref="PtzUndoMove.Tilt"/> and <see cref="PtzUndoMove.Zoom"/>, which ends by itself.</summary>
    Relative,

    /// <summary>A continuous move at those velocities for <see cref="PtzUndoMove.Length"/>, then a stop.</summary>
    Continuous,
}

/// <summary>
/// One step of the way back home: the inverse of moves the box sent, in the space they were sent in (the values as the camera got them, after the axis
/// corrections and the scaling). <see cref="Zoom"/> is null for a relative move that leaves the zoom alone.
/// </summary>
public sealed record PtzUndoMove(PtzUndoKind Kind, double Pan, double Tilt, double? Zoom, bool Fov, TimeSpan Length)
{
    /// <summary>
    /// The same step for a camera that moves on one axis at a time: one step per axis, pan first. A continuous step keeps its velocity on each axis and its
    /// length, so each axis travels what it did.
    /// </summary>
    public IReadOnlyList<PtzUndoMove> PerAxis()
    {
        if (Pan == 0 || Tilt == 0)
        {
            return [this];
        }

        return Kind == PtzUndoKind.Relative
            ? [this with { Tilt = 0 }, this with { Pan = 0, Zoom = null }]
            : [this with { Tilt = 0 }, this with { Pan = 0, Zoom = 0 }];
    }
}

/// <summary>
/// The moves the box itself sent a camera since it was last home (undo the moves), for a camera that can't say where it points and
/// whose own home does not work (<see cref="PtzCapabilities.UndoesMoves"/>): its way home is the same moves backwards. Relative moves are kept by their
/// amounts, continuous ones by speed and how long they ran: from the camera taking one until the next send, a stop, or the camera's own timeout.
/// <para>
/// Anything that can't be undone breaks it: a move to a preset, a position or the camera's own home, and a send whose outcome is unknown (it failed or
/// timed out, and may have moved the camera). Broken, the camera's position is unknown until a person says it is home (<see cref="Reset"/>). Moves the
/// box did not send (the camera's own patrol, a person in its web page) can't be seen on such a camera at all.
/// </para>
/// Thread-safe: the camera's sends and the way home run on different threads.
/// </summary>
public sealed class PtzMoveLedger
{
    /// <summary>The largest amount one relative step in the generic space carries on an axis when the camera names no range: its standard range.</summary>
    public const double MostPerStep = 1.0;

    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private Open? _open;
    private string? _brokenBy;

    /// <summary>Why the position is unknown; null while the ledger holds.</summary>
    public string? BrokenBy
    {
        get
        {
            lock (_gate)
            {
                return _brokenBy;
            }
        }
    }

    /// <summary>True when the moves since home can't be undone: the position is unknown.</summary>
    public bool Broken => BrokenBy is not null;

    /// <summary>True when nothing was sent since home and nothing broke it.</summary>
    public bool AtHome
    {
        get
        {
            lock (_gate)
            {
                return _brokenBy is null && _entries.Count == 0 && _open is null;
            }
        }
    }

    /// <summary>A relative move the camera took.</summary>
    public void Relative(DateTimeOffset at, double pan, double tilt, double? zoom, bool fov)
    {
        lock (_gate)
        {
            CloseLocked(at);
            if (_brokenBy is null && (pan != 0 || tilt != 0 || zoom is not (null or 0)))
            {
                _entries.Add(new Entry(PtzUndoKind.Relative, pan, tilt, zoom, fov, TimeSpan.Zero));
            }
        }
    }

    /// <summary>
    /// A continuous move the camera took at <paramref name="at"/>; it runs until the next send or a stop, or for <paramref name="holds"/> (its own timeout)
    /// when nothing comes. A refresh of a held joystick closes the one before it.
    /// </summary>
    public void Continuous(DateTimeOffset at, double pan, double tilt, double zoom, TimeSpan holds)
    {
        lock (_gate)
        {
            CloseLocked(at);
            if (_brokenBy is null && (pan != 0 || tilt != 0 || zoom != 0))
            {
                _open = new Open(at, pan, tilt, zoom, holds);
            }
        }
    }

    /// <summary>A stop the camera took: a continuous move under way ends here.</summary>
    public void Stopped(DateTimeOffset at)
    {
        lock (_gate)
        {
            CloseLocked(at);
        }
    }

    /// <summary>Something that can't be undone: the position is unknown from here, whatever comes after, until <see cref="Reset"/>.</summary>
    public void Break(string why)
    {
        ArgumentException.ThrowIfNullOrEmpty(why);
        lock (_gate)
        {
            _brokenBy ??= why;
            _entries.Clear();
            _open = null;
        }
    }

    /// <summary>The camera is home (it went there, or a person says so): nothing to undo.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _brokenBy = null;
            _entries.Clear();
            _open = null;
        }
    }

    /// <summary>True while a continuous move the camera took still runs at <paramref name="at"/> (no stop, its timeout not reached).</summary>
    public bool Moving(DateTimeOffset at)
    {
        lock (_gate)
        {
            return _open is { } open && at < open.At + open.Holds;
        }
    }

    /// <summary>
    /// The way back from <paramref name="at"/>: the inverse of every move, last first. Relative moves next to each other in one space are summed into one
    /// (in the field-of-view space only while the zoom does not change, since its amounts depend on it); continuous moves next to each other are summed by
    /// speed × time into one, run at the fastest speed among them. A summed step wider than the camera's relative range on an axis (<paramref name="spaces"/>)
    /// goes as several equal ones. Null when the ledger is broken; empty when the camera is home.
    /// </summary>
    public IReadOnlyList<PtzUndoMove>? Undo(DateTimeOffset at, PtzRelativeSpaces? spaces = null)
    {
        List<Entry> entries;
        lock (_gate)
        {
            if (_brokenBy is not null)
            {
                return null;
            }

            entries = [.. _entries];
            if (_open is { } open)
            {
                entries.Add(open.Until(at));
            }
        }

        var moves = new List<PtzUndoMove>();
        int i = entries.Count - 1;
        while (i >= 0)
        {
            Entry last = entries[i];
            int first = i;
            while (first > 0 && Joins(entries[first - 1], last))
            {
                first--;
            }

            moves.AddRange(last.Kind == PtzUndoKind.Relative ? RelativeBack(entries, first, i, spaces) : ContinuousBack(entries, first, i));
            i = first - 1;
        }

        return moves;
    }

    private static bool Joins(Entry earlier, Entry later) =>
        earlier.Kind == later.Kind
        && (later.Kind == PtzUndoKind.Continuous || (earlier.Fov == later.Fov && (!later.Fov || (earlier.Zoom is null or 0 && later.Zoom is null or 0))));

    private static List<PtzUndoMove> RelativeBack(List<Entry> entries, int from, int to, PtzRelativeSpaces? spaces)
    {
        double pan = 0, tilt = 0, zoom = 0;
        bool zooms = false;
        for (int k = from; k <= to; k++)
        {
            pan += entries[k].Pan;
            tilt += entries[k].Tilt;
            if (entries[k].Zoom is { } z)
            {
                zoom += z;
                zooms = true;
            }
        }

        bool fov = entries[to].Fov;
        var moves = new List<PtzUndoMove>();
        if (Math.Max(Math.Max(Math.Abs(pan), Math.Abs(tilt)), Math.Abs(zoom)) < 1e-9)
        {
            return moves;
        }

        int parts = Math.Max(1, Math.Max(Parts(pan, fov ? spaces?.FovPan : spaces?.Pan, fov), Math.Max(Parts(tilt, fov ? spaces?.FovTilt : spaces?.Tilt, fov), Parts(zoom, fov ? spaces?.FovZoom : spaces?.Zoom, fov))));
        for (int part = 0; part < parts; part++)
        {
            moves.Add(new PtzUndoMove(PtzUndoKind.Relative, -pan / parts, -tilt / parts, zooms ? -zoom / parts : null, fov, TimeSpan.Zero));
        }

        return moves;
    }

    /// <summary>How many equal steps an axis's amount needs within its range: the generic space's standard range where the camera names none, any amount in the field-of-view space then.</summary>
    private static int Parts(double amount, PtzSpan? span, bool fov)
    {
        double reach = span is { } range ? Math.Min(Math.Abs(range.Min), Math.Abs(range.Max)) : fov ? double.PositiveInfinity : MostPerStep;
        return reach <= 0 || double.IsInfinity(reach) ? 1 : Math.Max(1, (int)Math.Ceiling((Math.Abs(amount) / reach) - 1e-9));
    }

    private static List<PtzUndoMove> ContinuousBack(List<Entry> entries, int from, int to)
    {
        double pan = 0, tilt = 0, zoom = 0, speed = 0;
        for (int k = from; k <= to; k++)
        {
            Entry entry = entries[k];
            double seconds = entry.Length.TotalSeconds;
            double z = entry.Zoom ?? 0;
            pan += entry.Pan * seconds;
            tilt += entry.Tilt * seconds;
            zoom += z * seconds;
            if (seconds > 0)
            {
                speed = Math.Max(speed, Math.Max(Math.Max(Math.Abs(entry.Pan), Math.Abs(entry.Tilt)), Math.Abs(z)));
            }
        }

        double most = Math.Max(Math.Max(Math.Abs(pan), Math.Abs(tilt)), Math.Abs(zoom));
        if (most < 1e-9 || speed <= 0)
        {
            return [];
        }

        double length = most / speed;
        return [new PtzUndoMove(PtzUndoKind.Continuous, -pan / length, -tilt / length, -zoom / length, false, TimeSpan.FromSeconds(length))];
    }

    private void CloseLocked(DateTimeOffset at)
    {
        if (_open is { } open)
        {
            _entries.Add(open.Until(at));
            _open = null;
        }
    }

    private sealed record Entry(PtzUndoKind Kind, double Pan, double Tilt, double? Zoom, bool Fov, TimeSpan Length);

    private sealed record Open(DateTimeOffset At, double Pan, double Tilt, double Zoom, TimeSpan Holds)
    {
        /// <summary>What it ran, ended at <paramref name="at"/> or by the camera's own timeout, whichever came first.</summary>
        public Entry Until(DateTimeOffset at)
        {
            TimeSpan ran = at - At;
            ran = ran < TimeSpan.Zero ? TimeSpan.Zero : ran > Holds ? Holds : ran;
            return new Entry(PtzUndoKind.Continuous, Pan, Tilt, Zoom, false, ran);
        }
    }
}
