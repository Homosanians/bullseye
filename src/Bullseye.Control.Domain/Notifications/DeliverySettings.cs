using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Domain.Notifications;

/// <summary>
/// What a user's delivery settings did with one notice, kept on its notice log row beside the
/// delivery's own state.
/// </summary>
public enum NoticeDelivery
{
    /// <summary>Sent as usual.</summary>
    Sent,

    /// <summary>Sent without a sound: an important notice in the user's quiet hours.</summary>
    Silent,

    /// <summary>Held back, not sent: a normal notice in the user's quiet hours. It stays in the feed and the notice log.</summary>
    Held,

    /// <summary>Not sent: the user paused all notices, and it was not critical.</summary>
    Paused,

    /// <summary>Not sent: no channel could carry it (none chosen, or none set up for the user, such as no device or no address).</summary>
    NoChannel,
}

/// <summary>The names of <see cref="NoticeDelivery"/> as stored and as the API gives them.</summary>
public static class NoticeDeliveries
{
    public static string Name(NoticeDelivery delivery) => delivery switch
    {
        NoticeDelivery.Silent => "silent",
        NoticeDelivery.Held => "held",
        NoticeDelivery.Paused => "paused",
        NoticeDelivery.NoChannel => "no_channel",
        _ => "sent",
    };

    public static NoticeDelivery Parse(string? text) => text switch
    {
        "silent" => NoticeDelivery.Silent,
        "held" => NoticeDelivery.Held,
        "paused" => NoticeDelivery.Paused,
        "no_channel" => NoticeDelivery.NoChannel,
        _ => NoticeDelivery.Sent,
    };

    /// <summary>True when the notice goes out (as usual or silent).</summary>
    public static bool Goes(NoticeDelivery delivery) => delivery is NoticeDelivery.Sent or NoticeDelivery.Silent;
}

/// <summary>
/// One user's delivery settings: HOW notices reach them, beside the Events page's subscriptions, which say WHAT notifies.
/// <list type="bullet">
/// <item><b>Channels per level:</b> for each level, the channels it may use. A subscription sends by a channel only when it is on for the
/// subscription and on for the subscription's level, so the default (every channel on for every level) keeps each subscription as it is. Kept as
/// the channels turned off, so a channel added later (the native app) starts on.</item>
/// <item><b>Quiet hours:</b> a week of hours (<see cref="WeekSchedule"/>, Monday first) on the wall clock of <see cref="TimeZone"/> (null: the
/// box's). Inside them a normal notice is held back, an important one goes silent, a critical one goes as usual.</item>
/// <item><b>Pause all</b> until a moment: nothing goes but critical.</item>
/// </list>
/// The level read here is the subscription's own, never the level a channel carries it at (<see cref="NoticeLevels.ForChannel"/> sends critical
/// as important where a channel has no critical mode, and that must not make it quiet). Pure.
/// </summary>
public sealed record DeliverySettings(
    IReadOnlyDictionary<NoticeLevel, IReadOnlySet<string>> Off,
    WeekSchedule? QuietHours,
    string? TimeZone,
    DateTimeOffset? PausedUntil)
{
    /// <summary>Every level, in order.</summary>
    public static IReadOnlyList<NoticeLevel> Levels { get; } = [NoticeLevel.Normal, NoticeLevel.Important, NoticeLevel.Critical];

    /// <summary>Today's behaviour: every channel on for every level, no quiet hours, no pause.</summary>
    public static DeliverySettings Default { get; } = new(new Dictionary<NoticeLevel, IReadOnlySet<string>>(), null, null, null);

    /// <summary>True when notices of this level may go by this channel.</summary>
    public bool Delivers(NoticeLevel level, string channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return !(Off.TryGetValue(level, out IReadOnlySet<string>? off) && off.Contains(channel));
    }

    /// <summary>True while the pause of all notices lasts.</summary>
    public bool Paused(DateTimeOffset now) => PausedUntil is { } until && now < until;

    /// <summary>True within the quiet hours, read on the wall clock of the user's zone (<paramref name="boxZone"/> when they set none).</summary>
    public bool Quiet(DateTimeOffset now, TimeZoneInfo? zone, TimeZoneInfo boxZone)
    {
        ArgumentNullException.ThrowIfNull(boxZone);
        return QuietHours is { } hours && hours.IsOn(now, zone ?? boxZone);
    }

    /// <summary>
    /// What happens to a notice of this level now: critical always goes; otherwise a pause holds it (<see cref="NoticeDelivery.Paused"/>), then
    /// quiet hours hold a normal one and silence an important one.
    /// </summary>
    public NoticeDelivery Decide(NoticeLevel level, DateTimeOffset now, TimeZoneInfo? zone, TimeZoneInfo boxZone)
    {
        if (level == NoticeLevel.Critical)
        {
            return NoticeDelivery.Sent;
        }

        if (Paused(now))
        {
            return NoticeDelivery.Paused;
        }

        if (Quiet(now, zone, boxZone))
        {
            return level == NoticeLevel.Important ? NoticeDelivery.Silent : NoticeDelivery.Held;
        }

        return NoticeDelivery.Sent;
    }

    /// <summary>
    /// The quiet hours of a user's subscriptions, as the delivery settings take them over (one set for the user): none when none has any; the one
    /// set when they are all alike; else the strictest, every hour any of them is quiet. <paramref name="Merged"/> is true in that last case.
    /// </summary>
    public static (WeekSchedule? Hours, bool Merged) QuietOf(IEnumerable<WeekSchedule?> subscriptions)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        List<IReadOnlyList<string>> distinct = [];
        foreach (WeekSchedule hours in subscriptions.OfType<WeekSchedule>())
        {
            if (!distinct.Any(seen => seen.SequenceEqual(hours.Days, StringComparer.Ordinal)))
            {
                distinct.Add(hours.Days);
            }
        }

        if (distinct.Count == 0)
        {
            return (null, false);
        }

        char[][] days = [.. distinct[0].Select(day => day.ToCharArray())];
        foreach (IReadOnlyList<string> other in distinct.Skip(1))
        {
            for (int day = 0; day < WeekSchedule.DaysInWeek; day++)
            {
                for (int hour = 0; hour < WeekSchedule.HoursInDay; hour++)
                {
                    if (other[day][hour] == '1')
                    {
                        days[day][hour] = '1';
                    }
                }
            }
        }

        _ = WeekSchedule.TryParse([.. days.Select(day => new string(day))], out WeekSchedule? merged);
        return (merged, distinct.Count > 1);
    }
}
