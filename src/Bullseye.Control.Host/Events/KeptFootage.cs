using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Events;

/// <summary>
/// The footage the box's events protect, as the media link sends it: the rows of the log, and which of them keep their footage.
/// Before the camera alarms conversion (F8 item 7) an event keeps it when it counted in <c>events.counted</c> (as taken when it was retired);
/// after it, when a keep-footage rule's filter passed it (its kept verdict), and an event from before the conversion as it counted then.
/// </summary>
public static class KeptFootage
{
    /// <summary>The protected set over the stored cameras, at <paramref name="now"/>.</summary>
    public static EventFootageSet Build(EventStore events, StoredSettings settings, IReadOnlyCollection<string> stored, CountedLists lists, EventRules? rules,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(lists);

        // The oldest end any camera's window reaches; none when a camera has no bound.
        DateTimeOffset? endedSince = null;
        foreach (string id in stored)
        {
            if (EventFootage.OldestEnd(settings.Resolve(id).Settings, now) is not { } oldest)
            {
                endedSince = null;
                break;
            }

            endedSince = endedSince is { } earlier && earlier < oldest ? earlier : oldest;
        }

        // Only the sources and kinds some stored camera counted are read, and after the conversion the events a rule keeps.
        var counted = new HashSet<(string Source, string? Kind)>();
        foreach (string id in stored)
        {
            foreach (CountedEvent entry in lists.For(id))
            {
                counted.Add((EventSourceNames.Name(entry.Source), entry.Kind));
            }
        }

        // A source counted with every kind takes in its single kinds.
        counted.RemoveWhere(pair => pair.Kind is not null && counted.Contains((pair.Source, null)));
        DateTimeOffset? converted = rules?.Alarms.ConvertedAt;
        IReadOnlyList<EventFootageRow> rows = stored.Count == 0 ? []
            : events.FootageRows(endedSince, counted, withIds: converted is not null || rules?.Path == RulePath.FilterRules, keptToo: converted is not null);
        if (rules is not null)
        {
            rows = rules.Keeping(rows);
        }

        // After the conversion a row's alert flag is its kept verdict (Keeping): what keeps its footage, as a keep-footage rule says.
        bool Keeps(EventFootageRow row) => converted is { } at && row.Start >= at ? row.Alert : lists.Counts(row.CameraId, row.Source, row.Kind);
        HashSet<string> cameras = [.. stored];
        return EventFootage.Protect(rows, id => settings.Resolve(id).Settings, cameras, now, keeps: Keeps);
    }
}
