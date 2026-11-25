using System.Globalization;

namespace Bullseye.Control.Domain.Localization;

/// <summary>
/// The one way a score, confidence or share stored 0 to 1 is said in text Bullseye writes (push text, audit rows): a whole percent with
/// no space, rounded down so 0.996 never reads 100% ("82%"), in the invariant culture. The web's
/// <c>formatPercent</c> (<c>Intl.NumberFormat</c> percent, en) says the same. Pure.
/// </summary>
public static class WholePercent
{
    // 0.29 * 100 is 28.999999999999996.
    private const double Slack = 1e-9;

    /// <summary><paramref name="share"/>, 0 to 1 (clamped), as "82%".</summary>
    public static string Of(double share) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Floor((Math.Clamp(double.IsFinite(share) ? share : 0, 0, 1) * 100) + Slack):0}%");
}
