namespace Bullseye.Control.Domain.Ptz;

/// <summary>A small grey copy of a camera's live picture (row by row, one byte a pixel) and when its frame was decoded: what the AI host keeps of its last frame.</summary>
public sealed record PictureSample(int Width, int Height, byte[] Grey, DateTimeOffset At);

/// <summary>
/// Whether a camera turned, seen in its live picture: for a camera whose reported position does not change when it moves, a "not moved"
/// from the position means nothing. Two samples, one before a command and one after it settled, are compared: a turn moves the whole picture, so the best
/// alignment of the two is off the middle or nothing aligns at all; a person walking through, or the picture's noise, leaves the best alignment where it was.
/// Cheap: a search of every shift up to <see cref="SearchShare"/> of the sample, by the mean absolute difference, on a sample about 64 pixels wide.
/// </summary>
public static class PictureShift
{
    /// <summary>The widest shift searched, as a share of the sample's width and height.</summary>
    public const double SearchShare = 0.25;

    /// <summary>Two samples whose mean difference, as they are, is below this many grey levels show the same picture: the camera did not turn.</summary>
    public const double Same = 4;

    /// <summary>A best alignment off the middle counts as a turn only when it is at least this much better than the middle (a share of the middle's difference).</summary>
    public const double Better = 0.6;

    /// <summary>Samples this unlike, as they are, and that no shift aligns, are a different picture: a turn further than the search.</summary>
    public const double Different = 30;

    /// <summary>
    /// A picture before whose grey levels vary less than this (their standard deviation) has nothing to align by (night, IR glare, sky, a blank wall): no
    /// verdict, never "not moved".
    /// </summary>
    public const double Flat = 6;

    /// <summary>A turn expected to shift the picture by fewer pixels of the sample than this cannot be told from the noise: no verdict.</summary>
    public const double LeastPixels = 2;

    /// <summary>
    /// True when the picture turned between the samples, false when it did not, null when they cannot tell (sizes differ, empty, a flat picture, or a turn
    /// expected to be too small to see: <paramref name="expectedShare"/>, the share of the picture the command should move it by, when known).
    /// </summary>
    public static bool? Moved(PictureSample before, PictureSample after, double? expectedShare = null)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        if (before.Width != after.Width || before.Height != after.Height || before.Width < 8 || before.Height < 8
            || before.Grey.Length < before.Width * before.Height || after.Grey.Length < after.Width * after.Height)
        {
            return null;
        }

        if (expectedShare is { } share && Math.Abs(share) * before.Width < LeastPixels)
        {
            return null;
        }

        if (Spread(before) < Flat)
        {
            return null;
        }

        double still = Difference(before, after, 0, 0);
        if (still < Same)
        {
            return false;
        }

        int reachX = Math.Max(1, (int)(before.Width * SearchShare));
        int reachY = Math.Max(1, (int)(before.Height * SearchShare));
        double best = still;
        (int X, int Y) at = (0, 0);
        for (int dy = -reachY; dy <= reachY; dy++)
        {
            for (int dx = -reachX; dx <= reachX; dx++)
            {
                if (dx == 0 && dy == 0)
                {
                    continue;
                }

                double difference = Difference(before, after, dx, dy);
                if (difference < best)
                {
                    best = difference;
                    at = (dx, dy);
                }
            }
        }

        if (at != (0, 0) && best <= still * Better)
        {
            return true;
        }

        // Nothing aligns better than the middle: the same view changed (a person, the light), unless it changed so much it is another view.
        return still >= Different;
    }

    /// <summary>The standard deviation of a sample's grey levels.</summary>
    private static double Spread(PictureSample sample)
    {
        int count = sample.Width * sample.Height;
        double sum = 0;
        double squares = 0;
        for (int i = 0; i < count; i++)
        {
            sum += sample.Grey[i];
            squares += sample.Grey[i] * (double)sample.Grey[i];
        }

        double mean = sum / count;
        return Math.Sqrt(Math.Max(0, (squares / count) - (mean * mean)));
    }

    /// <summary>The mean absolute difference where the picture after, shifted by (<paramref name="dx"/>, <paramref name="dy"/>), overlaps the one before.</summary>
    private static double Difference(PictureSample before, PictureSample after, int dx, int dy)
    {
        int width = before.Width;
        int height = before.Height;
        long sum = 0;
        long count = 0;
        for (int y = Math.Max(0, -dy); y < Math.Min(height, height - dy); y++)
        {
            int rowBefore = y * width;
            int rowAfter = (y + dy) * width;
            for (int x = Math.Max(0, -dx); x < Math.Min(width, width - dx); x++)
            {
                sum += Math.Abs(before.Grey[rowBefore + x] - after.Grey[rowAfter + x + dx]);
                count++;
            }
        }

        return count == 0 ? double.MaxValue : (double)sum / count;
    }
}
