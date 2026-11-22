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
    /// speed × time into one, run at the fastest speed among them; where the camera's speeds were measured (<paramref name="speeds"/>), speed is what each
    /// velocity really makes on that axis, not the velocity itself. A summed step wider than the camera's relative range on an axis (<paramref name="spaces"/>)
    /// goes as several equal ones. Null when the ledger is broken; empty when the camera is home.
    /// </summary>
    public IReadOnlyList<PtzUndoMove>? Undo(DateTimeOffset at, PtzRelativeSpaces? spaces = null, PtzUndoSpeeds? speeds = null)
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

            moves.AddRange(last.Kind == PtzUndoKind.Relative ? RelativeBack(entries, first, i, spaces) : ContinuousBack(entries, first, i, speeds));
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

    private static List<PtzUndoMove> ContinuousBack(List<Entry> entries, int from, int to, PtzUndoSpeeds? speeds)
    {
        PtzAxisSpeeds? panSpeeds = speeds?.Pan, tiltSpeeds = speeds?.Tilt, zoomSpeeds = speeds?.Zoom;

        // How far each axis went, in its own units where the camera's speeds were measured (speed × time at the speed each velocity really makes),
        // and the fastest velocity each axis was sent at.
        double pan = 0, tilt = 0, zoom = 0, panFastest = 0, tiltFastest = 0, zoomFastest = 0;
        for (int k = from; k <= to; k++)
        {
            Entry entry = entries[k];
            double seconds = entry.Length.TotalSeconds;
            if (seconds <= 0)
            {
                continue;
            }

            double z = entry.Zoom ?? 0;
            pan += PtzAxisSpeeds.RateOf(panSpeeds, entry.Pan) * seconds;
            tilt += PtzAxisSpeeds.RateOf(tiltSpeeds, entry.Tilt) * seconds;
            zoom += PtzAxisSpeeds.RateOf(zoomSpeeds, z) * seconds;
            panFastest = Math.Max(panFastest, Math.Abs(entry.Pan));
            tiltFastest = Math.Max(tiltFastest, Math.Abs(entry.Tilt));
            zoomFastest = Math.Max(zoomFastest, Math.Abs(z));
        }

        // One length for all axes: the longest any axis needs at the fastest velocity it was sent at; each axis then takes the velocity whose speed covers it
        // in that length.
        double length = Math.Max(
            Math.Max(Needs(pan, panSpeeds, panFastest), Needs(tilt, tiltSpeeds, tiltFastest)),
            Needs(zoom, zoomSpeeds, zoomFastest));
        if (length <= 1e-9)
        {
            return [];
        }

        return
        [
            new PtzUndoMove(
                PtzUndoKind.Continuous,
                PtzAxisSpeeds.VelocityOf(panSpeeds, -pan / length),
                PtzAxisSpeeds.VelocityOf(tiltSpeeds, -tilt / length),
                PtzAxisSpeeds.VelocityOf(zoomSpeeds, -zoom / length),
                false,
                TimeSpan.FromSeconds(length)),
        ];
    }

    /// <summary>The seconds an axis needs to travel <paramref name="distance"/> at the speed <paramref name="fastest"/> makes on it.</summary>
    private static double Needs(double distance, PtzAxisSpeeds? speeds, double fastest)
    {
        double rate = Math.Abs(PtzAxisSpeeds.RateOf(speeds, fastest));
        return Math.Abs(distance) < 1e-9 || rate <= 0 ? 0 : Math.Abs(distance) / rate;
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

/// <summary>The camera's measured speeds per axis, for the way back of continuous moves; an axis with none counts its velocity as its speed.</summary>
public sealed record PtzUndoSpeeds(PtzAxisSpeeds? Pan, PtzAxisSpeeds? Tilt, PtzAxisSpeeds? Zoom);

/// <summary>
/// One axis's measured speeds (<see cref="Autotrack.PtzResponse"/>' rates: a velocity of 0..1 of the axis's range and the units a second it made, slowest
/// first), for velocities as the camera got them: scaled to its range, <paramref name="Max"/> for positive and <paramref name="Min"/> for negative.
/// Between the measured velocities the speed is read along a straight line, from standing still below the slowest, and in proportion past the fastest.
/// </summary>
public sealed record PtzAxisSpeeds(IReadOnlyList<Autotrack.AxisRate> Rates, double Min, double Max)
{
    /// <summary>The speed (signed) a velocity as sent makes; the velocity itself without speeds.</summary>
    public static double RateOf(PtzAxisSpeeds? speeds, double sent)
    {
        if (speeds is not { Rates.Count: > 0 } known || sent == 0)
        {
            return sent;
        }

        double reach = sent > 0 ? known.Max : -known.Min;
        if (reach <= 0)
        {
            return sent;
        }

        double velocity = Math.Abs(sent) / reach;
        return Math.Sign(sent) * Interpolate(known.Rates.Select(rate => (rate.Velocity, rate.UnitsPerSecond)).ToList(), velocity);
    }

    /// <summary>The velocity to send (signed, scaled to the range) for a speed; the speed itself without speeds.</summary>
    public static double VelocityOf(PtzAxisSpeeds? speeds, double rate)
    {
        if (speeds is not { Rates.Count: > 0 } known || rate == 0)
        {
            return rate;
        }

        double reach = rate > 0 ? known.Max : -known.Min;
        if (reach <= 0)
        {
            return rate;
        }

        double velocity = Interpolate(known.Rates.Select(item => (item.UnitsPerSecond, item.Velocity)).ToList(), Math.Abs(rate));
        return Math.Sign(rate) * Math.Min(1, velocity) * reach;
    }

    /// <summary>y at x on the line through (0, 0) and the points (x rising), in proportion past the last.</summary>
    private static double Interpolate(List<(double X, double Y)> points, double x)
    {
        (double X, double Y) before = (0, 0);
        foreach ((double X, double Y) point in points)
        {
            if (x <= point.X)
            {
                return point.X <= before.X ? point.Y : before.Y + ((point.Y - before.Y) * (x - before.X) / (point.X - before.X));
            }

            before = point;
        }

        return before.X <= 0 ? x : before.Y * x / before.X;
    }
}
