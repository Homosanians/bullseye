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

    [Fact]
    public void Fewer_than_30_reviewed_matches_proposes_nothing()
    {
        // 29 reviewed, 5 of them wrong: one short.
        Assert.Null(Calibration.Propose(Reviewed(Spread(24, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33, 0.34])));
        // 30 reviewed but only 4 wrong: too few wrong ones to know where they stop.
        Assert.Null(Calibration.Propose(Reviewed(Spread(26, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33])));
        // 30 reviewed, 5 wrong: enough.
        Assert.NotNull(Calibration.Propose(Reviewed(Spread(25, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33, 0.34])));
        Assert.Equal(30, Calibration.MinReviewed);
        Assert.Equal(5, Calibration.MinWrong);
    }

    [Fact]
    public void The_proposal_keeps_wrong_matches_under_one_in_a_hundred()
    {
        List<ReviewedMatch> reviewed = Reviewed(Spread(40, 0.36, 0.9), [0.29, 0.3, 0.33, 0.41, 0.452]);

        double proposed = Calibration.Propose(reviewed)!.Value;

        // The lowest whole percent that keeps the wrong share under 1 in 100: above the wrong match at 0.452, so 46 %.
        Assert.Equal(0.46, proposed, 6);
        ReviewedMatch[] kept = [.. reviewed.Where(match => match.Score >= proposed)];
        Assert.True(kept.Count(match => !match.Right) < kept.Length / 100.0);
        // The most right matches kept: one percent lower lets the wrong match at 0.452 back in.
        ReviewedMatch[] lower = [.. reviewed.Where(match => match.Score >= proposed - 0.01)];
        Assert.False(lower.Count(match => !match.Right) < lower.Length / 100.0);
    }

    [Fact]
    public void A_wrong_match_at_the_same_score_as_a_right_one_is_kept_with_it()
    {
        // A tie is not a way under the bar: a threshold at 0.5 keeps the wrong match at 0.5 too.
        double proposed = Calibration.Propose(Reviewed(Spread(30, 0.5, 0.9), [0.3, 0.31, 0.32, 0.33, 0.5]))!.Value;

        Assert.Equal(0.51, proposed, 6);
    }

    [Fact]
    public void A_proposal_is_a_whole_percent_within_the_settings_limits()
    {
        // The rights start at 0.6137: the proposal is shown as a whole percent and stored as that, so 0.6137 would read 61 % yet be 0.6137.
        double proposed = Calibration.Propose(Reviewed(Spread(30, 0.6137, 0.9), [0.3, 0.31, 0.32, 0.6, 0.605]))!.Value;

        Assert.Equal(0.61, proposed, 6);

        // 600 right and 5 wrong from 0.30 up keep the wrong share under 1 in 100 everywhere: the proposal stays at the lowest reviewed
        // score's percent, never lower, since nothing under it was reviewed.
        Assert.Equal(0.3, Calibration.Propose(Reviewed(Spread(600, 0.305, 0.9), [0.3, 0.31, 0.32, 0.33, 0.34]))!.Value, 6);

        // Every right match below every wrong one: no threshold keeps any right match under the bar.
        Assert.Null(Calibration.Propose(Reviewed(Spread(30, 0.3, 0.5), [0.6, 0.7, 0.8, 0.9, 0.95])));
        // A wrong match at the top of the setting's range: nothing within it keeps the wrong share under the bar.
        Assert.Null(Calibration.Propose(Reviewed(Spread(30, 0.3, 0.995), [0.3, 0.31, 0.32, 0.33, 0.995])));
        Assert.Equal(SettingLimits.MaxFaceMatchThreshold, Calibration.Propose(Reviewed(Spread(30, 0.99, 0.999), [0.3, 0.31, 0.32, 0.33, 0.985]))!.Value, 6);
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
