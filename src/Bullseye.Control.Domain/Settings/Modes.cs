namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// The weekly schedule of modes (Home, Away, Night, …): one mode name per hour, 168
/// cells, Monday 00:00 first, in the installation's local wall-clock time. Every cell
/// names a mode: the validator rejects an empty cell when a schedule is saved, and one
/// that slips through all the same reads as <see cref="Modes.Default"/>.
/// </summary>
/// <remarks>
/// Daylight saving is the caller's job: the caller passes local wall-clock times, and
/// the grid is read by day and hour alone. On the night the clock goes back, the
/// repeated hour reads the same cell twice; on the night it goes forward, the skipped
/// hour's cell is not read.
/// </remarks>
public sealed record ModeSchedule(IReadOnlyList<string> Hours)
{
    public const int HoursPerDay = 24;
    public const int HoursPerWeek = 7 * HoursPerDay;

    public bool IsFullWeek => Hours is not null && Hours.Count == HoursPerWeek;

    /// <summary>One mode for every hour of the week.</summary>
    public static ModeSchedule Filled(string mode) => new([.. Enumerable.Repeat(mode, HoursPerWeek)]);

    /// <summary>
    /// The mode scheduled for the hour this local time falls in. A schedule that is not
    /// a full week schedules nothing, so every hour is <see cref="Modes.Default"/>.
    /// </summary>
    public string ModeAt(DateTime localTime)
    {
        if (!IsFullWeek)
        {
            return Modes.Default;
        }

        // DayOfWeek starts on Sunday; the grid starts on Monday.
        int dayIndex = ((int)localTime.DayOfWeek + 6) % 7;
        string? cell = Hours[(dayIndex * HoursPerDay) + localTime.Hour];
        return string.IsNullOrWhiteSpace(cell) ? Modes.Default : cell;
    }

    public bool Equals(ModeSchedule? other) =>
        other is not null
        && (ReferenceEquals(Hours, other.Hours)
            || (Hours is not null && other.Hours is not null && Hours.SequenceEqual(other.Hours, StringComparer.Ordinal)));

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (string hour in Hours ?? [])
        {
            hash.Add(hour, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }
}

/// <summary>How long a manual mode switch lasts.</summary>
public enum ManualHold
{
    /// <summary>Until the schedule next changes mode; then the schedule takes over again.</summary>
    UntilNextScheduledChange,

    /// <summary>"Hold until I change it": until another manual switch or until it is cleared.</summary>
    Indefinite,
}

/// <summary>
/// A mode switched to by hand, from the app, the API or a rule action alike.
/// </summary>
/// <param name="Mode">The mode switched to.</param>
/// <param name="SetAt">When, in the same local wall-clock time the schedule uses.</param>
/// <param name="Hold">How long it lasts.</param>
public sealed record ManualModeSelection(
    string Mode,
    DateTime SetAt,
    ManualHold Hold = ManualHold.UntilNextScheduledChange);

/// <summary>Why a mode is the active one.</summary>
public enum ActiveModeReason
{
    /// <summary>The schedule says so, or there is no schedule and nothing was switched by hand.</summary>
    Schedule,

    /// <summary>Switched by hand; the schedule takes over at <see cref="ActiveMode.Until"/>.</summary>
    ManualUntil,

    /// <summary>Switched by hand and held: nothing scheduled will end it.</summary>
    ManualHeld,
}

/// <summary>The active mode and why, as the top bar shows it: "Away — manual, until 18:00".</summary>
/// <param name="Mode">The mode's name.</param>
/// <param name="Reason">Why it is active.</param>
/// <param name="Until">When the schedule takes over; set only for <see cref="ActiveModeReason.ManualUntil"/>.</param>
public readonly record struct ActiveMode(string Mode, ActiveModeReason Reason, DateTime? Until = null);

public static class Modes
{
    /// <summary>The one mode an installation has until more are made.</summary>
    public const string Default = "Default";

    /// <summary>
    /// Which mode is active at <paramref name="now"/>. The domain has no clock: the
    /// caller passes the local wall-clock time, and the same kind of time in the selection.
    /// </summary>
    /// <remarks>
    /// Owner ruling, 2026-10-13: a manual switch holds until the next scheduled change,
    /// then the schedule takes over again; "hold until I change it" holds indefinitely.
    /// <list type="bullet">
    /// <item>The next scheduled change is the first hour boundary strictly after the
    /// switch at which the schedule's mode differs from the hour before. A switch made
    /// exactly on a change therefore holds until the change after it.</item>
    /// <item>The hold is half-open: at the moment of that change the schedule decides.</item>
    /// <item>It ends there even when the schedule changes to the very mode switched to by
    /// hand; the mode stays, the reason becomes the schedule. A switch to the mode the
    /// schedule already has is still a manual switch until then.</item>
    /// <item>With no schedule, or one that never changes, a switch simply holds.</item>
    /// <item>A selection without a mode, with an unknown hold, or dated after
    /// <paramref name="now"/> is not in effect. Nothing here throws.</item>
    /// </list>
    /// </remarks>
    public static ActiveMode Active(ModeSchedule? schedule, ManualModeSelection? manual, DateTime now)
    {
        var scheduled = new ActiveMode(schedule?.ModeAt(now) ?? Default, ActiveModeReason.Schedule);
        if (manual is null || string.IsNullOrWhiteSpace(manual.Mode) || manual.SetAt > now)
        {
            return scheduled;
        }

        switch (manual.Hold)
        {
            case ManualHold.Indefinite:
                return new ActiveMode(manual.Mode, ActiveModeReason.ManualHeld);

            case ManualHold.UntilNextScheduledChange:
                if (NextChangeAfter(schedule, manual.SetAt) is not DateTime change)
                {
                    return new ActiveMode(manual.Mode, ActiveModeReason.ManualHeld);
                }

                return now < change ? new ActiveMode(manual.Mode, ActiveModeReason.ManualUntil, change) : scheduled;

            default:
                return scheduled;
        }
    }

    /// <summary>
    /// The first hour boundary strictly after <paramref name="after"/> at which the
    /// scheduled mode changes, or null when the schedule never changes.
    /// </summary>
    private static DateTime? NextChangeAfter(ModeSchedule? schedule, DateTime after)
    {
        if (schedule is null || !schedule.IsFullWeek)
        {
            return null;
        }

        var hourStart = new DateTime(after.Year, after.Month, after.Day, after.Hour, 0, 0, after.Kind);
        string previous = schedule.ModeAt(hourStart);

        // After a full week the grid repeats, so a change not found by then never comes.
        for (int hours = 1; hours <= ModeSchedule.HoursPerWeek; hours++)
        {
            if ((DateTime.MaxValue - hourStart).TotalHours < hours)
            {
                return null;
            }

            DateTime boundary = hourStart.AddHours(hours);
            string mode = schedule.ModeAt(boundary);
            if (!string.Equals(mode, previous, StringComparison.Ordinal))
            {
                return boundary;
            }

            previous = mode;
        }

        return null;
    }
}
