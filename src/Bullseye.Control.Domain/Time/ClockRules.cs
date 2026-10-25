namespace Bullseye.Control.Domain.Time;

/// <summary>Where a camera's clock stands against the box's.</summary>
public enum ClockState
{
    /// <summary>Within <see cref="ClockRules.DriftLimit"/> of the box.</summary>
    InSync,

    /// <summary>Further than <see cref="ClockRules.DriftLimit"/> from the box.</summary>
    Drifting,

    /// <summary>The last set of the camera's clock was refused.</summary>
    Refused,

    /// <summary>The camera has not answered since the box started, or the last time it was asked.</summary>
    Unknown,

    /// <summary>The box leaves the camera's clock alone (<c>clock.sync</c> is off) and has not measured it yet.</summary>
    Unmanaged,
}

/// <summary>The arithmetic of camera clocks. Pure: the callers read the clocks.</summary>
public static class ClockRules
{
    /// <summary>A clock further than this from the box's, either way, is drifting. Exactly this far is still in sync.</summary>
    public static readonly TimeSpan DriftLimit = TimeSpan.FromSeconds(5);

    /// <summary>The offset is kept to this step.</summary>
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);

    /// <summary>A corrected event time further than this from the event's arrival is not believed.</summary>
    private static readonly TimeSpan BelievableDistance = TimeSpan.FromDays(1);

    /// <summary>
    /// Camera minus box, with the round trip taken off: the camera's reading minus the midpoint of the request and
    /// the answer. Rounded to 100 ms.
    /// </summary>
    public static TimeSpan Offset(DateTimeOffset cameraTime, DateTimeOffset requestSent, DateTimeOffset answerReceived)
    {
        TimeSpan trip = answerReceived - requestSent;
        DateTimeOffset midpoint = requestSent + (trip < TimeSpan.Zero ? TimeSpan.Zero : trip / 2);
        TimeSpan raw = cameraTime - midpoint;
        long steps = (long)Math.Round(raw.Ticks / (double)Step.Ticks, MidpointRounding.AwayFromZero);
        return TimeSpan.FromTicks(steps * Step.Ticks);
    }

    /// <summary>Drifting when the absolute offset is above the limit; in sync otherwise.</summary>
    public static ClockState Classify(TimeSpan offset) => offset.Duration() > DriftLimit ? ClockState.Drifting : ClockState.InSync;

    /// <summary>
    /// The time an event happened by the box's clock: the camera's time minus the offset. Null (date it by its arrival)
    /// when the offset is unknown or the corrected time is more than a day from the arrival.
    /// </summary>
    public static DateTimeOffset? CorrectEventTime(DateTimeOffset cameraTime, TimeSpan? offset, DateTimeOffset arrival)
    {
        if (offset is not { } known)
        {
            return null;
        }

        DateTimeOffset corrected = cameraTime - known;
        return (corrected - arrival).Duration() > BelievableDistance ? null : corrected;
    }
}
