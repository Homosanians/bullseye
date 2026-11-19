namespace Bullseye.Ai.Host.Tier2;

/// <summary>
/// How fast the second look at skipped frames may feed the detector while live cameras use it too: a scavenger, after LEDBAT (RFC 6817), that takes
/// what the live frames leave and gives it back at the first sign of harm. Once a <see cref="Window"/> it hears what the live frames went through, and
/// sets the rate (<see cref="Rate"/>, frames a second, from 0 to <see cref="MaxFps"/>):
/// <list type="bullet">
/// <item>A live frame skipped for want of time because it waited behind the second look (a busy skip it caused) halves the rate, and the rate
/// does not rise again for <see cref="Cooldown"/>. The box's own skips, which it did not cause, are not its business.</item>
/// <item>Otherwise the rate moves by <see cref="Gain"/> times how far the live frames' wait behind the second look is under <see cref="TargetWait"/>, as a
/// share of it: up when under, down when over. With no wait at all it goes from 0 to the most in about 30 clean windows.</item>
/// <item>Below <see cref="FloorFps"/> it pauses; after <see cref="Cooldown"/> it tries again at the floor. It starts at the floor too, never at the most.</item>
/// <item>At the most, after a window in which no live frame waited behind it at all, it is <see cref="Unpaced"/>: the gate opens fully and the job runs as
/// fast as the detector takes its frames, as on a quiet box at night. The first live frame held up closes it again.</item>
/// </list>
/// Not thread-safe: one caller at a time.
/// </summary>
public sealed class RecheckPace
{
    /// <summary>The most frames a second while paced; past it, with no live frame held up, it is <see cref="Unpaced"/>.</summary>
    public const double MaxFps = RecheckRunner.MaxFps;

    /// <summary>The least rate it runs at; below it, it pauses. One frame every 4 s still moves a job on.</summary>
    public const double FloorFps = 0.25;

    /// <summary>The live frames' mean wait behind the second look it aims at: a fraction of one inference (116 to 200 ms on the box's CPU).</summary>
    public static readonly TimeSpan TargetWait = TimeSpan.FromMilliseconds(50);

    /// <summary>The rate's rise in a window with no wait at all: from 0 to <see cref="MaxFps"/> in 30 such windows.</summary>
    public const double Gain = MaxFps / 30;

    /// <summary>
    /// How far over the target a window's wait may push the rate down, in shares of <see cref="Gain"/>: twice as fast down as up, so a wait well over the
    /// target lowers the rate within seconds yet never all at once (a busy skip does that).
    /// </summary>
    public const double MostDown = 2;

    /// <summary>The control window: how often it hears the live frames' figures.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    /// <summary>After a busy skip, no rise for this long; after a pause, the next try. About the time a burst of cameras delivering at once lasts.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(5);

    /// <summary>A rate that has not been above the floor for this long gives way: the job stops with what it saw and goes on later.</summary>
    public static readonly TimeSpan StarvedAfter = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _time;
    private double _rate = FloorFps;
    private bool _paused;
    private bool _open;
    private long? _cooledFrom;
    private long _aboveFloorAt;

    public RecheckPace(TimeProvider time)
    {
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _aboveFloorAt = time.GetTimestamp();
    }

    /// <summary>Frames a second the second look may send now; 0 while paused.</summary>
    public double Rate => _paused ? 0 : _rate;

    /// <summary>At the most, and the last window held no live frame up: no pace at all.</summary>
    public bool Unpaced => _open && !_paused;

    /// <summary>Paused: below the floor, until the cooldown ends and it tries again.</summary>
    public bool Paused => _paused;

    /// <summary>The rate has not been above the floor for <see cref="StarvedAfter"/> (tries at the floor that failed count as paused).</summary>
    public bool Starved => _time.GetElapsedTime(_aboveFloorAt) >= StarvedAfter;

    /// <summary>A new job takes the pace over: its starving is counted from now, not from before the gap between the jobs.</summary>
    public void Resumed() => _aboveFloorAt = _time.GetTimestamp();

    /// <summary>One window's figures from the live frames: their mean wait behind the second look (zero with no live frames), and the busy skips it caused.</summary>
    public void Observe(TimeSpan meanLiveWait, long liveSkips)
    {
        long now = _time.GetTimestamp();
        _open = false;
        if (liveSkips > 0)
        {
            _rate = _paused ? 0 : _rate / 2;
            _cooledFrom = now;
            if (_rate < FloorFps)
            {
                _paused = true;
            }
            else if (_rate > FloorFps)
            {
                _aboveFloorAt = now;
            }

            return;
        }

        bool cooling = _cooledFrom is { } from && _time.GetElapsedTime(from, now) < Cooldown;
        if (_paused)
        {
            if (!cooling)
            {
                // The try: the floor for the next window, judged at its end.
                _paused = false;
                _rate = FloorFps;
                _cooledFrom = null;
            }

            return;
        }

        double off = Math.Clamp((TargetWait - meanLiveWait) / TargetWait, -MostDown, 1);
        if (!cooling || off < 0)
        {
            _rate = Math.Min(MaxFps, _rate + (Gain * off));
        }

        if (_rate < FloorFps)
        {
            _rate = 0;
            _paused = true;
            _cooledFrom = now;
            return;
        }

        if (_rate > FloorFps)
        {
            _aboveFloorAt = now;
        }

        _open = _rate >= MaxFps && meanLiveWait <= TimeSpan.Zero;
    }
}
