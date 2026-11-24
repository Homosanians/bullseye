namespace Bullseye.Control.Domain.Settings;

/// <summary>
/// The weekly schedule of modes (<see cref="BuiltInModes"/>): one mode id per hour, 168
/// cells, Monday 00:00 first, in the installation's local wall-clock time. Every cell
/// names a mode: the validator rejects an empty cell when a schedule is saved, and one
/// that slips through all the same reads as <see cref="Modes.Default"/>.
/// </summary>
/// <remarks>
/// The grid is read by the day and hour a time shows on the local clock. On the night
/// the clock goes back, both passes of the repeated hour read the same cell; on the
/// night it goes forward, the skipped hour's cell is not read.
/// </remarks>
public sealed record ModeSchedule(IReadOnlyList<string> Hours)
{
    public const int HoursPerDay = 24;
    public const int HoursPerWeek = 7 * HoursPerDay;

    public bool IsFullWeek => Hours is not null && Hours.Count == HoursPerWeek;

    /// <summary>One mode for every hour of the week.</summary>
    public static ModeSchedule Filled(string mode) => new([.. Enumerable.Repeat(mode, HoursPerWeek)]);

    /// <summary>
    /// The mode scheduled for the hour this time falls in, read on the clock its offset
    /// gives: pass a time that carries the installation's local offset. A schedule that
    /// is not a full week schedules nothing, so every hour is <see cref="Modes.Default"/>.
    /// </summary>
    public string ModeAt(DateTimeOffset localTime)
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
/// <param name="SetAt">
/// The instant of the switch, carrying the installation's local offset as it was then,
/// so the hour of the grid the switch was made in is known.
/// </param>
/// <param name="Hold">How long it lasts.</param>
public sealed record ManualModeSelection(
    string Mode,
    DateTimeOffset SetAt,
    ManualHold Hold = ManualHold.UntilNextScheduledChange);

/// <summary>Why a mode is the active one.</summary>
public enum ActiveModeReason
{
    /// <summary>The schedule says so, or there is no schedule and nothing was switched by hand.</summary>
    Schedule,

    /// <summary>Switched by hand; the schedule takes over at <see cref="ActiveMode.Until"/>.</summary>
    ManualUntil,

    /// <summary>Switched by hand with "hold until I change it".</summary>
    ManualHeld,

    /// <summary>
    /// Switched by hand until the next scheduled change, but there is no schedule, or
    /// the schedule never changes mode, so nothing will end it. The UI can say so.
    /// </summary>
    ManualNoScheduledChange,
}

/// <summary>The active mode and why, as the top bar shows it: "Away — manual, until 18:00".</summary>
/// <param name="Mode">The mode's name.</param>
/// <param name="Reason">Why it is active.</param>
/// <param name="Until">
/// The instant the schedule takes over, on the same offset as the "now" that was asked
/// about; set only for <see cref="ActiveModeReason.ManualUntil"/>.
/// </param>
public readonly record struct ActiveMode(string Mode, ActiveModeReason Reason, DateTimeOffset? Until = null);

/// <summary>
/// The two modes Bullseye has (spec 2026-11-23): Home and Away, by id. Their names are translated at display; a custom mode later is
/// one more id.
/// </summary>
public static class BuiltInModes
{
    public const string Home = "home";
    public const string Away = "away";

    /// <summary>Every mode, in the order they are listed.</summary>
    public static IReadOnlyList<string> All { get; } = [Home, Away];
}

public static class Modes
{
    /// <summary>The mode of every hour no schedule names: Home, so an installation without a schedule is Home all week.</summary>
    public const string Default = BuiltInModes.Home;

