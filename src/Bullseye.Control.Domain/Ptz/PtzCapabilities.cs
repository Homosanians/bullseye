namespace Bullseye.Control.Domain.Ptz;

/// <summary>
/// What a camera's PTZ really does, found out by the self-test and kept per camera. Only what passed is offered;
/// <see cref="Reasons"/> says in plain words why the rest did not. A record with no <see cref="TestedAt"/> is a camera nobody has tested.
/// </summary>
public sealed record PtzCapabilities
{
    public bool CanMove { get; init; }

    /// <summary>
    /// The test could not tell whether the camera moved: it took the move, its reported position did not change or was not told, and its picture could not be
    /// had. Not counted as moving (2026-12-08); <see cref="Reasons"/>' <c>canMove</c> says it could not be confirmed and how to check it (never "did not move").
    /// </summary>
    public bool MoveUnchecked { get; init; }

    /// <summary>
    /// The test sent the camera a turn and saw nothing confirm that it turned: it refused the move, or its reported position and its picture both showed
    /// no change or could not be had. Such a camera is offered nothing that turns it (2026-12-08).
    /// </summary>
    public bool NotSeenToMove { get; init; }

    public bool CanReportPosition { get; init; }

    public bool CanAbsolute { get; init; }

    public bool CanSavePreset { get; init; }

    public bool CanRemovePreset { get; init; }

    public bool HomeWorks { get; init; }

    /// <summary>
    /// The camera turns on both axes at once when told to: false for one that moves on one axis at a time (one of the owner's cameras takes a continuous move
    /// with both pan and tilt and does not turn). True by default, for a camera nobody has tested and a record kept before this was: unknown is "try diagonal".
    /// </summary>
    public bool CanMoveDiagonally { get; init; } = true;

    /// <summary>When the self-test ran; null for a camera that has not had one.</summary>
    public DateTimeOffset? TestedAt { get; init; }

    /// <summary>For each capability that did not pass (<c>canMove</c>, <c>canSavePreset</c>, …), why, in this box's words.</summary>
    public IReadOnlyDictionary<string, string> Reasons { get; init; } = new Dictionary<string, string>();

    /// <summary>The token of a test preset the camera would not remove, which is still on it; null when none is.</summary>
    public string? LeftoverTestPreset { get; init; }

    /// <summary>
    /// What the camera's node lists: read by the test, or by the first opening of the PTZ view of an untested camera, and kept so that the
    /// view's controls show at once the next time. Null when it has not been read.
    /// </summary>
    public PtzNodeFacts? Node { get; init; }

    /// <summary>When <see cref="Node"/> was read from the camera; null for a record kept before this was (it counts as old, and is read again).</summary>
    public DateTimeOffset? NodeReadAt { get; init; }

    /// <summary>Where the camera was after the test sent it home and it was seen to move there; null where that was not seen.</summary>
    public PtzPoint? HomePosition { get; init; }

    /// <summary>
    /// How the camera answers its commands, as the response measurement found; null until it has run. Kept through a self-test, which measures none
    /// of it (<c>PtzStore.SaveCapabilities</c>).
    /// </summary>
    public Autotrack.PtzResponse? Response { get; init; }

    /// <summary>
    /// What click to move's moves were seen to do: steps ignored, pulses instead, or nothing turns it; null until a move was checked. Kept
    /// through a self-test, which writes its own check of it after (<c>PtzStore.SaveCapabilities</c>).
    /// </summary>
    public PtzStepsRecord? Steps { get; init; }

    public bool Tested => TestedAt is not null;

    /// <summary>
    /// Presets can be kept as coordinates in Bullseye: the camera reports where it points and goes to a position.
    /// Since 2026-10-31 camera slots are always used (owner): a new preset goes into a slot of the camera wherever
    /// <see cref="CanSavePreset"/> holds; a position is kept only for a camera that cannot save slots.
    /// </summary>
    public bool CanKeepPositions => CanReportPosition && CanAbsolute;

    /// <summary>Saving a preset is possible: as a position, or into a slot of the camera.</summary>
    public bool CanSave => CanKeepPositions || CanSavePreset;

    /// <summary>
    /// "Home" can be gone to: the camera's own, or a position Bullseye stores, which needs position reporting
    /// and absolute moves.
    /// </summary>
    public bool HomeAvailable => HomeWorks || CanKeepPositions;

    /// <summary>
    /// Bullseye has no way to bring the camera home: a tested camera that can't say where it points and whose own home did not pass the test. It gets no
    /// go home, set home, return home after idle time or home on switch-off, and no autotrack, which would leave it somewhere Bullseye can't see. It goes home
    /// by itself, as set up in its own app; its presets and manual moves stay, since undoing Bullseye's own moves was only approximate. A camera not seen to move is not one: it was never moved.
    /// </summary>
    public bool NoWayHome => Tested && !NotSeenToMove && !CanReportPosition && !HomeWorks;

    /// <summary>A camera nobody has tested: it can be moved and its presets gone to, and nothing is written to it.</summary>
    public static PtzCapabilities Untested { get; } = new() { CanMove = true };
}

