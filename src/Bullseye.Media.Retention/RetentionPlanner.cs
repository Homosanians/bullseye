namespace Bullseye.Media.Retention;

/// <summary>Decides which segments to delete. It deletes nothing itself: an executor carries the plan out.</summary>
public static class RetentionPlanner
{
    public static RetentionPlan Plan(RetentionSnapshot snapshot, RetentionPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(policy);
        _ = now;
        return new RetentionPlan([], new RetentionSummary(0, false, []));
    }
}
