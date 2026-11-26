using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;

namespace Bullseye.Control.Host.Updates;

/// <summary>
/// One ended update from the updater's history (<c>updates/history</c>): its request id, how it ended in the words of
/// <see cref="UpdateResultModel"/> (<c>updated</c>, <c>rolled-back</c>, <c>interrupted</c>, <c>failed</c>, <c>refused</c>), its versions,
/// whether the schedule asked for it, and when it ended.
/// </summary>
public sealed record UpdateOutcome(string Id, string State, string? From, string? To, bool Automatic, DateTimeOffset? At);

/// <summary>
/// The automatic update's window and what it may install (release plumbing, Task 10; spec D2-e).
/// <list type="bullet">
/// <item>The window is one hour from <c>updates.window</c> on the server's wall clock (<c>time.zone</c>). A start the clock skips (the
/// spring change) opens when the clock jumps past it; a start the clock passes twice (the autumn change) opens the first time, and the hour
/// is an hour of real time, so the window comes once that night.</item>
/// <item>It installs only a release <b>Update now</b> could (one click: the installed compose contract, not breaking, no earlier release
/// needed first, the updater there), on the chosen channel (a prerelease only on beta), never a development build, and never a version an
/// update on this server ended <c>rolled-back</c> on, whoever asked. <c>interrupted</c> changed nothing, so it is tried again.</item>
/// </list>
/// </summary>
public static class UpdateWindow
{
    /// <summary>How long the window stays open.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromHours(1);

    /// <summary>Whether <paramref name="now"/> is in a window that starts at <paramref name="start"/> on <paramref name="zone"/>'s clock.</summary>
    public static bool IsOpen(DateTimeOffset now, TimeZoneInfo zone, TimeOnly start) => OpenedAt(now, zone, start) is not null;

    /// <summary>When the window <paramref name="now"/> is in opened, or null outside one.</summary>
    public static DateTimeOffset? OpenedAt(DateTimeOffset now, TimeZoneInfo zone, TimeOnly start)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateOnly today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

        // Today's window, or yesterday's when it started late in the evening and runs past midnight.
        foreach (DateOnly day in new[] { today, today.AddDays(-1) })
        {
            DateTimeOffset opens = Start(day, start, zone);
            if (now >= opens && now < opens + Length)
            {
                return opens;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the schedule may ask for <paramref name="offer"/>: one click, not breaking, a release version (no commit, not a
    /// development build), a prerelease only on the beta channel, and never a version rolled back on this server.
    /// </summary>
    public static bool MayAutoInstall(UpdateOfferModel offer, UpdateChannel channel, IReadOnlyList<UpdateOutcome> history)
    {
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(history);
        if (!offer.OneClick || offer.Breaking
            || !ProductVersion.TryParse(offer.Version, out ProductVersion version) || version.Commit is not null
            || version is { Major: 0, Minor: 0, Patch: 0, Prerelease: not null }
            || (version.Prerelease is not null && channel != UpdateChannel.Beta))
        {
            return false;
        }

        return !history.Any(ended => ended.State == "rolled-back" && string.Equals(ended.To, offer.Version, StringComparison.Ordinal));
    }

    // The moment the zone's clock reads `start` on `day`: the first of two in the autumn, the jump in the spring.
    private static DateTimeOffset Start(DateOnly day, TimeOnly start, TimeZoneInfo zone)
    {
        DateTime local = day.ToDateTime(start, DateTimeKind.Unspecified);
        for (int minutes = 0; zone.IsInvalidTime(local) && minutes < 24 * 60; minutes++)
        {
            local = local.AddMinutes(1);
        }

        TimeSpan offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }
}
