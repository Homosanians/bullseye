namespace Bullseye.Tools.CameraSim.Onvif;

/// <summary>
/// How a simulated camera's PTZ behaves. A camera with none (<see cref="SimulatedCamera.Ptz"/> null) has no PTZ service at all.
/// The defaults are a well-behaved camera; each flag is one way real cameras differ (see the PTZ lessons in the carry-forward notes).
/// </summary>
public sealed record SimulatedPtz
{
    /// <summary>False: GetStatus says whether the camera moves, and nothing about where it points; presets list no position.</summary>
    public bool ReportsPosition { get; init; } = true;

    /// <summary>False: the position GetStatus and the presets report has pan and tilt and no zoom (a camera that does not say how far it is zoomed).</summary>
    public bool ReportsZoom { get; init; } = true;

    /// <summary>False: the node lists no absolute space and AbsoluteMove is refused.</summary>
    public bool SupportsAbsolute { get; init; } = true;

    /// <summary>True: a ContinuousMove whose Timeout is not a whole number of seconds is refused, as a Dahua PTZ camera we tested seems to do.</summary>
    public bool WholeSecondTimeoutsOnly { get; init; }

    /// <summary>True: a ContinuousMove with both pan and tilt non-zero is answered as taken and does nothing; one on a single axis works (a Dahua PTZ camera we tested).</summary>
    public bool NoDiagonalMoves { get; init; }

    /// <summary>True: a camera with fixed slots. A name given to SetPreset is dropped and the slot is listed as <c>Preset00N</c>.</summary>
    public bool DropsPresetNames { get; init; }

    /// <summary>True: the node says it has a home position, GotoHomePosition and SetHomePosition answer success, and the camera does not move.</summary>
    public bool HomeDoesNothing { get; init; }

    /// <summary>False: the node says it has no home position, and refuses both calls.</summary>
    public bool HomeClaimed { get; init; } = true;

    /// <summary>True: the node says its home position is fixed (<c>FixedHomePosition</c>); GotoHomePosition works and SetHomePosition is refused.</summary>
    public bool FixedHome { get; init; }

    /// <summary>True: SetPreset and RemovePreset are refused with a fault.</summary>
    public bool RefusesPresetWrites { get; init; }

    /// <summary>
    /// True: SetPreset with a token the camera does not list is refused with a TooManyPresets fault, as ONVIF reads a token as "overwrite this one". By
    /// default a new token is taken as a new slot while there is room, as many cameras with numbered slots do.
    /// </summary>
    public bool RefusesNewSlotTokens { get; init; }

    /// <summary>True: RemovePreset answers success and keeps the preset.</summary>
    public bool IgnoresPresetRemoval { get; init; }

    /// <summary>True: the node offers a field-of-view translation space for relative moves, as well as the generic one.</summary>
    public bool FovTranslation { get; init; } = true;

    /// <summary>True: the node does not say how many presets it holds (it lists 0), so a full table shows only when SetPreset is refused.</summary>
    public bool HidesPresetLimit { get; init; }

    /// <summary>True: the node lists no continuous space and ContinuousMove is refused; only RelativeMove, AbsoluteMove and the presets move it (a camera that takes steps).</summary>
    public bool RelativeOnly { get; init; }

    /// <summary>True: the node lists no relative space and RelativeMove is refused; ContinuousMove moves it.</summary>
    public bool NoRelativeMove { get; init; }

    /// <summary>True: the node lists a relative space and RelativeMove is answered as taken, and the head does not move (a camera seen on a box, 2026-11-15).</summary>
    public bool IgnoresRelativeMove { get; init; }

    /// <summary>True: a RelativeMove in the field-of-view space is answered as taken and does nothing; one in the generic space moves the head.</summary>
    public bool IgnoresFovRelativeMove { get; init; }

    /// <summary>True: ContinuousMove is answered as taken, and the head does not move.</summary>
    public bool IgnoresContinuousMove { get; init; }

    /// <summary>True: GetStatus reports the same position whatever the head does, and IDLE (a camera seen on a box, 2026-11-15, whose joystick works).</summary>
    public bool FrozenPosition { get; init; }

    /// <summary>True: pan and tilt are crossed in ContinuousMove and RelativeMove (what it is told for up it does as left or right), as a cheap camera's can be.</summary>
    public bool SwapsAxes { get; init; }

    /// <summary>True: a pan to the right moves it left, in ContinuousMove and RelativeMove (after any swap).</summary>
    public bool InvertsPan { get; init; }

    /// <summary>True: a tilt up moves it down, in ContinuousMove and RelativeMove (after any swap).</summary>
    public bool InvertsTilt { get; init; }

    /// <summary>
    /// True: the camera's default space (the one a request that names no space is read in) has pan and tilt the other way round, as a camera can whose
    /// configuration defaults to a vendor's space. A PanTilt element that names its space is read as told.
    /// </summary>
    public bool DefaultSpaceSwapsAxes { get; init; }

