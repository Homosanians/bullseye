using System.Globalization;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Health;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Events;

namespace Bullseye.Control.Host.Health;

/// <summary>
/// Cameras that go down together are one problem (<c>cameras_down_together</c>, about the box) and one notice, not one a camera: the network
/// between the box and the cameras is the likely cause.
/// <list type="bullet">
/// <item><b>Opening:</b> <see cref="HealthGroups.Threshold"/> cameras whose streams went silent within <c>health.group_window</c> of each other
/// (timed by their last frames on the monotonic clock, so a camera with a longer down delay still joins the cameras that dropped with it), and
/// still offline, open one group event (error, key <c>network</c>, <see cref="HealthData.Members"/> the cameras). Each member's offline is
/// noted with <see cref="HealthData.Group"/> and is not told on its own.</item>
/// <item><b>Joining:</b> a camera that goes down while the group is open joins it.</item>
/// <item><b>Ending:</b> once fewer than the threshold of its members are still offline, the group clears and a member still offline is told on
/// its own at once (<see cref="HealthData.AfterGroup"/>). It ends where it cleared once it stays clear for <c>health.merge_within</c>, noting
/// <see cref="HealthData.MemberLost"/> of the cameras that came back; down together again sooner with one of its own, it is the same group (count + 1).</item>
/// <item><b>Restarts:</b> no group opens within <see cref="SystemEventWatch.PlannedStartLimit"/> of this process starting, nor within the group
/// window after the media core came back or started a new lifetime. Only a stream that had a frame since then reports going down
/// (<see cref="CameraHealthPass"/>), so a deploy, whose streams all start a fresh delay, is never a group.</item>
/// </list>
/// The group's members are read from its event, so a group left open by a restart of this process still ends. Not safe from several threads:
/// <see cref="CameraHealthPass"/> calls it under its lock.
/// </summary>
public sealed class CameraGroups
{
    /// <summary>The key of the one open group.</summary>
    public const string Key = "network";

    private const string CameraKey = "camera";

    private readonly OpenEvents _events;
    private readonly TimeProvider _time;
    private readonly long _started;
    private readonly Dictionary<string, (long At, long Reported)> _downs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lost = new(StringComparer.Ordinal);
    private readonly HashSet<string> _toldAlone = new(StringComparer.Ordinal);
    private long? _restarted;
    private long? _groupOpened;
    private long? _groupCleared;
    private TimeSpan _window = TimeSpan.FromSeconds(60);

    public CameraGroups(OpenEvents events, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(time);
        _events = events;
        _time = time;
        _started = time.GetTimestamp();
    }

