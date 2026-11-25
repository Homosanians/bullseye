using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Faces;

/// <summary>An admin's review of one face match or suggestion: its score (the best crop's) and whether it was the right person.</summary>
public sealed record ReviewedMatch(double Score, bool Right);

/// <summary>Which rule a proposal comes from.</summary>
public enum CalibrationRule
{
    /// <summary>Nothing is proposed.</summary>
    None,

    /// <summary>Below today's threshold: the 95% upper bound on the wrong share above it is under 1 in 100.</summary>
    Lower,

    /// <summary>Above today's threshold: the wrong share above it is under 1 in 100 as reviewed (a point estimate).</summary>
    Raise,
}

/// <summary>
/// A proposed match threshold, the rule it comes from, and when none lowers it, how many more confirmed (right) matches with no wrong one
/// at one percent below today would let a lowering through. Null for each when it does not apply.
/// </summary>
public sealed record CalibrationProposal(double? Threshold, CalibrationRule Rule, int? LowerNeeds)
{
    public static CalibrationProposal None { get; } = new(null, CalibrationRule.None, null);
}

/// <summary>
/// The match threshold proposed from reviewed matches and suggestions (1h D10, Q1; PR 461 review), asymmetric because lowering lets more
/// strangers be named and raising only loses names:
/// <list type="bullet">
/// <item><b>Lowering</b> needs the one-sided 95% Clopper-Pearson upper bound on the wrong share of the reviewed matches at or above the
/// cut to be under <see cref="MaxWrongShare"/>: with no wrong one that takes 299 kept. The lowest such whole percent below today's, never
/// below the lowest reviewed score (nothing was reviewed under it) or the setting's floor.</item>
/// <item><b>Raising</b> needs only the point estimate under <see cref="MaxWrongShare"/>, with at least one right match kept: the lowest such
/// whole percent at or above today's. When that is today's own, nothing is raised; when none qualifies, nothing is proposed.</item>
/// </list>
/// Either needs <see cref="MinReviewed"/> reviews with <see cref="MinWrong"/> wrong. Every accept recomputes from today's threshold, so
/// accepting again never walks the threshold down without the bound. Each review counts by its own score; none is averaged (owner rule).
/// A whole percent, as the threshold is shown as one. Pure.
/// </summary>
/// <remarks>
/// The numbers are the proposal's criteria (the plan's and the web contract's <c>FACE_CALIBRATION_REVIEWED_MIN</c>,
/// <c>FACE_CALIBRATION_WRONG_MIN</c>) and the bound's confidence, not thresholds a match is held to, so they are not settings.
/// </remarks>
public static class Calibration
{
    /// <summary>The fewest reviews a proposal is made from.</summary>
    public const int MinReviewed = 30;

    /// <summary>The fewest wrong ones among them: without them nothing says where wrong matches stop.</summary>
    public const int MinWrong = 5;

    /// <summary>The wrong share kept at the proposed threshold must stay under this: 1 in 100.</summary>
    public const double MaxWrongShare = 0.01;

    /// <summary>The one-sided confidence of the bound a lowering needs.</summary>
    public const double BoundConfidence = 0.95;

    // A score is compared with a whole percent with this much slack, so 0.35 read back from "0.350" is at 0.35.
    private const double Slack = 1e-9;

    // The most more matches a lowering may be said to need; beyond it the count is not said.
    private const int MostNeeded = 1_000_000;

    /// <summary>The proposal at today's threshold <paramref name="current"/>.</summary>
    public static CalibrationProposal Propose(IReadOnlyList<ReviewedMatch> reviewed, double current)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        if (reviewed.Count < MinReviewed || reviewed.Count(match => !match.Right) < MinWrong)
        {
            return CalibrationProposal.None;
        }

        int floor = Math.Max((int)Math.Ceiling((SettingLimits.MinFaceMatchThreshold * 100) - Slack),
            (int)Math.Floor((reviewed.Min(match => match.Score) * 100) + Slack));
        int top = (int)Math.Floor((SettingLimits.MaxFaceMatchThreshold * 100) + Slack);
        int today = Math.Min((int)Math.Ceiling((current * 100) - Slack), top);

