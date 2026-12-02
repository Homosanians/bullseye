using Bullseye.Control.Domain.Ptz;

namespace Bullseye.Control.Domain.Tier2;

/// <summary>
/// How much a camera's picture changed between two small grey copies of it (as amended by the model comparison and accepted, 2026-11-15):
/// each copy is brought to mean <see cref="Mean"/> and spread <see cref="Spread"/> (its standard deviation) first, then the mean absolute
/// difference of the two is taken. A change of light (the sun behind a cloud, headlights, the IR switch) moves every pixel together, so
/// it is gone before the difference; a car parked or a gate left open stays. Pure.
/// </summary>
public static class SceneChange
{
    /// <summary>The grey level each copy's pixels are centred on.</summary>
    public const double Mean = 128;

    /// <summary>The standard deviation each copy's pixels are brought to.</summary>
    public const double Spread = 40;

    /// <summary>
    /// The mean absolute difference of the two copies, each brought to <see cref="Mean"/> and <see cref="Spread"/>; null when they cannot
    /// be compared (sizes differ, or a copy is empty or short). A flat copy (no spread: a black night, a blank wall) is taken as all
    /// <see cref="Mean"/>, never divided by nothing.
    /// </summary>
    public static double? Difference(PictureSample before, PictureSample after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        int count = before.Width * before.Height;
        if (before.Width != after.Width || before.Height != after.Height || count <= 0
            || before.Grey.Length < count || after.Grey.Length < count)
        {
            return null;
        }

        (double meanBefore, double scaleBefore) = Normaliser(before.Grey, count);
        (double meanAfter, double scaleAfter) = Normaliser(after.Grey, count);
        double sum = 0;
        for (int i = 0; i < count; i++)
        {
            sum += Math.Abs(((before.Grey[i] - meanBefore) * scaleBefore) - ((after.Grey[i] - meanAfter) * scaleAfter));
        }

        return sum / count;
    }

    /// <summary>The copy's mean, and what multiplies a pixel's distance from it to give <see cref="Spread"/>: 0 for a flat copy.</summary>
    private static (double Mean, double Scale) Normaliser(byte[] grey, int count)
    {
        double mean = 0;
        for (int i = 0; i < count; i++)
        {
            mean += grey[i];
        }

        mean /= count;
        double variance = 0;
        for (int i = 0; i < count; i++)
        {
            double d = grey[i] - mean;
            variance += d * d;
        }

        double deviation = Math.Sqrt(variance / count);
        return (mean, deviation < 1e-9 ? 0 : Spread / deviation);
    }
}
