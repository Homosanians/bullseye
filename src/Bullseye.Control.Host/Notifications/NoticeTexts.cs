using System.Globalization;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using AlertRule = Bullseye.Control.Domain.Analysis.AlertRule;

namespace Bullseye.Control.Host.Notifications;

/// <summary>
/// The words of a notice, in plain language with the camera's display name. Times are in the box's time zone and clock
/// format (<c>time.zone</c>, <c>time.clock_format</c>), never the machine's. A text never holds an address, a login or a
/// topic string.
/// </summary>
public static class NoticeTexts
{
    /// <summary>The in-app route of the test notice: Preferences, where a person's devices and channels are.</summary>
    public const string TestPath = "#/preferences";

    /// <summary>
    /// The in-app route of an event's preview (<c>eventHref</c> in the web app): the Events page with that event playing. A camera event's,
    /// a detector alert's and a list match's notice open it; a notice about a camera or the box as a whole opens that place instead.
    /// </summary>
    public static string EventPath(string eventId)
    {
        ArgumentNullException.ThrowIfNull(eventId);
        return $"#/events?event={Uri.EscapeDataString(eventId)}";
    }

    /// <summary>The name of an event phase as the delivery log keeps it.</summary>
    public static string PhaseName(EventPhase phase) => phase.ToString().ToLowerInvariant();

    /// <summary>The notice for a trigger of <paramref name="change"/>.</summary>
    /// <param name="trigger">One of <see cref="NotificationTriggers"/>.</param>
    /// <param name="e">The event, as it is now.</param>
    /// <param name="phase">The phase that gave the trigger.</param>
    /// <param name="cameraName">The camera's display name; ignored for a trigger about the whole box.</param>
    /// <param name="zone">The box's time zone.</param>
    /// <param name="clock">The box's clock format.</param>
    /// <param name="folded">How many notices of the same kind were held back since the last; above 0 adds "(and N more)" to the title.</param>
    /// <param name="nameOf">A camera's display name by its id, for a notice that names several (cameras back together); the id when null.</param>
    public static Notice For(string trigger, BoxEvent e, EventPhase phase, string cameraName, TimeZoneInfo zone, ClockFormat clock, int folded, Func<string, string>? nameOf = null)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(cameraName);
        ArgumentNullException.ThrowIfNull(zone);
        DateTimeOffset end = e.EndUtc ?? e.StartUtc;
        string device = $"#/devices/{e.CameraId}";
        (string title, string body, string path, DateTimeOffset at) = trigger switch
        {
            NotificationTriggers.CameraOffline => ($"{cameraName} is offline", $"No video since {Clock(e.StartUtc, zone, clock)}.", device, e.StartUtc),
            NotificationTriggers.CameraStreamDown when e.Severity == EventSeverity.Error => (
                $"{cameraName} is not recording", $"The {RoleOf(e)} stream sends no video; the other stream still does.", device, e.StartUtc),
            NotificationTriggers.CameraStreamDown => (
                $"{cameraName}: the {RoleWords(e)} stream is down", $"No video from it since {Clock(e.StartUtc, zone, clock)}.", device, e.StartUtc),
            NotificationTriggers.RecordingDegraded => (
                $"{cameraName}: recording low quality only",
                $"The main stream {(e.Data.GetValueOrDefault(HealthData.Dropping) == "true" ? "keeps dropping" : "sends no video")}; the sub stream is recorded.",
                device,
                e.StartUtc),
            NotificationTriggers.CameraStreamFlapping => ($"{cameraName}: the {RoleWords(e)} stream keeps dropping", Drops(e), device, e.StartUtc),
            NotificationTriggers.RecordingGaps => (
                $"{cameraName}: recording has gaps",
                string.Create(CultureInfo.InvariantCulture, $"{Seconds(e, HealthData.LostSeconds) / 60} min missing in the last hour."),
                device,
                e.StartUtc),
            NotificationTriggers.CamerasDownTogether => (
                GroupTitle(MembersOf(e), nameOf, "lost their streams at once", "lost its stream"),
                "The network between the server and the cameras is the likely cause.",
                "#/system",
                e.StartUtc),
            NotificationTriggers.CameraOnline or NotificationTriggers.RecordingDegradedEnded or NotificationTriggers.RecordingGapsEnded
                or NotificationTriggers.CameraStreamDownEnded when trigger != NotificationTriggers.CameraStreamDownEnded || e.Severity == EventSeverity.Error => (
                $"{cameraName} is recording again", Recovery(e, end), device, end),
            NotificationTriggers.CameraStreamDownEnded or NotificationTriggers.CameraStreamFlappingEnded => (
                $"{cameraName}: the {RoleWords(e)} stream is back", Recovery(e, end), device, end),
            NotificationTriggers.CamerasDownTogetherEnded => (
                GroupTitle(BackOf(e), nameOf, "are back", "is back"), MembersLost(e, nameOf), "#/system", end),
            NotificationTriggers.RecorderUnreachable => ("The recorder is not answering", $"Since {Clock(e.StartUtc, zone, clock)}. Recording may still be running.", "#/live", e.StartUtc),
            NotificationTriggers.StorageProblem => ("Storage needs attention", e.Message, "#/settings/storage", e.StartUtc),
            NotificationTriggers.ModeChanged => ("Mode changed", e.Message, "#/live", e.StartUtc),
            NotificationTriggers.UpdateEnded => (UpdateEndedTitle(e), e.Message, "#/settings/system", e.StartUtc),
            NotificationTriggers.AccessTokenExpiring => ("An access token expires soon", e.Message, "#/settings/api", e.StartUtc),
            NotificationTriggers.BullseyeOffline => ("Bullseye was down", $"{Clock(e.StartUtc, zone, clock)}–{Clock(end, zone, clock)}: {OutageWhy(e)}.", "#/live", end),
            _ when NotificationTriggers.IsDetectorAlert(trigger) => DetectorAlert(trigger, e, cameraName, zone, clock),
            _ when NotificationTriggers.IsCameraEvent(trigger) => CameraEvent(trigger, e, cameraName, zone, clock),
            _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
        };

