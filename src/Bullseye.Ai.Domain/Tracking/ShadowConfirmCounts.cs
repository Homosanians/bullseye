namespace Bullseye.Ai.Domain.Tracking;

/// <summary>
/// A shadow of one rule, counted and never applied: confirm a tentative track at its second hit when that hit's score is at or over the
/// new-track score (min_score + 0.1), instead of at <see cref="ByteTracker.Options.ConfirmHits"/>. Running totals since the camera's analysis
/// started, kept by the camera's pipeline across new settings. <see cref="Early"/>: tracks it would have confirmed that were later confirmed
/// anyway, and <see cref="EarlyMsTotal"/> how much sooner, added up. <see cref="Rescued"/>: tracks it would have confirmed that died tentative,
/// the reports it would add (real or false). One writer, the camera's thread; read from any.
/// </summary>
public sealed class ShadowConfirmCounts
{
    /// <summary>The hit the shadow rule confirms at.</summary>
    public const int Hits = 2;

    private long _early;
    private long _earlyMsTotal;
    private long _rescued;

    public long Early => Volatile.Read(ref _early);

    public long EarlyMsTotal => Volatile.Read(ref _earlyMsTotal);

    public long Rescued => Volatile.Read(ref _rescued);

    internal void AddEarly(TimeSpan sooner)
    {
        Volatile.Write(ref _earlyMsTotal, _earlyMsTotal + (long)Math.Round(Math.Max(0, sooner.TotalMilliseconds)));
        Volatile.Write(ref _early, _early + 1);
    }

    internal void AddRescued() => Volatile.Write(ref _rescued, _rescued + 1);
}
