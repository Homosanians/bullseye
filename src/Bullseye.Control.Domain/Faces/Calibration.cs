using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Faces;

/// <summary>An admin's review of one face match: its score (the best crop's, as the match was named with) and whether it was the right person.</summary>
public sealed record ReviewedMatch(double Score, bool Right);

/// <summary>
/// The match threshold proposed from reviewed matches (1h D10, Q1): the lowest whole percent within
/// <see cref="SettingLimits.MinFaceMatchThreshold"/> to <see cref="SettingLimits.MaxFaceMatchThreshold"/> at which the reviewed matches
/// at or above it are wrong under <see cref="MaxWrongShare"/> of the time, with at least one right match kept: the most right matches
/// kept with the wrong ones under the bar, and never below the lowest reviewed score (only names are reviewed, so nothing below it
/// was seen). Nothing is proposed before <see cref="MinReviewed"/> reviewed matches with at least
/// <see cref="MinWrong"/> wrong ones, or when no threshold within the setting's range clears the bar. Each match counts by its own score;
/// none is averaged with another (owner rule). A whole percent, because the threshold is shown as one: a proposal of 0.6137 would read
/// 61 % and yet be another number. Pure.
/// </summary>
/// <remarks>
/// The three numbers are the plan's proposal criteria and the web contract's (<c>FACE_CALIBRATION_REVIEWED_MIN</c>,
/// <c>FACE_CALIBRATION_WRONG_MIN</c>), not thresholds a match is held to, so they are not settings.
/// </remarks>
public static class Calibration
{
    /// <summary>The fewest reviewed matches a proposal is made from.</summary>
    public const int MinReviewed = 30;

    /// <summary>The fewest wrong matches among them: without them nothing says where wrong matches stop.</summary>
    public const int MinWrong = 5;

    /// <summary>The share of wrong matches kept at the proposed threshold must stay under this: 1 in 100.</summary>
    public const double MaxWrongShare = 0.01;

    // A score is compared with a whole percent with this much slack, so 0.35 read back from "0.350" is at 0.35.
    private const double Slack = 1e-9;

    /// <summary>The proposed threshold, or null when there are too few reviewed matches or none clears the bar.</summary>
    public static double? Propose(IReadOnlyList<ReviewedMatch> reviewed)
    {
        ArgumentNullException.ThrowIfNull(reviewed);
        if (reviewed.Count < MinReviewed || reviewed.Count(match => !match.Right) < MinWrong)
        {
            return null;
        }

        // Never below the lowest reviewed score: nothing was reviewed under it, so nothing says how often a face there is wrong.
        int lowest = (int)Math.Floor((reviewed.Min(match => match.Score) * 100) + Slack);
        int from = Math.Max((int)Math.Ceiling((SettingLimits.MinFaceMatchThreshold * 100) - Slack), lowest);
        int to = (int)Math.Floor((SettingLimits.MaxFaceMatchThreshold * 100) + Slack);
        for (int percent = from; percent <= to; percent++)
        {
            double threshold = percent / 100.0;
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

            if (right == 0)
            {
                return null;
            }

            if (wrong < MaxWrongShare * (right + wrong))
            {
                return threshold;
            }
        }

        return null;
    }
}
