using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Alerts;

/// <summary>
/// The Armed switch as last set by hand (1d Task 15b): the value of <c>alerts.armed</c>, and when it was switched; null when the
/// moment is not known (never switched through the switch, or set as a plain setting), which with a schedule leaves the schedule to decide.
/// </summary>
public sealed record ArmedSwitch(bool Armed, DateTimeOffset? At);

/// <summary>Whether the box is armed now; <paramref name="ByHand"/> when the switch decides rather than the schedule; <paramref name="Until"/>
/// is the schedule's next change, when the state may change by itself; null when nothing will change it.</summary>
public sealed record ArmedNow(bool Armed, bool ByHand, DateTimeOffset? Until);

/// <summary>
/// Armed and Disarmed, before the modes: one switch with an optional weekly schedule (<c>alerts.arm_schedule</c>; an hour on is
/// armed). Pure.
/// <list type="bullet">
/// <item>No schedule: the switch decides, and nothing ends it.</item>
/// <item>With a schedule, a switch by hand holds until the schedule's first change after it (Phase 3's modes do the same,
/// <see cref="Settings.Modes.Active"/>); at that moment, and with no switch, the schedule decides. A schedule that never changes lets a switch
/// hold for good.</item>
/// <item>The hours are the wall clock of the box's time zone. Changes are found on a 15-minute grid of instants, which holds every hour
/// boundary of every zone in use, so a daylight-saving change is followed.</item>
/// </list>
/// </summary>
public static class ArmedState
{
    /// <summary>The grid the schedule's changes are looked for on.</summary>
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(15);

    /// <summary>A week and a day: past it, a schedule that has not changed never will.</summary>
    private static readonly int MaxSteps = (int)(TimeSpan.FromDays(8) / Step);

    /// <summary>Whether the box is armed at <paramref name="now"/>, why, and until when.</summary>
    public static ArmedNow At(ArmedSwitch hand, WeekSchedule? schedule, DateTimeOffset now, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(hand);
        ArgumentNullException.ThrowIfNull(boxZone);
        if (schedule is null)
        {
            return new ArmedNow(hand.Armed, true, null);
        }

        if (hand.At is { } at && at <= now)
        {
            DateTimeOffset? end = NextChange(schedule, at, boxZone);
            if (end is null || now < end)
            {
                return new ArmedNow(hand.Armed, true, end);
            }
        }

        return new ArmedNow(schedule.IsOn(now, boxZone), false, NextChange(schedule, now, boxZone));
    }

    /// <summary>The first moment strictly after <paramref name="after"/> at which the schedule changes; null when it never does.</summary>
    public static DateTimeOffset? NextChange(WeekSchedule schedule, DateTimeOffset after, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(boxZone);
        bool state = schedule.IsOn(after, boxZone);
        var at = new DateTimeOffset(after.UtcTicks - (after.UtcTicks % Step.Ticks), TimeSpan.Zero);
        for (int i = 0; i < MaxSteps; i++)
        {
            at += Step;
            if (schedule.IsOn(at, boxZone) != state)
            {
                return at;
            }
        }

        return null;
    }
}