/// <summary>What a camera's PTZ node lists, as far as Bullseye uses it. A claim, not a test result.</summary>
public sealed record PtzNodeFacts
{
    public bool ContinuousPanTilt { get; init; }

    public bool ContinuousZoom { get; init; }

    public bool RelativePanTilt { get; init; }

    public bool RelativeFov { get; init; }

    public bool RelativeZoom { get; init; }

    public bool Absolute { get; init; }

    public int MaxPresets { get; init; }

    /// <summary>The node says it has a home position. Never trusted: see <see cref="PtzCapabilities.HomeWorks"/>.</summary>
    public bool HomeClaimed { get; init; }

    /// <summary>The node says its home position is fixed: it can be gone to and not set.</summary>
    public bool HomeFixed { get; init; }

    /// <summary>The widths of the absolute pan and zoom spaces, for the tolerance of a position check.</summary>
    public double? AbsolutePanWidth { get; init; }

    public double? AbsoluteZoomWidth { get; init; }
}

/// <summary>
/// What the self-test saw, step by step. A member is null when the step was not tried or could not be judged, which is
/// never the same as passing it.
/// </summary>
public sealed record PtzSelfTestFacts
{
    /// <summary>The camera took a continuous move.</summary>
    public bool? ContinuousAccepted { get; init; }

    /// <summary>GetStatus answered with a position.</summary>
    public bool? StatusReadable { get; init; }

    /// <summary>The position read after the nudge differed from the one before. Null where there was no position to compare.</summary>
    public bool? PositionChangedAfterNudge { get; init; }

    /// <summary>
    /// The live picture turned with the nudge (<see cref="PictureShift"/>, since a camera can report a position that never changes). Null where
    /// the picture could not be had (its analysis is not running).
    /// </summary>
    public bool? PictureMovedAfterNudge { get; init; }

    /// <summary>
    /// A continuous move with pan and tilt both changed both. False when one of them, or neither, changed (or the camera refused the move); null where it was not
    /// tried (a camera not seen to move, or one that does not report where it points).
    /// </summary>
    public bool? MovedOnBothAxes { get; init; }

    public bool? AbsoluteAccepted { get; init; }

    /// <summary>After the absolute move the camera reported the position asked for.</summary>
    public bool? AbsoluteReached { get; init; }

    /// <summary>False when the camera already held as many presets as its node allows, so saving could not be tested without overwriting one.</summary>
    public bool? FreeSlotAvailable { get; init; }

    public bool? SetPresetAccepted { get; init; }

    /// <summary>The list read back after the save held a token that was not there before.</summary>
    public bool? SavedPresetListed { get; init; }

    /// <summary>The save answered a token that was already in the list: it overwrote someone's preset.</summary>
    public bool? SaveOverwroteExisting { get; init; }

    /// <summary>Going to the test preset brought the camera back to where it was saved. Null where position is not reported.</summary>
    public bool? GotoPresetReached { get; init; }

    public bool? RemoveAccepted { get; init; }

    public bool? RemovedPresetGone { get; init; }

    /// <summary>The token of the test preset, kept when it could not be removed.</summary>
    public string? TestPresetToken { get; init; }

    /// <summary>The node says it has a home position.</summary>
    public bool HomeClaimed { get; init; }

    public bool? HomeAccepted { get; init; }

    /// <summary>After going home the camera was somewhere else than where it had been moved to, and the same on a second go.</summary>
    public bool? HomeReached { get; init; }
}

/// <summary>The decision table of the self-test: what it saw, to what is offered.</summary>
public static class PtzSelfTestDecision
{
    public static PtzCapabilities Decide(PtzSelfTestFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);

        // A move counts only where something was seen to change: the reported position, or the picture where the position did not change (a camera whose
        // joystick works reported the same position after every move). A camera that answers a move and shows neither is not said to move (2026-12-08: a
        // fixed camera that announces PTZ took every move and was said to pass).
        bool? moved = facts.PositionChangedAfterNudge == true ? true : facts.PictureMovedAfterNudge;
        bool canMove = facts.ContinuousAccepted == true && moved == true;
        bool notChecked = facts.ContinuousAccepted == true && moved is null;

        // Sent a turn (taken or refused) and saw nothing confirm it: offered nothing that turns it. A camera never sent one (no continuous pan) is not judged.
        bool notSeenToMove = facts.ContinuousAccepted is not null && !canMove;
        if (notChecked)
        {
            // Said as not confirmed, never as "did not move": nothing could be seen either way.
            reasons["canMove"] = facts.PositionChangedAfterNudge == false
                ? "Bullseye could not confirm that it moved: its reported position did not change, and its picture was not available (turn on detection for the camera and test again)."
                : "Bullseye could not confirm that it moved: the camera does not report where it points, and its picture was not available (turn on detection for the camera and test again).";
        }
        else if (!canMove)
        {
            reasons["canMove"] = facts.ContinuousAccepted != true
                ? "The camera did not take a move."
                : facts.PositionChangedAfterNudge == false
                    ? "The camera took a move, but neither its reported position nor its picture changed."
                    : "The camera took a move, but its picture did not change.";
        }
        else if (facts.PositionChangedAfterNudge == false && moved == true)
        {
            reasons["canMove"] = "Seen in its picture; its reported position did not change.";
        }