    /// <summary>A camera went offline, its streams silent since <paramref name="at"/>: the monotonic time of its last frame, not when the down was found.</summary>
    public void WentDown(string cameraId, long at)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        _downs[cameraId] = (at, _time.GetTimestamp());
    }

    /// <summary>The media core came back or started a new lifetime: what went down before is forgotten, and no group opens for a group window.</summary>
    public void Restart()
    {
        _restarted = _time.GetTimestamp();
        _downs.Clear();
    }

    /// <summary>
    /// True while a group could still form around the camera: its down was found less than a group window ago, and another camera went down
    /// within a group window of it, or it was in a group before (a second blip of the same network). A camera that drops alone, however often,
    /// is told as it would be without groups.
    /// </summary>
    /// <param name="cameraId">The camera.</param>
    /// <param name="wasGrouped">True when its problem was in a group before.</param>
    public bool MayGroup(string cameraId, bool wasGrouped)
    {
        // Inclusive, as grouping is: cameras exactly a group window apart are together.
        if (!_downs.TryGetValue(cameraId, out var down) || _time.GetElapsedTime(down.Reported) > _window)
        {
            return false;
        }

        long span = (long)(_window.TotalSeconds * _time.TimestampFrequency);
        return wasGrouped || _downs.Any(other => other.Key != cameraId && Math.Abs(other.Value.At - down.At) <= span);
    }

    /// <summary>
    /// The id of the group that holds now (open and not clear) and began within a group window of <paramref name="start"/>: a camera's
    /// problem that began then is the same blip. Null when none does, or the group is older: a problem hours into a long outage is its own.
    /// </summary>
    public string? HoldingAround(DateTimeOffset start) => _events.Find(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key) is { } open
        && open.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty).Length == 0 && (start - open.StartUtc).Duration() <= _window ? open.Id : null;

    /// <summary>True while the group of this id holds: open and not clear. A member down while it is clear is not the network any more, and is told on its own.</summary>
    public bool IsOpen(string groupId) => _events.Find(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key) is { } open && open.Id == groupId
        && open.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty).Length == 0;

    /// <summary>One pass, after every camera was judged: a group opens, takes in, or ends.</summary>
    /// <param name="now">The wall time of the pass.</param>
    /// <param name="expectedCameras">The cameras something is expected of (not set to record nothing).</param>
    /// <param name="global">The global settings: <c>health.group_count</c> and <c>health.group_window</c>.</param>
    public void Pass(DateTimeOffset now, int expectedCameras, EffectiveSettings global)
    {
        ArgumentNullException.ThrowIfNull(global);
        _window = global.GroupWindow;
        long stamp = _time.GetTimestamp();
        int threshold = HealthGroups.Threshold(global.GroupCount, expectedCameras);

        // Only a camera still offline counts; one that came back, or whose offline ended, is forgotten.
        foreach (string camera in _downs.Keys.Where(camera => !StillDown(camera)).ToList())
        {
            _downs.Remove(camera);
        }

        if (_events.Find(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key) is { } group
            && !Hold(group, now, stamp, threshold, global.MergeWithin))
        {
            return;
        }

        bool settling = _time.GetElapsedTime(_started, stamp) < SystemEventWatch.PlannedStartLimit
            || (_restarted is { } restarted && _time.GetElapsedTime(restarted, stamp) < _window);
        if (settling || _downs.Count < threshold)
        {
            return;
        }

        // The most cameras whose last frames lie within one group window of each other.
        var sorted = _downs.OrderBy(pair => pair.Value.At).ToList();
        long span = (long)(_window.TotalSeconds * _time.TimestampFrequency);
        List<KeyValuePair<string, (long At, long Reported)>> best = [];
        for (int first = 0; first < sorted.Count; first++)
        {
            var cluster = sorted.Skip(first).TakeWhile(pair => pair.Value.At - sorted[first].Value.At <= span).ToList();
            if (cluster.Count > best.Count)
            {
                best = cluster;
            }
        }

        if (best.Count < threshold)
        {
            return;
        }

        List<string> members = [.. best.Select(pair => pair.Key).Order(StringComparer.Ordinal)];
        DateTimeOffset startUtc = now - _time.GetElapsedTime(best[0].Value.At, stamp);
        BoxEvent opened = _events.Ensure(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, EventSeverity.Error,
            string.Create(CultureInfo.InvariantCulture, $"{members.Count} cameras lost their streams at once; the network between the server and the cameras is the likely cause."),
            startUtc,
            new Dictionary<string, string>(StringComparer.Ordinal) { [HealthData.Members] = string.Join(",", members), [HealthData.Count] = "1" });
        _groupOpened = stamp;
        foreach (string camera in members)
        {
            _events.Note(EventSources.System, SystemEventKinds.CameraOffline, camera, CameraKey, HealthData.Group, opened.Id);
        }
    }

    private static List<string> MembersOf(BoxEvent group) =>
        [.. (group.Data.GetValueOrDefault(HealthData.Members) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)];

    private static int CountOf(BoxEvent group) =>
        int.TryParse(group.Data.GetValueOrDefault(HealthData.Count), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ? count : 1;

    private static long LostOf(BoxEvent offline) =>
        long.TryParse(offline.Data.GetValueOrDefault(HealthData.LostSeconds), NumberStyles.Integer, CultureInfo.InvariantCulture, out long lost) ? lost : 0;

    private BoxEvent? OfflineOf(string camera) => _events.Find(EventSources.System, SystemEventKinds.CameraOffline, camera, CameraKey);

    private bool StillDown(string camera) => OfflineOf(camera) is { } offline && offline.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty).Length == 0;

    /// <summary>
    /// The group is open: cameras that went down since join it, and what each member lost is kept. Once too few are still down it clears: a
    /// member still down is told on its own at once, and the group ends where it cleared once it stays clear for <c>health.merge_within</c>,
    /// naming only the cameras that came back. Down together again sooner, with one of its own cameras among them, it is the same group once
    /// more (count + 1), so a network that keeps failing is one notice, as a camera that does is. Cameras that are none of its own are another
    /// outage: the clear group ends where it cleared, and they may make a group of their own.
    /// </summary>
    /// <returns>True when the group ended this pass and a new one may open.</returns>
    private bool Hold(BoxEvent group, DateTimeOffset now, long stamp, int threshold, TimeSpan mergeWithin)
    {
        List<string> members = MembersOf(group);
        bool cleared = group.Data.GetValueOrDefault(HealthData.ClearedAt, string.Empty).Length > 0;
        List<string> down = [.. members.Where(StillDown)];

        // A group found open at start takes any camera that goes down from then; one opened here, those that went down since it opened.
        List<string> joining = [.. _downs.Where(pair => !members.Contains(pair.Key, StringComparer.Ordinal) && pair.Value.Reported >= (_groupOpened ?? long.MinValue))
            .Select(pair => pair.Key).Order(StringComparer.Ordinal)];

        if (cleared && down.Count == 0 && joining.Count >= threshold)
        {
            // Down together, but none of them this group's: another outage. This one ends where it cleared; theirs may open now.
            End(group, members, now, stamp, mergeWithin, force: true);
            return true;
        }

        // While it is clear, a camera joins only with one of the group's own down and enough to make it down together again.
        if (cleared && (down.Count == 0 || down.Count + joining.Count < threshold))
        {
            joining = [];
        }

        if (joining.Count > 0)
        {
            members.AddRange(joining);
            down.AddRange(joining.Where(StillDown));
            if (cleared)
            {
                // They join only as it holds again: no longer clear before they are published as members.
                _events.Note(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, HealthData.ClearedAt, string.Empty);
            }

            // Published, so someone told of the group through a camera of theirs hears of it as their camera joins.
            _events.Mark(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HealthData.Members] = string.Join(",", members),
            });
            foreach (string camera in joining)
            {
                _events.Note(EventSources.System, SystemEventKinds.CameraOffline, camera, CameraKey, HealthData.Group, group.Id);
            }
        }

        foreach (string camera in members)
        {
            if (OfflineOf(camera) is { } offline && offline.Data.GetValueOrDefault(HealthData.Group) == group.Id)
            {
                _lost[camera] = LostOf(offline);
                if (offline.Data.ContainsKey(HealthData.Told))
                {
                    // Told on its own (still down as the group cleared, or before it formed): its own recovery says it is back.
                    _toldAlone.Add(camera);
                }
            }
        }

        if (down.Count >= threshold)
        {
            if (cleared)
            {
                // Down together again within the merge window: the same group, once more.
                _events.Note(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, HealthData.ClearedAt, string.Empty);
                _events.Mark(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [HealthData.Count] = (CountOf(group) + 1).ToString(CultureInfo.InvariantCulture),
                });
                _groupCleared = null;
            }

            return false;
        }

        if (!cleared)
        {
            _events.Note(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, HealthData.ClearedAt, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            _groupCleared = stamp;

            // Still offline as the group clears: not the network any more, so told on its own at once.
            foreach (string camera in down)
            {
                if (OfflineOf(camera) is { } offline && !offline.Data.ContainsKey(HealthData.Told))
                {
                    _events.Mark(EventSources.System, SystemEventKinds.CameraOffline, camera, CameraKey,
                        new Dictionary<string, string>(StringComparer.Ordinal) { [HealthData.Told] = HealthData.AfterGroup });
                }
            }

            return false;
        }

        return End(group, members, now, stamp, mergeWithin, force: false);
    }

    /// <summary>
    /// Ends the clear group where it cleared once it stayed clear for the merge window (or at once, <paramref name="force"/>), noting what each
    /// camera that came back lost: its end names only those.
    /// </summary>
    private bool End(BoxEvent group, List<string> members, DateTimeOffset now, long stamp, TimeSpan mergeWithin, bool force)
    {
        // When it cleared, on the monotonic clock; after a restart of this process, read back from the wall clock and held within the window.
        long clearedMs = long.TryParse(group.Data[HealthData.ClearedAt], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms) ? ms : now.ToUnixTimeMilliseconds();
        DateTimeOffset clearedUtc = DateTimeOffset.FromUnixTimeMilliseconds(clearedMs);
        if (_groupCleared is null)
        {
            TimeSpan ago = now - clearedUtc;
            ago = ago < TimeSpan.Zero ? TimeSpan.Zero : ago > mergeWithin ? mergeWithin : ago;
            _groupCleared = stamp - (long)(ago.TotalSeconds * _time.TimestampFrequency);
        }

        if (!force && _time.GetElapsedTime(_groupCleared.Value, stamp) < mergeWithin)
        {
            return false;
        }

        // Back: the cameras that came back and were never told on their own; one that was says it is back itself.
        IEnumerable<string> back = members.Where(camera => !StillDown(camera) && !_toldAlone.Contains(camera)
            && OfflineOf(camera)?.Data.ContainsKey(HealthData.Told) != true);
        _events.Note(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, HealthData.MemberLost,
            string.Join(",", back.Select(camera => string.Create(CultureInfo.InvariantCulture, $"{camera}:{_lost.GetValueOrDefault(camera)}"))));
        _events.Close(EventSources.System, SystemEventKinds.CamerasDownTogether, null, Key, clearedUtc);
        _groupOpened = null;
        _groupCleared = null;
        foreach (string camera in members)
        {
            _lost.Remove(camera);
            _toldAlone.Remove(camera);
            _downs.Remove(camera);
        }

        return true;
    }
}
