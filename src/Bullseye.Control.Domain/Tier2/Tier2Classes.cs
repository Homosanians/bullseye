namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// The classes of tier-2 work, in the order the scheduler takes them (1f D5): <see cref="Alert"/>, <see cref="Detection"/>,
/// <see cref="Catchup"/>, <see cref="Reindex"/>, then <see cref="Offset"/> (Task 8's measurement, "at the lowest priority"). Alert work
/// is never held by the hourly cap (Q3): it is counted against it and shown; every other class waits for the cap or the night.
/// </summary>
public static class Tier2Classes
{
    public const string Alert = "alert";
    public const string Detection = "detection";
    public const string Catchup = "catchup";
    public const string Reindex = "reindex";
    public const string Offset = "offset";

    /// <summary>Every class, first taken first.</summary>
    public static IReadOnlyList<string> InOrder { get; } = [Alert, Detection, Catchup, Reindex, Offset];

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
}