    /// <summary>
    /// Which mode is active at <paramref name="now"/>. The domain has no clock and no
    /// time zone data. The contract: the caller passes <paramref name="now"/> as an
    /// instant carrying the installation's local offset at that instant (a time kept in
    /// UTC is converted first), and stores a manual switch the same way.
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
    /// <item>With no schedule, or one that never changes, an until-next-change switch
    /// never ends, and the reason says so (<see cref="ActiveModeReason.ManualNoScheduledChange"/>).</item>
    /// <item>The hold's end is worked out from the switch and the schedule each time, not
    /// stored. So saving a schedule re-evaluates an earlier switch from the time it was
    /// made: a change the new schedule has between then and now ends the hold at once.</item>
    /// <item>A selection without a mode, with an unknown hold, or made after
    /// <paramref name="now"/> is not in effect. Nothing here throws.</item>
    /// </list>
    /// Daylight saving. Whether a switch is in effect, and whether its hold has ended, are
    /// decided by comparing instants, never clock readings, so the hour the clock repeats
    /// can neither end a hold nor bring one back. The clock is used for two things only:
    /// to read the grid, and to find the hour boundaries. Boundaries are laid out on the
    /// clock of <paramref name="now"/>'s offset, starting from the hour of the grid the
    /// switch was made in. That is exact whenever the offset did not change between the
    /// switch and now, and for every boundary after the latest clock change. Boundaries
    /// that lie before a clock change, seen from after it, are read one hour off; this
    /// can matter only when the schedule held a mode for a single hour in that stretch.
    /// Before a clock change, <see cref="ActiveMode.Until"/> shows the right clock time
    /// for a change that lies after it, though as an instant it is the offset change off.
    /// </remarks>
    public static ActiveMode Active(ModeSchedule? schedule, ManualModeSelection? manual, DateTimeOffset now)
    {
        var scheduled = new ActiveMode(schedule?.ModeAt(now) ?? Default, ActiveModeReason.Schedule);

        // DateTimeOffset compares instants: 02:50 +02:00 is before 02:10 +01:00.
        if (manual is null || string.IsNullOrWhiteSpace(manual.Mode) || manual.SetAt > now)
        {
            return scheduled;
        }

        switch (manual.Hold)
        {
            case ManualHold.Indefinite:
                return new ActiveMode(manual.Mode, ActiveModeReason.ManualHeld);

            case ManualHold.UntilNextScheduledChange:
                if (NextChangeAfter(schedule, manual.SetAt, now.Offset) is not DateTimeOffset change)
                {
                    return new ActiveMode(manual.Mode, ActiveModeReason.ManualNoScheduledChange);
                }

                return now < change ? new ActiveMode(manual.Mode, ActiveModeReason.ManualUntil, change) : scheduled;

            default:
                return scheduled;
        }
    }

    /// <summary>
    /// The instant of the first hour boundary strictly after the switch at which the
    /// scheduled mode changes, with the boundaries laid out on the clock of
    /// <paramref name="clock"/>; null when the schedule never changes.
    /// </summary>
    private static DateTimeOffset? NextChangeAfter(ModeSchedule? schedule, DateTimeOffset setAt, TimeSpan clock)
    {
        if (schedule is null || !schedule.IsFullWeek)
        {
            return null;
        }

        try
        {
            // The mode of the hour the switch was made in, on the clock it was made on.
            string previous = schedule.ModeAt(setAt);

            DateTimeOffset onClock = setAt.ToOffset(clock);
            DateTimeOffset hourStart = onClock.AddTicks(-(onClock.Ticks % TimeSpan.TicksPerHour));

            // After a full week the grid repeats, so a change not found by then never comes.
            // One hour more covers a switch made on a clock an hour apart from this one.
            for (int hours = 1; hours <= ModeSchedule.HoursPerWeek + 1; hours++)
            {
                DateTimeOffset boundary = hourStart.AddHours(hours);
                string mode = schedule.ModeAt(boundary);
                if (!string.Equals(mode, previous, StringComparison.Ordinal))
                {
                    return boundary;
                }

                previous = mode;
            }

            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            // A time at the very end of the calendar has no next hour.
            return null;
        }
    }
}
