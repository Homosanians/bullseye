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
    /// <summary>No new move for this long is a camera that no longer moves (the plan's D26 constant; no setting holds it).</summary>
    public static readonly TimeSpan SettleAfter = TimeSpan.FromSeconds(2);

    private DateTimeOffset? _lastMove;
    private bool? _atHome;
    private DateTimeOffset? _lastFact;

    /// <summary>Whether the camera says where it points; its owner updates it when a test finds out more.</summary>
    public bool ReportsPosition { get; set; } = reportsPosition;

    /// <summary>Whether any fact has been seen: before that the AI host keeps its own default, home.</summary>
    public bool Known => _atHome is not null;

    /// <summary>When the last move stops counting as moving; null before any move.</summary>
    public DateTimeOffset? SettlesAt => _lastMove + SettleAfter;

    /// <summary>The box sent the camera a move: it is away from that moment, and moving until <see cref="SettleAfter"/> passes without another.</summary>
    public void MoveSent(DateTimeOffset at)
    {
        _lastMove = at;
        _lastFact = at;
        _atHome = false;
    }

    /// <summary>A go-home the camera took, and its read-back (1b PTZ rules). <paramref name="positionMatches"/> is false only when the read saw the camera elsewhere.</summary>
    public void HomeReached(DateTimeOffset at, bool positionMatches)
    {
        _atHome = positionMatches || !ReportsPosition;
        _lastFact = at;
    }

    /// <summary>The poll's read of where the camera points, against its home. A read while a move still counts is not where it rests and changes nothing.</summary>
    public void PositionRead(DateTimeOffset at, bool matchesHome)
    {
        if (!ReportsPosition || Moving(at))
        {
            return;
        }

        _atHome = matchesHome;
        _lastFact = at;
    }

    /// <summary>When the last fact was seen; null before any.</summary>
    public DateTimeOffset? LastFact => _lastFact;

    public (bool AtHome, bool Moving) At(DateTimeOffset now) => (_atHome ?? true, Moving(now));

    private bool Moving(DateTimeOffset now) => _lastMove is { } last && now - last < SettleAfter;
}
