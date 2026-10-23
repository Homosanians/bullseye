namespace Bullseye.Media.Domain;

/// <summary>
/// The result of one fit: <paramref name="Rate"/> is real seconds per media second (k), over the whole window;
/// <paramref name="EarlierRate"/> and <paramref name="LaterRate"/> are the same over its older and newer half,
/// which tell whether the rate holds still.
/// </summary>
public sealed record ClockRateFit(double Rate, double EarlierRate, double LaterRate, double SpanSeconds, int Slots);

/// <summary>
/// Measures how fast a camera's media clock runs against the server's clock, from (media time, arrival time)
/// pairs, over a sliding window of about two minutes.
/// <para>
/// Network and burst delay only ever make a frame late, never early. So the arrivals are put into two-second slots
/// and each slot keeps its least late pair (the least arrival minus media time). Slots without a frame (a pause of a
/// smart codec, a lost connection) are skipped. A least-squares line through the slots' pairs gives the rate, and
/// the same fit over each half of the window tells whether it is steady. Nothing is allocated per frame.
/// </para>
/// <para>Always fed the camera's own times, never the corrected ones, so there is no loop. One thread at a time.</para>
/// </summary>
public sealed class ClockRateEstimator
{
    public const int SlotCount = 80;
    public const double SlotSeconds = 2;
    public const double DefaultMinimumSpanSeconds = 120;

    private const int MinimumSlots = 20;

    private readonly double _minimumSpan;

    /// <param name="minimumSpanSeconds">How long the pairs of a fit must span; the window holds 160 s, so more than 156 is never reached.</param>
    public ClockRateEstimator(double minimumSpanSeconds = DefaultMinimumSpanSeconds)
    {
        _minimumSpan = Math.Min(minimumSpanSeconds, (SlotCount - 2) * SlotSeconds);
    }

    private readonly long[] _index = new long[SlotCount];
    private readonly bool[] _filled = new bool[SlotCount];
    private readonly double[] _media = new double[SlotCount];
    private readonly double[] _arrival = new double[SlotCount];
    private bool _started;
    private double _originMedia;
    private double _originArrival;
    private long _newest;

    // The line of the last fit of the whole window: arrival = meanY + slope * (media - meanX), relative to the origins.
    private bool _lineValid;
    private double _lineMeanX;
    private double _lineMeanY;
    private double _lineSlope;

    /// <summary>
    /// When a frame of this media time was produced by the line of the last fit: the least late arrival the camera's
    /// frames show, which is where its clock really is. False before a fit, and after <see cref="Reset"/>.
    /// Audio and video, each fitted on its own, give the same instant for the same moment of the scene.
    /// </summary>
    public bool TryPredictArrival(double mediaSeconds, out double arrivalSeconds)
    {
        if (!_lineValid)
        {
            arrivalSeconds = 0;
            return false;
        }

        arrivalSeconds = _originArrival + _lineMeanY + (_lineSlope * ((mediaSeconds - _originMedia) - _lineMeanX));
        return double.IsFinite(arrivalSeconds);
    }

    /// <summary>Forgets every pair: the camera's timestamps have broken or started over.</summary>
    public void Reset()
    {
        _started = false;
        _lineValid = false;
        Array.Clear(_filled);
    }

    /// <summary>Takes one frame: its media time and the time it arrived, both in seconds.</summary>
    public void Add(double mediaSeconds, double arrivalSeconds)
    {
        if (!_started)
        {
            _started = true;
            _originMedia = mediaSeconds;
            _originArrival = arrivalSeconds;
            _newest = 0;
        }

        double x = mediaSeconds - _originMedia;
        double y = arrivalSeconds - _originArrival;
        long index = (long)Math.Floor(y / SlotSeconds);
        if (index < 0)
        {
            return;
        }

        int at = (int)(index % SlotCount);
        if (!_filled[at] || _index[at] != index)
        {
            _filled[at] = true;
            _index[at] = index;
            _media[at] = x;
            _arrival[at] = y;
        }
        else if (y - x < _arrival[at] - _media[at])
        {
            _media[at] = x;
            _arrival[at] = y;
        }

        if (index > _newest)
        {
            _newest = index;
        }
    }

