namespace Bullseye.Control.Domain.Faces;

/// <summary>
/// The words of how sure a face name is (1h D10, Q1), said beside its method and score and never instead of them: <see cref="High"/> at or
/// above the camera's match threshold plus <see cref="Settings.SettingPaths.FaceHighMargin"/> once the threshold is calibrated,
/// <see cref="Likely"/> at or above the threshold; before calibration only <see cref="Likely"/>. A score below the threshold names no one,
/// so it has no word, and neither has a suggestion. The score beside it is said by <see cref="Localization.WholePercent"/>. Pure.
/// </summary>
public static class ConfidenceWords
{
    /// <summary>A name well above a calibrated threshold.</summary>
    public const string High = "high";

    /// <summary>A name at or above the threshold: the most an uncalibrated threshold ever says.</summary>
    public const string Likely = "likely";

    // A score read back from "0.330" is at 0.28 + 0.05.
    private const double Slack = 1e-9;

    /// <summary>The word of a name at <paramref name="score"/>; null below <paramref name="threshold"/>.</summary>
    /// <param name="threshold">The camera's <see cref="Settings.SettingPaths.FaceMatchThreshold"/>.</param>
    /// <param name="calibrated">Whether an admin has accepted a calibrated threshold (1h Task 9).</param>
    /// <param name="highMargin"><see cref="Settings.SettingPaths.FaceHighMargin"/>.</param>
    public static string? Of(double score, double threshold, bool calibrated, double highMargin)
    {
        if (!double.IsFinite(score) || score + Slack < threshold)
        {
            return null;
        }

        return calibrated && score + Slack >= threshold + highMargin ? High : Likely;
    }
}
