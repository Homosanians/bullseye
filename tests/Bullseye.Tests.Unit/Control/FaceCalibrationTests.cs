using Bullseye.Control.Domain.Faces;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Tests.Unit.Control;

/// <summary>
/// 1h Task 9 (D10, Q1): the match threshold proposed from an admin's reviewed matches, and the confidence words of a name. Scores are
/// made up; no real face.
/// </summary>
public sealed class FaceCalibrationTests
{
    private const double Threshold = 0.28;
    private const double Margin = 0.05;

    /// <summary><paramref name="right"/> right matches and <paramref name="wrong"/> wrong ones, at the scores given in turn.</summary>
    private static List<ReviewedMatch> Reviewed(IEnumerable<double> right, IEnumerable<double> wrong) =>
        [.. right.Select(score => new ReviewedMatch(score, Right: true)), .. wrong.Select(score => new ReviewedMatch(score, Right: false))];

    private static IEnumerable<double> Spread(int count, double from, double to) =>
        Enumerable.Range(0, count).Select(n => from + ((to - from) * n / Math.Max(1, count - 1)));

    /// <summary>The proposal at today's threshold <paramref name="current"/>, 28% unless given.</summary>
    private static CalibrationProposal Propose(List<ReviewedMatch> reviewed, double current = Threshold) => Calibration.Propose(reviewed, current);

    [Fact]
    public void Fewer_than_30_reviewed_matches_proposes_nothing()
    {
        // 29 reviewed, 5 of them wrong: one short.
        Assert.Equal(CalibrationProposal.None, Propose(Reviewed(Spread(24, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33, 0.34])));
        // 30 reviewed but only 4 wrong: too few wrong ones to know where they stop.
        Assert.Equal(CalibrationProposal.None, Propose(Reviewed(Spread(26, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33])));
        // 30 reviewed, 5 wrong: enough.
        Assert.NotNull(Propose(Reviewed(Spread(25, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33, 0.34])).Threshold);
        Assert.Equal(30, Calibration.MinReviewed);
        Assert.Equal(5, Calibration.MinWrong);
    }

    [Theory]
    [InlineData(0, 34, 0.0843, 0.0005)]
    [InlineData(0, 299, 0.00997, 0.0001)]
    [InlineData(1, 100, 0.0466, 0.0005)]
    [InlineData(5, 30, 0.3190, 0.0005)]
    public void The_upper_bound_is_the_one_sided_95_percent_Clopper_Pearson_bound(int wrong, int kept, double expected, double tolerance)
    {
        Assert.InRange(Calibration.WrongUpperBound(wrong, kept), expected - tolerance, expected + tolerance);
    }

    [Fact]
    public void With_no_wrong_match_299_kept_clear_1_in_100_and_298_do_not()
    {
        Assert.True(Calibration.WrongUpperBound(0, 299) < Calibration.MaxWrongShare);
        Assert.False(Calibration.WrongUpperBound(0, 298) < Calibration.MaxWrongShare);
        Assert.Equal(1.0, Calibration.WrongUpperBound(3, 3), 6);
    }

    [Fact]
    public void Wrong_matches_near_the_cut_force_a_raise_to_the_lowest_percent_under_1_in_100()
    {
        List<ReviewedMatch> reviewed = Reviewed(Spread(40, 0.36, 0.9), [0.29, 0.3, 0.33, 0.41, 0.452]);

        CalibrationProposal proposal = Propose(reviewed);

        // Above the wrong match at 0.452, so 46%: a raise needs only the point estimate under 1 in 100.
        Assert.Equal(CalibrationRule.Raise, proposal.Rule);
        Assert.Equal(0.46, proposal.Threshold!.Value, 6);
        ReviewedMatch[] lower = [.. reviewed.Where(match => match.Score >= 0.45)];
        Assert.False(lower.Count(match => !match.Right) < lower.Length / 100.0);

        // A tie is not a way under the bar: a cut at 0.5 keeps the wrong match at 0.5 too.
        Assert.Equal(0.51, Propose(Reviewed(Spread(30, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33, 0.5])).Threshold!.Value, 6);
        // A whole percent: the rights start at 0.6137, the proposal is 61%.
        Assert.Equal(0.61, Propose(Reviewed(Spread(30, 0.6137, 0.9), [0.3, 0.31, 0.32, 0.6, 0.605])).Threshold!.Value, 6);
        Assert.Equal(SettingLimits.MaxFaceMatchThreshold, Propose(Reviewed(Spread(30, 0.99, 0.999), [0.3, 0.31, 0.32, 0.33, 0.985])).Threshold!.Value, 6);
    }