    /// <summary>The fit over the window, or false when the window does not yet hold a minute of slots or the pairs say nothing.</summary>
    public bool TryFit([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ClockRateFit? fit)
    {
        fit = null;
        if (!_started)
        {
            return false;
        }

        Span<double> xs = stackalloc double[SlotCount];
        Span<double> ys = stackalloc double[SlotCount];
        int count = 0;
        for (long index = Math.Max(0, _newest - SlotCount + 1); index <= _newest; index++)
        {
            int at = (int)(index % SlotCount);
            if (_filled[at] && _index[at] == index)
            {
                xs[count] = _media[at];
                ys[count] = _arrival[at];
                count++;
            }
        }

        if (count < MinimumSlots)
        {
            return false;
        }

        double span = ys[count - 1] - ys[0];
        if (span < _minimumSpan)
        {
            return false;
        }

        int half = count / 2;
        if (!Line(xs[..count], ys[..count], out double all, out double meanX, out double meanY)
            || !Line(xs[..half], ys[..half], out double earlier, out _, out _)
            || !Line(xs[half..count], ys[half..count], out double later, out _, out _))
        {
            return false;
        }

        _lineMeanX = meanX;
        _lineMeanY = meanY;
        _lineSlope = all;
        _lineValid = true;
        fit = new ClockRateFit(all, earlier, later, span, count);
        return true;
    }

    // Least squares of arrival on media time, twice: lateness only ever adds to an arrival, so after a first line the points
    // above it (the later half of the residuals) are dropped and the line is fitted again through the less late ones. A
    // busy receiver that holds a stretch of frames back for seconds then bends the line less. The slope is real seconds per
    // media second; the means are those of the points kept, the line goes through them.
    private static bool Line(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, out double slope, out double meanX, out double meanY)
    {
        meanX = 0;
        meanY = 0;
        if (!Slope(xs, ys, out slope, out meanX, out meanY))
        {
            return false;
        }

        int n = xs.Length;
        Span<double> residuals = stackalloc double[n];
        Span<double> sorted = stackalloc double[n];
        for (int i = 0; i < n; i++)
        {
            residuals[i] = ys[i] - (meanY + (slope * (xs[i] - meanX)));
        }

        residuals.CopyTo(sorted);
        sorted.Sort();
        double median = sorted[n / 2];
        Span<double> keptX = stackalloc double[n];
        Span<double> keptY = stackalloc double[n];
        int kept = 0;
        for (int i = 0; i < n; i++)
        {
            if (residuals[i] <= median)
            {
                keptX[kept] = xs[i];
                keptY[kept] = ys[i];
                kept++;
            }
        }

        // Too few left to say anything of a slope: the first line stands.
        if (kept < 8 || !Slope(keptX[..kept], keptY[..kept], out double second, out double secondMeanX, out double secondMeanY))
        {
            return true;
        }

        slope = second;
        meanX = secondMeanX;
        meanY = secondMeanY;
        return true;
    }

    private static bool Slope(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, out double slope, out double meanX, out double meanY)
    {
        slope = 0;
        meanX = 0;
        meanY = 0;
        int n = xs.Length;
        for (int i = 0; i < n; i++)
        {
            meanX += xs[i];
            meanY += ys[i];
        }

        meanX /= n;
        meanY /= n;
        double sxy = 0;
        double sxx = 0;
        for (int i = 0; i < n; i++)
        {
            double dx = xs[i] - meanX;
            sxy += dx * (ys[i] - meanY);
            sxx += dx * dx;
        }

        // Media time that hardly moves while the clock does: no rate to speak of.
        if (sxx < 1e-9)
        {
            return false;
        }

        slope = sxy / sxx;
        return double.IsFinite(slope);
    }
}
