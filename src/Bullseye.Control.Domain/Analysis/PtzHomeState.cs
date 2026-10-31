namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// Whether a PTZ camera is at its home preset and whether it moves (1d D26, Q20), from what the box sent it and what it read back. The AI host keeps
/// detecting either way and pauses only the zones while the camera is away. Every answer rests on a fact: nothing is known until a move, a go-home or a read.
/// Not thread-safe: its owner holds a lock.
/// </summary>
/// <param name="reportsPosition">
/// Whether the camera says where it points. One that does not counts as home after a go-home it took and away after any move, since nothing can be read back.
/// </param>
public sealed class PtzHomeState(bool reportsPosition)
{
    /// <summary>How long a camera counts as moving after a move that ends by itself, or after a held move ended (the plan's D26 constant; no setting holds it).</summary>
    public static readonly TimeSpan SettleAfter = TimeSpan.FromSeconds(2);

    private DateTimeOffset? _lastMove;
    private DateTimeOffset? _heldUntil;
    private bool? _atHome;

    /// <summary>Whether the camera says where it points; its owner updates it when a test finds out more.</summary>
    public bool ReportsPosition { get; set; } = reportsPosition;

    /// <summary>Whether any fact has been seen: before that the AI host keeps its own default, home.</summary>
    public bool Known => _atHome is not null;

    /// <summary>When the camera stops counting as moving, as things stand; null before any move.</summary>
    public DateTimeOffset? SettlesAt => _lastMove is { } last ? (_heldUntil is { } held && held > last ? held : last) + SettleAfter : null;

    /// <summary>The box sent the camera a move that ends by itself (relative, absolute, a preset, home): away from that moment, moving for <see cref="SettleAfter"/>.</summary>
    public void MoveSent(DateTimeOffset at)
    {
        _lastMove = at;
        _heldUntil = null;
        _atHome = false;
    }

    /// <summary>
    /// The box sent a continuous move, which the camera keeps for <paramref name="holds"/> (its own timeout) unless it is stopped or sent again. Moving until
    /// then, and for <see cref="SettleAfter"/> after: a joystick held down is one move however the refreshes fall.
    /// </summary>
    public void MoveHeld(DateTimeOffset at, TimeSpan holds)
    {
        _lastMove = at;
        _heldUntil = at + holds;
        _atHome = false;
    }

    /// <summary>The box sent a stop: a move still under way ends here, and the settle starts from it.</summary>
    public void MoveEnded(DateTimeOffset at)
    {
        if (Moving(at))
        {
            _lastMove = at;
        }

        _heldUntil = null;
    }

    /// <summary>A go-home the camera took, and its read-back (1b PTZ rules). <paramref name="positionMatches"/> is false only when the read saw the camera elsewhere.</summary>
    public void HomeReached(DateTimeOffset at, bool positionMatches) => _atHome = positionMatches || !ReportsPosition;

    /// <summary>The poll's read of where the camera points, against its home. A read while a move still counts is not where it rests and changes nothing.</summary>
    public void PositionRead(DateTimeOffset at, bool matchesHome)
    {
        if (!ReportsPosition || Moving(at))
        {
            return;
        }

        _atHome = matchesHome;
    }

    public (bool AtHome, bool Moving) At(DateTimeOffset now) => (_atHome ?? true, Moving(now));

    private bool Moving(DateTimeOffset now) => SettlesAt is { } settles && now < settles;
}