        // Lowering: the lowest cut below today whose upper bound clears the bar.
        for (int percent = floor; percent < today; percent++)
        {
            (int right, int wrong) = Kept(reviewed, percent / 100.0);
            if (right > 0 && WrongUpperBound(wrong, right + wrong) < MaxWrongShare)
            {
                return new CalibrationProposal(percent / 100.0, CalibrationRule.Lower, null);
            }
        }

        var none = new CalibrationProposal(null, CalibrationRule.None, Needed(reviewed, today - 1, floor));

        // Raising: only when today's own threshold keeps too many wrong; then the lowest cut above it whose point estimate clears the bar.
        (int rightToday, int wrongToday) = Kept(reviewed, current);
        if (rightToday > 0 && wrongToday < MaxWrongShare * (rightToday + wrongToday))
        {
            return none;
        }

        for (int percent = Math.Max(today, floor); percent <= top; percent++)
        {
            (int right, int wrong) = Kept(reviewed, percent / 100.0);
            if (right == 0)
            {
                return none;
            }

            if (wrong < MaxWrongShare * (right + wrong))
            {
                return new CalibrationProposal(percent / 100.0, CalibrationRule.Raise, null);
            }
        }

        return none;
    }

    /// <summary>
    /// The one-sided <see cref="BoundConfidence"/> Clopper-Pearson upper bound on the wrong share when <paramref name="wrong"/> of
    /// <paramref name="kept"/> are wrong: the share at which seeing that few wrong would happen only 5% of the time. 1 when none is kept.
    /// </summary>
    public static double WrongUpperBound(int wrong, int kept)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(wrong);
        ArgumentOutOfRangeException.ThrowIfLessThan(kept, wrong);
        if (kept == 0 || wrong == kept)
        {
            return 1;
        }

        double alpha = 1 - BoundConfidence;
        if (wrong == 0)
        {
            return 1 - Math.Pow(alpha, 1.0 / kept);
        }

        // P(X <= wrong; kept, p) falls as p rises: bisect for where it is alpha.
        double low = 0, high = 1;
        for (int step = 0; step < 100; step++)
        {
            double middle = (low + high) / 2;
            if (AtMost(wrong, kept, middle) > alpha)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return high;
    }

    /// <summary>The binomial P(X &lt;= <paramref name="x"/>) of <paramref name="n"/> draws at <paramref name="p"/>, summed in logs.</summary>
    private static double AtMost(int x, int n, double p)
    {
        double logP = Math.Log(p), logQ = double.LogP1(-p);
        double logTerm = n * logQ;
        double sum = Math.Exp(logTerm);
        for (int k = 0; k < x; k++)
        {
            logTerm += Math.Log(n - k) - Math.Log(k + 1) + logP - logQ;
            sum += Math.Exp(logTerm);
        }

        return sum;
    }

    private static (int Right, int Wrong) Kept(IReadOnlyList<ReviewedMatch> reviewed, double threshold)
    {
        int right = 0, wrong = 0;
        foreach (ReviewedMatch match in reviewed)
        {
            if (match.Score + Slack >= threshold)
            {
                if (match.Right)
                {
                    right++;
                }
                else
                {
                    wrong++;
                }
            }
        }

        return (right, wrong);
    }

    /// <summary>
    /// How many more right matches, with no more wrong ones, at or above <paramref name="percent"/> would let the bound through there; null
    /// when that cut is below the floor or the count is past <see cref="MostNeeded"/>.
    /// </summary>
    private static int? Needed(IReadOnlyList<ReviewedMatch> reviewed, int percent, int floor)
    {
        if (percent < floor)
        {
            return null;
        }

        (int right, int wrong) = Kept(reviewed, percent / 100.0);
        int kept = right + wrong;
        if (WrongUpperBound(wrong, kept + MostNeeded) >= MaxWrongShare)
        {
            return null;
        }

        int low = 0, high = MostNeeded;
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            if (WrongUpperBound(wrong, kept + middle) < MaxWrongShare)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }
}