        bool canReport = facts.StatusReadable == true && facts.PositionChangedAfterNudge == true;
        if (!canReport)
        {
            reasons["canReportPosition"] = facts.StatusReadable != true
                ? "The camera does not tell where it points."
                : facts.PositionChangedAfterNudge == false
                    ? facts.PictureMovedAfterNudge == true
                        ? "The camera reports a position that does not change when it moves: its picture moved and the position stayed."
                        : facts.PictureMovedAfterNudge == false
                            ? "The position could not be checked, because the camera did not move."
                            : "The camera's reported position did not change after a move, and its picture could not be checked, so whether it moved could not be told from the position."
                    : "The position could not be checked, because the camera could not be moved.";
        }

        // Only what was seen says no: a camera on which it was not tried is moved diagonally, as before.
        bool canDiagonal = facts.MovedOnBothAxes != false;
        if (!canDiagonal)
        {
            reasons["canMoveDiagonally"] = "The camera moves on one axis at a time, so Bullseye moves it left or right and then up or down.";
        }
        else if (!canMove && facts.MovedOnBothAxes is null)
        {
            // Tried only on a camera seen to move: never "passed" on one that was not.
            reasons["canMoveDiagonally"] = "Not checked, because the camera was not seen to move.";
        }

        bool canAbsolute = canReport && facts.AbsoluteAccepted == true && facts.AbsoluteReached == true;
        if (!canAbsolute)
        {
            reasons["canAbsolute"] = !canReport
                ? "Going to a position can only be checked on a camera that reports where it points."
                : facts.AbsoluteAccepted != true
                    ? "The camera does not go to a position."
                    : "The camera did not arrive at the position it was sent to.";
        }

        // Arrivals are judged by the position only where it was seen to change: a frozen one says nothing of where the camera went.
        bool? gotoReached = canReport ? facts.GotoPresetReached : null;
        bool? homeReached = canReport ? facts.HomeReached : null;
        bool saved = facts.SetPresetAccepted == true && facts.SavedPresetListed == true && facts.SaveOverwroteExisting != true && gotoReached != false;
        if (!saved)
        {
            reasons["canSavePreset"] = facts.FreeSlotAvailable == false
                ? "The camera's preset slots are all in use, so saving was not tried; nothing of yours was overwritten."
                : facts.SetPresetAccepted == null
                    ? "Saving a preset was not tried."
                    : facts.SetPresetAccepted == false
                        ? "This camera doesn't allow saving presets."
                        : facts.SaveOverwroteExisting == true
                            ? "The camera saved over a preset that was already there, so it is not trusted to save new ones."
                            : facts.SavedPresetListed != true
                                ? "The camera said it saved the preset, but the preset is not in its list."
                                : "The camera saved the preset but did not go back to it.";
        }

        bool testPresetThere = facts.SetPresetAccepted == true && facts.SavedPresetListed == true && facts.SaveOverwroteExisting != true;
        bool removed = testPresetThere && facts.RemoveAccepted == true && facts.RemovedPresetGone == true;
        if (!removed)
        {
            reasons["canRemovePreset"] = !testPresetThere
                ? "Removing a preset was not tried, because no test preset was saved."
                : facts.RemoveAccepted != true
                    ? "This camera doesn't allow removing presets."
                    : "The camera said it removed the preset, but the preset is still in its list.";
        }

        // The claim of the node does not decide whether home is tried, nor whether it works: only what was seen does.
        bool homeWorks = facts.HomeAccepted == true && homeReached == true;
        if (!homeWorks)
        {
            reasons["homeWorks"] = facts.HomeAccepted != true
                ? facts.HomeClaimed ? "The camera did not go home." : "The camera has no home position."
                : homeReached == null
                    ? "Going home can only be checked on a camera that reports where it points."
                    : "The camera says it went home but did not move.";
        }

        // A preset the camera would not take back is still on it, and so is one that could not be told apart from the user's own.
        // A test preset that is still on the camera: one the list showed and the camera would not remove, or one a cut-short test made and
        // could not take away (its token is kept until the removal is seen).
        string? leftover = removed || facts.SetPresetAccepted != true || facts.SaveOverwroteExisting == true ? null : facts.TestPresetToken;

        return new PtzCapabilities
        {
            CanMove = canMove,
            MoveUnchecked = notChecked,
            NotSeenToMove = notSeenToMove,
            CanReportPosition = canReport,
            CanAbsolute = canAbsolute,
            CanSavePreset = saved,
            CanRemovePreset = removed,
            HomeWorks = homeWorks,
            CanMoveDiagonally = canDiagonal,
            TestedAt = now,
            Reasons = reasons,
            LeftoverTestPreset = leftover,
        };
    }
}