    [Fact]
    public void No_cut_under_the_bar_proposes_nothing()
    {
        // Every right match below every wrong one, or a wrong one at the top of the setting's range.
        Assert.Null(Propose(Reviewed(Spread(30, 0.3, 0.5), [0.6, 0.7, 0.8, 0.9, 0.95])).Threshold);
        Assert.Null(Propose(Reviewed(Spread(30, 0.3, 0.995), [0.3, 0.31, 0.32, 0.33, 0.995])).Threshold);
        // Today's threshold already keeps the wrong share under 1 in 100 by point estimate, and too few are kept to lower it.
        Assert.Null(Propose(Reviewed(Spread(600, 0.305, 0.9), [0.3, 0.31, 0.32, 0.33, 0.34])).Threshold);
    }

    [Fact]
    public void No_wrong_match_out_of_34_never_lowers_and_says_how_many_more_are_needed()
    {
        // Today 40%: 34 right matches from 0.30 to 0.39 under it, none wrong, and 5 wrong far below.
        List<ReviewedMatch> reviewed = Reviewed(Spread(34, 0.30, 0.39), [0.2, 0.201, 0.202, 0.203, 0.204]);

        CalibrationProposal proposal = Propose(reviewed, current: 0.40);

        // 0 of 34 is under 1 in 100 by point estimate, but its 95% upper bound is 8.4%: no lowering.
        Assert.NotEqual(CalibrationRule.Lower, proposal.Rule);
        Assert.Null(proposal.Threshold);
        // At 39%, one below today, the kept are the right matches from 0.39 up: 299 with none wrong would do.
        int keptAt39 = reviewed.Count(match => match.Score + 1e-9 >= 0.39);
        Assert.Equal(299 - keptAt39, proposal.LowerNeeds);
    }

    [Fact]
    public void Enough_kept_with_no_wrong_match_permits_a_lowering()
    {
        List<ReviewedMatch> reviewed = Reviewed(Spread(300, 0.30, 0.9), [0.2, 0.21, 0.22, 0.23, 0.24]);

        CalibrationProposal proposal = Propose(reviewed, current: 0.40);

        // From 25% up: 300 kept, none wrong, upper bound 0.99%: the lowest such whole percent.
        Assert.Equal(CalibrationRule.Lower, proposal.Rule);
        Assert.Equal(0.25, proposal.Threshold!.Value, 6);
        Assert.Null(proposal.LowerNeeds);
    }

    [Fact]
    public void Repeated_accepts_cannot_walk_the_threshold_down_without_the_bound()
    {
        // 34 right and 5 wrong, the wrong ones at the bottom: the point estimate alone took 50% down to 21%.
        List<ReviewedMatch> reviewed = Reviewed(Spread(34, 0.21, 0.9), [0.2, 0.201, 0.202, 0.203, 0.204]);
        double current = 0.5;
        for (int accept = 0; accept < 10; accept++)
        {
            if (Propose(reviewed, current).Threshold is { } next)
            {
                current = next;
            }
        }

        Assert.True(current >= 0.5);
    }

    [Fact]
    public void Before_calibration_no_match_is_called_high()
    {
        Assert.Equal(ConfidenceWords.Likely, ConfidenceWords.Of(1.0, Threshold, calibrated: false, Margin));
        Assert.Equal(ConfidenceWords.Likely, ConfidenceWords.Of(Threshold, Threshold, calibrated: false, Margin));
        Assert.Null(ConfidenceWords.Of(Threshold - 0.001, Threshold, calibrated: false, Margin));
    }

    [Fact]
    public void Once_calibrated_a_match_at_the_threshold_and_the_margin_is_high()
    {
        Assert.Equal(ConfidenceWords.High, ConfidenceWords.Of(0.33, Threshold, calibrated: true, Margin));
        Assert.Equal(ConfidenceWords.Likely, ConfidenceWords.Of(0.329, Threshold, calibrated: true, Margin));
        Assert.Equal(ConfidenceWords.Likely, ConfidenceWords.Of(Threshold, Threshold, calibrated: true, Margin));
        Assert.Null(ConfidenceWords.Of(0.2, Threshold, calibrated: true, Margin));
    }

    [Theory]
    [InlineData(0.8213, "82%")]
    [InlineData(0.996, "99%")]
    [InlineData(1.0, "100%")]
    [InlineData(0.28, "28%")]
    [InlineData(0.29, "29%")]
    [InlineData(0.0, "0%")]
    public void A_score_is_shown_as_a_whole_percent_with_no_space_never_rounded_up(double score, string shown)
    {
        // The one formatter of every score in push text and audit rows, plates' and faces': the web's
        // formatPercent (Intl.NumberFormat percent, en) says the same.
        Assert.Equal(shown, Bullseye.Control.Domain.Localization.WholePercent.Of(score));
    }
}
