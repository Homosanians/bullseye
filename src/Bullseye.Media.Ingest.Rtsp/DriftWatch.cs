namespace Bullseye.Media.Ingest.Rtsp;

/// <summary>What a frame's drift changed in what is worth telling.</summary>
internal enum DriftChange
{
    None,

    /// <summary>The drift passed the bound, or doubled since it was last told of.</summary>
    Moved,

    /// <summary>The drift is back within the lower bound.</summary>
    Over,
}

/// <summary>
/// Decides when the distance of video time from the clock is worth a line. It is told of when it passes one second,
/// again each time it has doubled since it was last told of, and over when it is back within half a second. The bounds
/// differ so that a camera whose frames arrive about a second after their time, and hovers at the first, is told of
/// once and not at every pause; the doubling keeps a drift that grows from being hidden behind that first line.
/// </summary>
internal struct DriftWatch
{
    private static readonly TimeSpan Worth = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Over = TimeSpan.FromMilliseconds(500);

    private bool _drifting;
    private TimeSpan _told;

    /// <param name="drift">The newest frame's drift.</param>
    /// <param name="mayTell">
    /// Whether a line would be logged now. A doubling counts as told only when this is true, so a drift that grows
    /// while lines are being held back is told of at the first chance, at its size then; the first passing of the
    /// bound and the end of a drift change state at once.
    /// </param>
    public DriftChange Update(TimeSpan drift, bool mayTell)
    {
        TimeSpan size = drift.Duration();
        if (!_drifting)
        {
            if (size <= Worth)
            {
                return DriftChange.None;
            }

            _drifting = true;
            _told = size;
            return DriftChange.Moved;
        }

        if (size <= Over)
        {
            _drifting = false;
            return DriftChange.Over;
        }

        if (mayTell && size >= _told * 2)
        {
            _told = size;
            return DriftChange.Moved;
        }

        return DriftChange.None;
    }
}
