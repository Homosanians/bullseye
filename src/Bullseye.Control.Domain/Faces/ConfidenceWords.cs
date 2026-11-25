using System.Globalization;

namespace Bullseye.Control.Domain.Faces;

/// <summary>
/// The words of how sure a face name is (1h D10, Q1), said beside its method and score and never instead of them: <see cref="High"/> at or
/// above the camera's match threshold plus <see cref="Settings.SettingPaths.FaceHighMargin"/> once the threshold is calibrated,
/// <see cref="Likely"/> at or above the threshold; before calibration only <see cref="Likely"/>. A score below the threshold names no one,
/// so it has no word. A score is shown as a whole percent, rounded down (owner: scores are stored 0 to 1 and shown as whole percents), so
/// 0.996 never reads 100 %. Pure.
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

    /// <summary>A score as a whole percent, rounded down: "82 %".</summary>
    public static string Percent(double score) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Floor((Math.Clamp(double.IsFinite(score) ? score : 0, 0, 1) * 100) + Slack):0} %");
}
