namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// The classes of tier-2 work, in the order the scheduler takes them (1f D5): <see cref="Alert"/>, <see cref="Detection"/>,
/// <see cref="Offset"/> (Task 8's measurement: small, once a day per camera), <see cref="Reindex"/> (Task 15, an admin's run), then
/// <see cref="Catchup"/> after every other class (what the sweep finds undescribed is done whenever nothing else
/// wants the compute), then <see cref="Measure"/> (an admin's measurement of what a module could read: its answers are only counted, never
/// stored), and last of all <see cref="Recheck"/> (a second look at frames the detector had no time for, only when nothing else
/// waits or runs), so neither a long re-index nor the catch-up starves the rest. Alert work is never held by the hourly cap (Q3): it
/// is counted against it and shown; every other class waits for the cap or the night.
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

    /// <summary>What <see cref="Recheck"/>'s time is kept under in the usage hours, apart from the core's other work: it is paid for apart (<see cref="Tier2Budget"/>).</summary>
    public const string RecheckUsage = "_recheck";

    /// <summary>Every class, first taken first.</summary>
    public static IReadOnlyList<string> InOrder { get; } = [Alert, Detection, Offset, Reindex, Catchup, Measure, Recheck];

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

    /// <summary>True for the classes the hourly cap holds: all but <see cref="Alert"/>.</summary>
    public static bool IsHeldByCap(string klass) => !string.Equals(klass, Alert, StringComparison.Ordinal);

    /// <summary>
    /// True for the classes that read old footage again: <see cref="Reindex"/> and <see cref="Catchup"/>. Their answers replace what the
    /// object or the moment held, never tell anyone (no notice, no rule, no autotrack), and their scene moments are not the camera's live ones.
    /// </summary>
    public static bool IsBackfill(string klass) =>
        string.Equals(klass, Reindex, StringComparison.Ordinal) || string.Equals(klass, Catchup, StringComparison.Ordinal);
}
