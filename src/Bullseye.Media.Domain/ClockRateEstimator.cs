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
        if (!Slope(xs[..count], ys[..count], out double all)
            || !Slope(xs[..half], ys[..half], out double earlier)
            || !Slope(xs[half..count], ys[half..count], out double later))
        {
            return false;
        }

        double meanX = 0;
        double meanY = 0;
        for (int i = 0; i < count; i++)
        {
            meanX += xs[i];
            meanY += ys[i];
        }

        _lineMeanX = meanX / count;
        _lineMeanY = meanY / count;
        _lineSlope = all;
        _lineValid = true;
        fit = new ClockRateFit(all, earlier, later, span, count);
        return true;
    }

    // Ordinary least squares of arrival on media time: the slope is real seconds per media second.
    private static bool Slope(ReadOnlySpan<double> xs, ReadOnlySpan<double> ys, out double slope)
    {
        slope = 0;
        int n = xs.Length;
        double meanX = 0;
        double meanY = 0;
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