        if (folded > 0)
        {
            title += string.Create(CultureInfo.InvariantCulture, $" (and {folded} more)");
        }

        var notice = new Notice(e.Id, NoticeTexts.PhaseName(phase), trigger, e.CameraId, title, body, path, at);
        return NotificationTriggers.IsDetectorAlert(trigger) ? notice with { Alert = AlertOf(trigger, e, cameraName) } : notice;
    }

    /// <summary>The address of an object's best frame, relative to the app, as the web app asks for it (<c>GET objects/{id}/best-frame</c>).</summary>
    public static string BestFramePath(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        return $"api/v1/objects/{Uri.EscapeDataString(objectId)}/best-frame";
    }

    /// <summary>
    /// The notice of our detector's alert with its picture: the best frame of the object that alerted, which the device fetches with the
    /// user's session (the route checks playback on the camera). None when the event names no object.
    /// </summary>
    public static Notice WithBestFrame(Notice notice, BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(e);
        return notice with { Image = e.Data.TryGetValue(AlertData.ObjectId, out string? id) && id.Length > 0 ? BestFramePath(id) : null };
    }

    // "Person at the Gate": the label and the zone's name, the camera and the time of the entry in the body. The whole frame of a camera away
    // from home names no zone, nor does that of a camera with no alert zone yet, which was never away.
    // An alert rule's push names what its own match found: "Person at the Gate, Dune"; a critical rule's is marked so.
    private static (string Title, string Body, string Path, DateTimeOffset At) DetectorAlert(string trigger, BoxEvent e, string cameraName, TimeZoneInfo zone, ClockFormat clock)
    {
        if (!NotificationTriggers.IsAlertRule(trigger) || !e.Data.TryGetValue(AlertData.RuleTrigger, out string? how))
        {
            return DetectorAlert(e, cameraName, zone, clock);
        }

        DateTimeOffset at = e.Data.TryGetValue(AlertData.RuleAt, out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset when)
            ? when
            : e.StartUtc;
        string label = Capitalised(e.Kind);
        string critical = AlertData.IsCritical(e.Data) ? "Critical: " : string.Empty;
        string zones = e.Data.GetValueOrDefault(AlertData.RuleZoneNames) ?? string.Empty;
        (string title, string body) = how switch
        {
            MatchTriggers.WholeFrame => ($"{label} seen", $"{cameraName}, {Clock(at, zone, clock)}, while the camera was away from its home view."),
            _ when zones.Length == 0 => ($"{label} seen", $"{cameraName}, {Clock(at, zone, clock)}."),
            _ => ($"{label} at {zones}", $"{cameraName}, {Clock(at, zone, clock)}."),
        };
        return (critical + title, body, EventPath(e.Id), at);
    }

    private static (string Title, string Body, string Path, DateTimeOffset At) DetectorAlert(BoxEvent e, string cameraName, TimeZoneInfo zone, ClockFormat clock)
    {
        DateTimeOffset at = AlertAt(e);
        // The detector's labels are plain words already (person, vehicle, animal).
        string label = Capitalised(e.Kind);
        string zoneName = e.Data.GetValueOrDefault(AlertData.ZoneName) ?? string.Empty;
        if (e.Data.GetValueOrDefault(AlertData.NoAlertZone) == "true")
        {
            return ($"{label} seen", $"{cameraName}, {Clock(at, zone, clock)}.", EventPath(e.Id), at);
        }

        return e.Data.GetValueOrDefault(AlertData.Zone) == AlertRule.WholeFrame || zoneName.Length == 0
            ? ($"{label} seen", $"{cameraName}, {Clock(at, zone, clock)}, while the camera was away from its home view.", EventPath(e.Id), at)
            : ($"{label} at {zoneName}", $"{cameraName}, {Clock(at, zone, clock)}.", EventPath(e.Id), at);
    }

    private static AlertFacts AlertOf(string trigger, BoxEvent e, string cameraName) =>
        NotificationTriggers.IsAlertRule(trigger) && e.Data.TryGetValue(AlertData.RuleZoneNames, out string? zones)
            ? new(cameraName, e.Kind, zones)
            : new(cameraName, e.Kind, e.Data.GetValueOrDefault(AlertData.Zone) == AlertRule.WholeFrame ? string.Empty : e.Data.GetValueOrDefault(AlertData.ZoneName) ?? string.Empty);

    private static DateTimeOffset AlertAt(BoxEvent e) =>
        e.Data.TryGetValue(AlertData.At, out string? text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset at) ? at : e.StartUtc;

    // A health problem's stream: "main" or "sub" as the pass noted it; main when it named none.
    private static string RoleOf(BoxEvent e) => e.Data.GetValueOrDefault(HealthData.Role) is "sub" ? "sub" : "main";

    // A stream that only feeds detection is "detection"; any other is its role.
    // An automatic update's outcome: versions only, never a name or an address.
    private static string UpdateEndedTitle(BoxEvent e) => e.Data.GetValueOrDefault(UpdateData.Outcome) switch
    {
        "updated" => "Bullseye was updated automatically",
        "rolled-back" => "An automatic update was rolled back",
        _ => "An automatic update failed",
    };

    private static string RoleWords(BoxEvent e) => e.Data.GetValueOrDefault(HealthData.DetectionOnly) == "true" ? "detection" : RoleOf(e);

    private static long Seconds(BoxEvent e, string name) =>
        long.TryParse(e.Data.GetValueOrDefault(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long seconds) && seconds > 0 ? seconds : 0;

    private static string Drops(BoxEvent e)
    {
        long drops = Seconds(e, HealthData.Drops);
        long window = Seconds(e, HealthData.FlapWindow);
        return drops > 0 && window > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{drops} drops in the last {Duration(TimeSpan.FromSeconds(window))}.")
            : "Its connection keeps dropping.";
    }

    // "The problem lasted 1 h 37 min, 1 h 28 min of main-stream footage lost." and how many times it dropped when it came back more than once.
    private static string Recovery(BoxEvent e, DateTimeOffset end)
    {
        long lost = Seconds(e, HealthData.LostSeconds);
        string stream = e.Data.GetValueOrDefault(HealthData.Recorded) ?? e.Data.GetValueOrDefault(HealthData.Role) ?? "main";
        string words = lost > 0
            ? $"The problem lasted {Duration(end - e.StartUtc)}, {Duration(TimeSpan.FromSeconds(lost))} of {stream}-stream footage lost."
            : $"The problem lasted {Duration(end - e.StartUtc)}, no footage lost.";
        long count = Seconds(e, HealthData.Count);
        return count > 1 ? words + string.Create(CultureInfo.InvariantCulture, $" It dropped {count} times.") : words;
    }

    // "3 cameras lost their streams at once"; one camera (all of a group a viewer may see) by its name: "Gate lost its stream". The end
    // counts and names only the cameras that came back (member_lost); one still down was told on its own.
    private static string GroupTitle(List<string> members, Func<string, string>? nameOf, string many, string one)
    {
        return members.Count == 1
            ? $"{nameOf?.Invoke(members[0]) ?? members[0]} {one}"
            : string.Create(CultureInfo.InvariantCulture, $"{members.Count} cameras {many}");
    }

    /// <summary>The cameras a group's end says are back: those of <see cref="HealthData.MemberLost"/>.</summary>
    public static List<string> BackOf(BoxEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return [.. (e.Data.GetValueOrDefault(HealthData.MemberLost) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.LastIndexOf(':') is var colon and > 0 ? item[..colon] : item)];
    }

    private static List<string> MembersOf(BoxEvent e) =>
        [.. (e.Data.GetValueOrDefault(HealthData.Members) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    // "Gate lost 1 h 28 min, Yard lost 4 min.", read from member_lost ("id:seconds", comma-separated).
    private static string MembersLost(BoxEvent e, Func<string, string>? nameOf)
    {
        var parts = new List<string>();
        foreach (string item in (e.Data.GetValueOrDefault(HealthData.MemberLost) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = item.LastIndexOf(':');
            string id = colon > 0 ? item[..colon] : item;
            long seconds = colon > 0 && long.TryParse(item[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) ? parsed : 0;
            string name = nameOf?.Invoke(id) ?? id;
            parts.Add(seconds > 0 ? $"{name} lost {Duration(TimeSpan.FromSeconds(seconds))}" : $"{name} lost nothing");
        }

        return parts.Count > 0 ? string.Join(", ", parts) + "." : "Their streams are back.";
    }

    private static string Capitalised(string words) => words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words[1..];

    // Why Bullseye was down, in words; an unknown or missing reason is not taken for a harmless one.
    private static string OutageWhy(BoxEvent e) => e.Data.GetValueOrDefault(OutageData.Reason) switch
    {
        OutageData.Stopped => "stopped",
        OutageData.Updated => "updated",
        OutageData.LostPower => "lost power",
        _ => "stopped unexpectedly",
    };

    /// <summary>
    /// The address of a camera's still at a moment, relative to the app, as the web app asks for it
    /// (<c>footageStillUrl</c>): the sub stream's JPEG of the keyframe at or before <paramref name="atMs"/>.
    /// </summary>
    public static string StillPath(string cameraId, long atMs)
    {
        ArgumentNullException.ThrowIfNull(cameraId);
        return string.Create(CultureInfo.InvariantCulture, $"api/v1/devices/{Uri.EscapeDataString(cameraId)}/footage/still?at={atMs}&stream=sub");
    }

    /// <summary>
    /// The notice of a camera event with its picture: the still at <see cref="StillMoment.Of(DateTimeOffset, DateTimeOffset?)"/>,
    /// the same moment the app's results and timeline show. When the still is not ready yet (<paramref name="stillReady"/>
    /// false: the segment that holds the moment is still being written) the notice goes without a picture and is never held
    /// back for one; an event about no camera has none either.
    /// </summary>
    public static Notice WithStill(Notice notice, BoxEvent e, bool stillReady)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(e);
        if (!stillReady || e.CameraId is null)
        {
            return notice with { Image = null };
        }

        return notice with { Image = StillPath(e.CameraId, StillMoment.Of(e.StartUtc, e.EndUtc)) };
    }

    // The words of a camera event: its start, by the box's clock (the event's time is already corrected by the camera's offset).
    private static (string Title, string Body, string Path, DateTimeOffset At) CameraEvent(string trigger, BoxEvent e, string cameraName, TimeZoneInfo zone, ClockFormat clock)
    {
        string at = $"At {Clock(e.StartUtc, zone, clock)}.";
        string kind = trigger[(trigger.IndexOf('.', StringComparison.Ordinal) + 1)..];
        (string what, string body) = kind switch
        {
            CameraEventKinds.Motion => ("motion", at),
            CameraEventKinds.Tamper => ("tamper", $"{at} The camera says it was covered, moved or blurred."),
            CameraEventKinds.AudioAlarm => ("loud sound", at),
            CameraEventKinds.IoInput => ("input", $"{at} A wired input changed."),
            CameraEventKinds.Face => ("face", at),
            CameraEventKinds.Plate => ("licence plate", at),
            CameraEventKinds.LineCross => ("line crossed", at),
            CameraEventKinds.Intrusion => ("someone in a protected area", at),
            _ => (kind, at),
        };
        return ($"{cameraName}: {what}", body, EventPath(e.Id), e.StartUtc);
    }

    /// <summary>
    /// The notice of a list match: "QX7KZ93 on Banned" with the camera, the time and how sure the read was in the body. A match
    /// whose reads have no text names its identity ("Person A on Staff"), and its body ends in the method, its number
    /// as a whole percent, rounded down, and its word ("face 82%, likely"; a plate's "82% sure", both by WholePercent); one with neither says "A match on Banned". Its picture is the read's crop, an address the device fetches with the user's
    /// session (the read's route checks recordings on the camera), never the picture itself.
    /// </summary>
    /// <param name="crop">The crop's address relative to the app; null for none.</param>
    public static Notice ListMatch(string trigger, BoxEvent e, EventPhase phase, string listName, string cameraName, TimeZoneInfo zone, ClockFormat clock, string? crop)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(listName);
        ArgumentNullException.ThrowIfNull(cameraName);
        ArgumentNullException.ThrowIfNull(zone);
        string? name = e.Data.GetValueOrDefault(Domain.Filters.ListMatchCondition.NameKey) is { Length: > 0 } named ? named : null;
        string text = e.Data.GetValueOrDefault(Tier2.EnrichmentIngest.TextData) is { Length: > 0 } read ? read : name ?? "A match";
        bool known = double.TryParse(e.Data.GetValueOrDefault(Tier2.EnrichmentIngest.ConfidenceData), NumberStyles.Float, CultureInfo.InvariantCulture, out double confidence);
        string sure;
        if (e.Data.GetValueOrDefault(Domain.Filters.ListMatchCondition.MethodKey) is { Length: > 0 } method)
        {
            // An identity claim (the fusion rule): its method, its number and its word; never a number without its word.
            string? word = e.Data.GetValueOrDefault(Domain.Filters.ListMatchCondition.WordKey) is { Length: > 0 } said ? said : null;
            sure = known && word is not null
                ? $", {method} {Domain.Localization.WholePercent.Of(confidence)}, {word}"
                : $", {method}";
        }
        else
        {
            sure = known ? $", {Domain.Localization.WholePercent.Of(confidence)} sure" : string.Empty;
        }

        return new Notice(e.Id, PhaseName(phase), trigger, e.CameraId, $"{text} on {listName}", $"{cameraName}, {Clock(e.StartUtc, zone, clock)}{sure}.",
            EventPath(e.Id), e.StartUtc)
        {
            Image = crop,
        };
    }

    /// <summary>
    /// The notice of a filter that holds a face condition. To a recipient who may see the face
    /// (<paramref name="mayReadFace"/>: the faces access and the camera's recordings), a face that named someone is "Person A, Door" with the
    /// time, the method, its whole percent and its word, and its crop; a face that named no one "Unknown face, Door". To anyone else, and for
    /// any event that is no face, the filter's name and the camera, never a name nor a face's picture.
    /// </summary>
    /// <param name="crop">The face's crop address, relative to the app; given to a recipient who may see the face only.</param>
    public static Notice FaceFilter(Notice notice, BoxEvent e, string filterName, string cameraName, TimeZoneInfo zone, ClockFormat clock, bool mayReadFace, string? crop)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(filterName);
        ArgumentNullException.ThrowIfNull(cameraName);
        string at = Clock(e.StartUtc, zone, clock);
        bool named = e.Data.GetValueOrDefault(Domain.Filters.IdentityMatchCondition.DataKey) is { Length: > 0 }
            && e.Data.GetValueOrDefault(Domain.Filters.ListMatchCondition.WordKey) is { Length: > 0 };
        bool unknown = e.Data.GetValueOrDefault(Domain.Filters.UnknownFaceCondition.DataKey) == "true";
        if (mayReadFace && named && e.Data.GetValueOrDefault(Domain.Filters.ListMatchCondition.NameKey) is { Length: > 0 } name)
        {
            string word = e.Data[Domain.Filters.ListMatchCondition.WordKey];
            string method = e.Data.GetValueOrDefault(Domain.Filters.ListMatchCondition.MethodKey) is { Length: > 0 } how ? how : "face";
            string sure = double.TryParse(e.Data.GetValueOrDefault(Tier2.EnrichmentIngest.ConfidenceData), NumberStyles.Float, CultureInfo.InvariantCulture, out double confidence)
                ? $", {method} {Domain.Localization.WholePercent.Of(confidence)}, {word}"
                : $", {method}, {word}";
            return notice with { Title = $"{name}, {cameraName}", Body = $"At {at}{sure}.", Image = crop };
        }

        if (mayReadFace && unknown)
        {
            return notice with { Title = $"Unknown face, {cameraName}", Body = $"At {at}.", Image = crop };
        }

        return notice with { Title = filterName, Body = cameraName.Length > 0 ? $"{cameraName}, {at}." : $"At {at}.", Image = null };
    }

    /// <summary>The notice with "(and N more)" added to its title when <paramref name="folded"/> is above 0.</summary>
    public static Notice WithFolded(Notice notice, int folded)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return folded > 0 ? notice with { Title = notice.Title + string.Create(CultureInfo.InvariantCulture, $" (and {folded} more)") } : notice;
    }

    /// <summary>
    /// The notice with what was held since the last push about its camera. With nothing held by the break it is <see cref="WithFolded"/>;
    /// otherwise one number, the notices of its own trigger and those of every other the break held: "(and 3 more on Dune)".
    /// </summary>
    public static Notice WithHeld(Notice notice, int folded, int heldInBreak, string cameraName)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(cameraName);
        if (heldInBreak <= 0)
        {
            return WithFolded(notice, folded);
        }

        int held = Math.Max(0, folded) + heldInBreak;
        return notice with { Title = notice.Title + string.Create(CultureInfo.InvariantCulture, $" (and {held} more on {cameraName})") };
    }

    /// <summary>The one notice sent in place of the rest once a user has had <paramref name="limit"/> in an hour.</summary>
    public static Notice Summary(DateTimeOffset now, int limit) =>
        new("summary", "summary", "summary", null, "More notifications waiting", string.Create(CultureInfo.InvariantCulture, $"More than {limit} notifications in an hour. The rest are held back; open Bullseye to see them."), "#/live", now);

    /// <summary>The notice the "send a test" button sends. It belongs to no event.</summary>
    public static Notice Test(DateTimeOffset now) =>
        new("test", "test", "test", null, "Test notification", "Notifications from Bullseye reach this device.", TestPath, now);

    /// <summary>
    /// The notice a subscription's "Send a test" sends (the Notifications tab): marked as a test in its title and its trigger, and about no
    /// event; <paramref name="filterName"/> null says it generally.
    /// </summary>
    public static Notice TestOf(string? filterName, DateTimeOffset now) =>
        new("test", "test", "test", null, filterName is null ? "Test notification" : $"Test: {filterName}",
            "A test of this notification. Its real notices reach you like this.", TestPath, now);

    /// <summary>A time of day: 24-hour (<c>13:05</c>) or 12-hour (<c>1:05 PM</c>), in the box's zone.</summary>
    public static string Clock(DateTimeOffset at, TimeZoneInfo zone, ClockFormat format)
    {
        ArgumentNullException.ThrowIfNull(zone);
        DateTime local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        return local.ToString(format == ClockFormat.H12 ? "h:mm tt" : "HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>"4 min" or "2 h 5 min"; whole minutes, rounded down, and "under 1 min" below one.</summary>
    public static string Duration(TimeSpan span)
    {
        long minutes = Math.Max(0, (long)span.TotalMinutes);
        if (minutes < 1)
        {
            return "under 1 min";
        }

        long hours = minutes / 60;
        long rest = minutes % 60;
        return hours == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{rest} min")
            : rest == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{hours} h")
                : string.Create(CultureInfo.InvariantCulture, $"{hours} h {rest} min");
    }
}
