namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// The classes of tier-2 work, in the order the scheduler picks them (1f D5): <see cref="Alert"/> and <see cref="Detection"/> (live work),
/// <see cref="Offset"/> (Task 8's measurement: small, once a day per camera), <see cref="Catchup"/> (recent work the user notices: what the sweep finds
/// undescribed), <see cref="Recheck"/> (a second look at frames the detector had no time for), then <see cref="Reindex"/> (Task 15, an admin's run), so a
/// long re-index never holds the catch-up or the second look back, and last <see cref="Measure"/> (an admin's measurement of what a module
/// could read: its answers are only counted, never stored). The order only picks the next job: nothing is held for a quota (the hourly cap
/// and the overnight budget were removed) and no class stops a lower one, which runs beside it at the live-load pace of the AI host.
/// </summary>
public static class Tier2Classes
{
    public const string Alert = "alert";
    public const string Detection = "detection";
    public const string Catchup = "catchup";
    public const string Reindex = "reindex";
    public const string Offset = "offset";
    public const string Recheck = "recheck";
    public const string Measure = "measure";

    /// <summary>What <see cref="Recheck"/>'s time is kept under in the usage hours, apart from the core's other work: so the backlog and the D6b turn order never count it as a module's.</summary>
    public const string RecheckUsage = "_recheck";

    /// <summary>Every class, first taken first.</summary>
    public static IReadOnlyList<string> InOrder { get; } = [Alert, Detection, Offset, Catchup, Recheck, Reindex, Measure];

    /// <summary>The place of a class in <see cref="InOrder"/>; an unknown one goes last.</summary>
    public static int Rank(string klass)
    {
        for (int i = 0; i < InOrder.Count; i++)
        {
            if (string.Equals(InOrder[i], klass, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return InOrder.Count;
    }

    /// <summary>
    /// True for the classes that read old footage again: <see cref="Reindex"/> and <see cref="Catchup"/>. Their answers replace what the
    /// object or the moment held, never tell anyone (no notice, no rule, no autotrack), and their scene moments are not the camera's live ones.
    /// </summary>
    public static bool IsBackfill(string klass) =>
        string.Equals(klass, Reindex, StringComparison.Ordinal) || string.Equals(klass, Catchup, StringComparison.Ordinal);
}
