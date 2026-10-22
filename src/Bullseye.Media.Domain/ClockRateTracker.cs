namespace Bullseye.Media.Domain;

/// <summary>
/// Decides, from the measured rate of a camera's clock, how the timeline should treat its timestamps.
/// <para>
/// Every <see cref="EvaluationSeconds"/> of real time, once the estimator has a minute of pairs, the fit is judged:
/// </para>
/// <list type="bullet">
/// <item>It is <b>steady</b> when the two halves of the window agree within <see cref="SteadyShare"/>.</item>
/// <item>The rate is <b>off</b> when it is more than <see cref="OffShare"/> from 1. A steady, off rate seen twice in a row
/// (so it has held over more than the window) turns correction on, at that rate. A rate within 2 % of 1 is the camera's
/// jitter and a smart codec's pauses, not a fault, and is never corrected.</item>
/// <item>While corrected, a steady fit moves the rate in use a quarter of the way to it per evaluation (never a step), and
/// a rate within <see cref="BackToNormalShare"/> of 1 for a whole minute turns correction off again.</item>
/// <item>A fit that is not steady (or makes no sense) eighteen times in a row (more than the window takes to forget a shift in the rate), while the rate is not plainly 1, means the
/// camera's timestamps are of no use: frames are stamped by arrival until three steady fits in a row say otherwise.</item>
/// </list>
/// Not thread-safe: the receive thread's alone. <see cref="Policy"/> is the only member another thread may set.
/// </summary>
public sealed class ClockRateTracker
{
    public const double EvaluationSeconds = 5;
    public const double OffShare = 0.02;
    public const double BackToNormalShare = 0.01;
    public const double SteadyShare = 0.03;
    public const double MinimumRate = 0.1;
    public const double MaximumRate = 10;

    private const int ConfirmingFits = 2;
    private const int UnsteadyFitsForArrival = 18;
    private const int SteadyFitsToLeaveArrival = 3;
    private const int NearOneFitsToStop = 12;
    private const double Smoothing = 0.25;

    private readonly ClockRateEstimator _estimator = new();
    private int _policy;
    private TimestampPolicy _appliedPolicy;
    private double _lastEvaluation = double.NaN;
    private double _nextTry = double.MinValue;
    private int _offRun;
    private int _unsteadyRun;
    private int _steadyRun;
    private int _nearOneRun;

    public ClockRateTracker(TimestampPolicy policy = TimestampPolicy.Auto)
    {
        _policy = (int)policy;
        _appliedPolicy = policy;
        Mode = PolicyMode(policy);
    }

    /// <summary>The setting. May be set from any thread; the receive thread takes it up at its next frame.</summary>
    public TimestampPolicy Policy
    {
        get => (TimestampPolicy)Volatile.Read(ref _policy);
        set => Volatile.Write(ref _policy, (int)value);
    }

    /// <summary>What the timeline should do now.</summary>
    public ClockCorrectionMode Mode { get; private set; }

    /// <summary>Real seconds per media second to scale by while <see cref="Mode"/> is <see cref="ClockCorrectionMode.RateCorrected"/>; 1 otherwise.</summary>
    public double Rate { get; private set; } = 1;

    /// <summary>The last fit, for tests and logs; null before the first.</summary>
    public ClockRateFit? LastFit { get; private set; }

    /// <summary>Takes one frame's media time and arrival, both in seconds, and judges the rate when it is time to.</summary>
    public void Observe(double mediaSeconds, double arrivalSeconds)
    {
        TimestampPolicy policy = Policy;
        if (policy != _appliedPolicy)
        {
            _appliedPolicy = policy;
            Mode = PolicyMode(policy);
            Rate = 1;
            ResetRuns();
            _estimator.Reset();
            _lastEvaluation = double.NaN;
            _nextTry = double.MinValue;
        }

        if (policy != TimestampPolicy.Auto)
        {
            return;
        }

        _estimator.Add(mediaSeconds, arrivalSeconds);
        if (!double.IsNaN(_lastEvaluation) && arrivalSeconds - _lastEvaluation < EvaluationSeconds)
        {
            return;
        }

        if (arrivalSeconds < _nextTry)
        {
            return;
        }

        if (!_estimator.TryFit(out ClockRateFit fit))
        {
            // Not enough pairs yet (the first minute): ask again in a second, not at every frame.
            _nextTry = arrivalSeconds + 1;
            return;
        }

        _lastEvaluation = arrivalSeconds;
        LastFit = fit;
        Judge(fit);
    }

    /// <summary>
    /// When a frame of this media time was produced by the line of the last fit (see
    /// <see cref="ClockRateEstimator.TryPredictArrival"/>), in the seconds <see cref="Observe"/> is given.
    /// </summary>
    public bool TryPredictArrival(double mediaSeconds, out double arrivalSeconds) =>
        _estimator.TryPredictArrival(mediaSeconds, out arrivalSeconds);