    /// <summary>How long the camera takes to answer a ContinuousMove, RelativeMove or AbsoluteMove: it moves at once and answers late, as a busy camera does. Zero answers at once.</summary>
    public TimeSpan MoveReplyDelay { get; init; }

    /// <summary>
    /// True: a move with a <see cref="MoveReplyDelay"/> lands only after it, and is then answered: a caller that gave up first still has it land late, after
    /// anything it sent meanwhile (the fence camera, 2026-11-16).
    /// </summary>
    public bool MovesLandLate { get; init; }

    /// <summary>
    /// True: a RelativeMove is taken (or ignored, with <see cref="IgnoresRelativeMove"/>) and never answered, until its caller gives up: the owner's fence
    /// camera on its generic space (2026-11-16).
    /// </summary>
    public bool NeverAnswersRelativeMove { get; init; }

    /// <summary>
    /// True, with <see cref="NeverAnswersRelativeMove"/>: while a RelativeMove is held, every other ONVIF call waits behind it until its connection closes, as
    /// the fence camera's service did (2026-11-18: not even a Stop was answered).
    /// </summary>
    public bool BlocksWhileMoveHeld { get; init; }

    /// <summary>How long a held RelativeMove's connection takes to close once its caller gave up: a camera with <see cref="BlocksWhileMoveHeld"/> serves nothing else until then.</summary>
    public TimeSpan HeldMoveCloses { get; init; }

    /// <summary>True: a ContinuousMove goes on until a stop, whatever its Timeout says, so that a stop that came too early shows.</summary>
    public bool IgnoresMoveTimeout { get; init; }

    /// <summary>The range of the field-of-view translation space, ±this (ONVIF leaves it to the camera; most list 100, some 1).</summary>
    public double FovRange { get; init; } = 100;

    /// <summary>How many presets the camera holds at most.</summary>
    public int PresetSlots { get; init; } = 8;

    /// <summary>How long an absolute, relative or preset move takes.</summary>
    public TimeSpan MoveTime { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// How long the head stays still after an absolute, relative or preset move is taken, reporting IDLE where it was, before it sets off: many
    /// cameras answer the command and report IDLE for a moment before the motor starts. Zero sets off at once.
    /// </summary>
    public TimeSpan StartDelay { get; init; }

    /// <summary>Where the head points when the camera starts or is reset; null for the usual 0.3, 0.1.</summary>
    public SimulatedPosition? StartPosition { get; init; }
}

/// <summary>Where a simulated camera points. Pan and tilt are -1..1, zoom is 0..1.</summary>
public readonly record struct SimulatedPosition(double Pan, double Tilt, double Zoom)
{
    public SimulatedPosition Clamped() => new(Math.Clamp(Pan, -1, 1), Math.Clamp(Tilt, -1, 1), Math.Clamp(Zoom, 0, 1));
}

/// <summary>The simulated camera's moving head, its presets and its home. One per responder, so cameras that share a record do not share a head.</summary>
internal sealed class SimulatedPtzState(SimulatedPtz behaviour, TimeProvider time)
{
    /// <summary>Units a full velocity moves the head per second.</summary>
    private const double Speed = 0.5;

    private readonly Lock _gate = new();
    private SimulatedPosition _origin;
    private SimulatedPosition? _target;
    private SimulatedPosition _velocity;
    private DateTimeOffset _started;
    private TimeSpan _duration;
    private SimulatedPosition _home;
    private int _nextToken = 1;
    private readonly SortedDictionary<string, (string Name, SimulatedPosition Position)> _presets = new(StringComparer.Ordinal);

    public SimulatedPtz Behaviour { get; } = behaviour;

    public SimulatedPtzState Seed()
    {
        Reset();
        return this;
    }

    public void Reset()
    {
        lock (_gate)
        {
            _origin = Behaviour.StartPosition ?? new SimulatedPosition(0.3, 0.1, 0);
            _target = null;
            _velocity = default;
            _home = new SimulatedPosition(0, 0, 0);
            _presets.Clear();
            _nextToken = 1;
            AddPreset("Door", new SimulatedPosition(0.6, -0.2, 0.2));
            AddPreset("Gate", new SimulatedPosition(-0.5, 0.2, 0));
        }
    }

    public SimulatedPosition Position
    {
        get
        {
            lock (_gate)
            {
                return PositionAt(time.GetUtcNow());
            }
        }
    }

    public bool Moving
    {
        get
        {
            lock (_gate)
            {
                TimeSpan elapsed = time.GetUtcNow() - _started;
                return elapsed >= TimeSpan.Zero && elapsed < _duration && (_target is not null || _velocity != default);
            }
        }
    }

    public void MoveContinuous(SimulatedPosition velocity, TimeSpan timeout)
    {
        lock (_gate)
        {
            Begin(null, Orient(velocity), timeout);
        }
    }

    /// <summary>What this camera does for a pan and tilt it is told: crossed and turned the way its flags say. Zoom is as told.</summary>
    private SimulatedPosition Orient(SimulatedPosition asked)
    {
        double pan = Behaviour.SwapsAxes ? asked.Tilt : asked.Pan;
        double tilt = Behaviour.SwapsAxes ? asked.Pan : asked.Tilt;
        return asked with { Pan = Behaviour.InvertsPan ? -pan : pan, Tilt = Behaviour.InvertsTilt ? -tilt : tilt };
    }

    public void MoveTo(SimulatedPosition target)
    {
        lock (_gate)
        {
            Begin(target.Clamped(), default, Behaviour.MoveTime, Behaviour.StartDelay);
        }
    }

    public void MoveBy(SimulatedPosition delta)
    {
        lock (_gate)
        {
            delta = Orient(delta);
            SimulatedPosition now = PositionAt(time.GetUtcNow());
            Begin((now with { Pan = now.Pan + delta.Pan, Tilt = now.Tilt + delta.Tilt, Zoom = now.Zoom + delta.Zoom }).Clamped(), default, Behaviour.MoveTime, Behaviour.StartDelay);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            Begin(null, default, TimeSpan.Zero);
        }
    }

    public void GoHome()
    {
        if (!Behaviour.HomeDoesNothing)
        {
            MoveTo(_home);
        }
    }

    public void SetHome()
    {
        lock (_gate)
        {
            if (!Behaviour.HomeDoesNothing)
            {
                _home = PositionAt(time.GetUtcNow());
            }
        }
    }

    public IReadOnlyList<(string Token, string Name, SimulatedPosition Position)> Presets()
    {
        lock (_gate)
        {
            return [.. _presets.Select(pair => (pair.Key, pair.Value.Name, pair.Value.Position))];
        }
    }

    public bool TryGetPreset(string token, out SimulatedPosition position)
    {
        lock (_gate)
        {
            bool found = _presets.TryGetValue(token, out (string Name, SimulatedPosition Position) preset);
            position = preset.Position;
            return found;
        }
    }

    /// <summary>
    /// Saves the present position: over the slot of a token it lists, in a new slot of a token it does not (unless it
    /// <see cref="SimulatedPtz.RefusesNewSlotTokens"/>), or in a slot it picks. Null when there is no free slot or the token is refused.
    /// </summary>
    public string? SetPreset(string? name, string? token)
    {
        lock (_gate)
        {
            SimulatedPosition here = PositionAt(time.GetUtcNow());
            if (token is not null && _presets.ContainsKey(token))
            {
                _presets[token] = (Behaviour.DropsPresetNames ? _presets[token].Name : name ?? _presets[token].Name, here);
                return token;
            }

            if (_presets.Count >= Behaviour.PresetSlots || (token is not null && Behaviour.RefusesNewSlotTokens))
            {
                return null;
            }

            return AddPreset(name ?? "Preset", here, token);
        }
    }

    public bool RemovePreset(string token)
    {
        lock (_gate)
        {
            return Behaviour.IgnoresPresetRemoval ? _presets.ContainsKey(token) : _presets.Remove(token);
        }
    }

    /// <summary>Adds a slot under <paramref name="token"/>, or under the next number no slot has.</summary>
    private string AddPreset(string name, SimulatedPosition position, string? token = null)
    {
        while (token is null)
        {
            string next = _nextToken.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _nextToken++;
            token = _presets.ContainsKey(next) ? null : next;
        }

        string shown = Behaviour.DropsPresetNames ? $"Preset{token.PadLeft(3, '0')}" : name;
        _presets[token] = (shown, position);
        return token;
    }

    /// <summary>Starts a motion from where the head is now; <paramref name="startDelay"/> keeps it still (and IDLE) that long first.</summary>
    private void Begin(SimulatedPosition? target, SimulatedPosition velocity, TimeSpan duration, TimeSpan startDelay = default)
    {
        DateTimeOffset now = time.GetUtcNow();
        _origin = PositionAt(now);
        _target = target;
        _velocity = velocity;
        _started = now + startDelay;
        _duration = duration;
    }

    private SimulatedPosition PositionAt(DateTimeOffset now)
    {
        TimeSpan elapsed = now - _started;
        if (_target is { } target)
        {
            double t = _duration <= TimeSpan.Zero ? 1 : Math.Clamp(elapsed / _duration, 0, 1);
            return new SimulatedPosition(
                _origin.Pan + ((target.Pan - _origin.Pan) * t),
                _origin.Tilt + ((target.Tilt - _origin.Tilt) * t),
                _origin.Zoom + ((target.Zoom - _origin.Zoom) * t));
        }

        if (_velocity != default)
        {
            double seconds = Math.Clamp(elapsed.TotalSeconds, 0, _duration.TotalSeconds);
            return new SimulatedPosition(
                _origin.Pan + (_velocity.Pan * Speed * seconds),
                _origin.Tilt + (_velocity.Tilt * Speed * seconds),
                _origin.Zoom + (_velocity.Zoom * Speed * seconds)).Clamped();
        }

        return _origin;
    }
}