    /// <summary>
    /// Starts out corrected at a rate known already: a track that is made again for another clock rate (the camera's audio
    /// changed) keeps what was learnt, because the rate is real seconds per media second and does not depend on the clock rate.
    /// </summary>
    public void Seed(ClockCorrectionMode mode, double rate)
    {
        if (_appliedPolicy != TimestampPolicy.Auto || mode != ClockCorrectionMode.RateCorrected)
        {
            return;
        }

        Mode = mode;
        Rate = rate;
    }

    /// <summary>The camera's timestamps broke or started over: the pairs so far say nothing about the next ones. What was decided stays.</summary>
    public void Break()
    {
        _estimator.Reset();
        _lastEvaluation = double.NaN;
        _nextTry = double.MinValue;
    }

    private static ClockCorrectionMode PolicyMode(TimestampPolicy policy) =>
        policy == TimestampPolicy.Arrival ? ClockCorrectionMode.ArrivalStamped : ClockCorrectionMode.None;

    private void ResetRuns()
    {
        _offRun = 0;
        _unsteadyRun = 0;
        _steadyRun = 0;
        _nearOneRun = 0;
    }

    private void Judge(ClockRateFit fit)
    {
        double k = fit.Rate;
        bool sensible = double.IsFinite(k) && k is >= MinimumRate and <= MaximumRate;
        bool steady = sensible
            && Math.Abs(fit.EarlierRate - fit.LaterRate) <= SteadyShare * k
            && fit.EarlierRate is >= MinimumRate and <= MaximumRate
            && fit.LaterRate is >= MinimumRate and <= MaximumRate;
        // Off means the whole window and both its halves are: one step in the arrival times (a clock that leapt, a
        // buffer emptied at once) bends the line of the window but leaves each half's slope at 1.
        bool off = sensible
            && Math.Abs(k - 1) > OffShare
            && Math.Abs(fit.EarlierRate - 1) > OffShare
            && Math.Abs(fit.LaterRate - 1) > OffShare;

        switch (Mode)
        {
            case ClockCorrectionMode.None:
                if (steady && off)
                {
                    _unsteadyRun = 0;
                    if (++_offRun >= ConfirmingFits)
                    {
                        Mode = ClockCorrectionMode.RateCorrected;
                        Rate = k;
                        _nearOneRun = 0;
                    }
                }
                else
                {
                    _offRun = 0;
                    CountUnsteady(fit, steady);
                }

                break;

            case ClockCorrectionMode.RateCorrected:
                // Fits near 1 count toward switching off whether or not the window is steady: a clock that comes right
                // leaves a window of two rates, which is not steady for a minute.
                _nearOneRun = sensible && Math.Abs(k - 1) <= BackToNormalShare ? _nearOneRun + 1 : 0;
                if (_nearOneRun >= NearOneFitsToStop)
                {
                    Mode = ClockCorrectionMode.None;
                    Rate = 1;
                    ResetRuns();
                }
                else if (steady)
                {
                    _unsteadyRun = 0;
                    Rate += (k - Rate) * Smoothing;
                }
                else
                {
                    // The rate moved, and the window still holds the old one: follow the newer half meanwhile.
                    if (fit.LaterRate is >= MinimumRate and <= MaximumRate)
                    {
                        Rate += (fit.LaterRate - Rate) * Smoothing;
                    }

                    CountUnsteady(fit, steady: false);
                }

                break;

            case ClockCorrectionMode.ArrivalStamped:
                if (steady && _appliedPolicy == TimestampPolicy.Auto)
                {
                    if (++_steadyRun >= SteadyFitsToLeaveArrival)
                    {
                        Mode = off ? ClockCorrectionMode.RateCorrected : ClockCorrectionMode.None;
                        Rate = off ? k : 1;
                        ResetRuns();
                    }
                }
                else
                {
                    _steadyRun = 0;
                }

                break;
        }
    }

    // A fit that is not steady counts only when the rate is not plainly 1 either: a camera whose clock is right does
    // not lose it for a pause or a burst, and a pause must never turn a good stream to arrival stamping.
    private void CountUnsteady(ClockRateFit fit, bool steady)
    {
        if (steady)
        {
            _unsteadyRun = 0;
            return;
        }

        bool plainlyOne = double.IsFinite(fit.Rate)
            && Math.Abs(fit.Rate - 1) <= OffShare
            && Math.Abs(fit.EarlierRate - 1) <= OffShare
            && Math.Abs(fit.LaterRate - 1) <= OffShare;
        if (plainlyOne)
        {
            _unsteadyRun = 0;
            return;
        }

        if (++_unsteadyRun >= UnsteadyFitsForArrival)
        {
            Mode = ClockCorrectionMode.ArrivalStamped;
            Rate = 1;
            ResetRuns();
        }
    }
}
