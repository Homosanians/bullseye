using System.Globalization;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>What a zone does (1d D9). A kind added later is one more value.</summary>
public enum ZoneKind
{
    /// <summary>An object of one of the zone's labels in it alerts, in the hours of its schedule.</summary>
    Alert,

    /// <summary>An object is left out while its ground point is in it; it is still tracked.</summary>
    Exclude,

    /// <summary>The box's motion detection ignores it.</summary>
    MotionMask,
}

/// <summary>A corner of a zone, as fractions of the sub-stream picture from its top left: 0 to 1 each way.</summary>
public readonly record struct ZonePoint(double X, double Y);

/// <summary>
/// A zone as it is kept: checked by <see cref="ZoneRules"/>. <paramref name="Labels"/> is empty unless the zone alerts,
/// <paramref name="Schedule"/> null means always, and <paramref name="MinBoxHeight"/> is percent of the frame height (D27), null for
/// the camera's <c>detection.min_box_height</c>. <paramref name="Color"/> names a colour token of the design system.
/// </summary>
public sealed record Zone(
    string Id,
    string Name,
    ZoneKind Kind,
    IReadOnlyList<ZonePoint> Points,
    IReadOnlyList<string> Labels,
    WeekSchedule? Schedule,
    double? MinBoxHeight,
    string Color);

/// <summary>A zone as a client sent it: anything may be missing or wrong. <see cref="ZoneRules.Check"/> makes a <see cref="Zone"/> of it.</summary>
public sealed record ZoneDraft(
    string? Id,
    string? Name,
    string? Kind,
    IReadOnlyList<ZonePoint?>? Points,
    IReadOnlyList<string?>? Labels,
    IReadOnlyList<string?>? Schedule,
    double? MinBoxHeight,
    string? Color);

/// <summary>One thing wrong with a list of zones: where (<c>zones[2].points[5]</c>), and what, in plain words that never repeat what was sent.</summary>
public sealed record ZoneProblem(string Path, string Message);

/// <summary>The zones made of a list of drafts, or the problems that stop it; never both.</summary>
public sealed record ZoneCheck(IReadOnlyList<Zone> Zones, IReadOnlyList<ZoneProblem> Problems);

/// <summary>
/// The rules of a camera's zones (1d D9; the plan's validation of <c>PUT devices/{id}/zones</c>): at most 16 zones, each with 3 to
/// 32 points within the picture; a name of 1 to 40 characters, one per camera whatever its case; labels and a schedule on an alert
/// zone only; a minimum size from 0 to 30 percent or none. Every problem is reported at once, each on the field it is about.
/// Everything the database refuses is refused here first, so a save never fails on a constraint.
/// </summary>
public static class ZoneRules
{
    public const int MaxZones = 16;
    public const int MinPoints = 3;
    public const int MaxPoints = 32;
    public const int MaxNameLength = 40;
    public const int MaxColorLength = 40;

    private const string ListPath = "zones";

    /// <summary>The names of the kinds as the API and the database write them.</summary>
    public static string NameOf(ZoneKind kind) => kind switch
    {
        ZoneKind.Alert => "alert",
        ZoneKind.Exclude => "exclude",
        ZoneKind.MotionMask => "motion_mask",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a zone kind."),
    };

    public static bool TryParseKind(string? name, out ZoneKind kind)
    {
        (bool known, kind) = name switch
        {
            "alert" => (true, ZoneKind.Alert),
            "exclude" => (true, ZoneKind.Exclude),
            "motion_mask" => (true, ZoneKind.MotionMask),
            _ => (false, ZoneKind.Alert),
        };
        return known;
    }

    /// <summary>
    /// Checks a whole list of a camera's zones, the list that replaces the one kept.
    /// </summary>
    /// <param name="drafts">The list as sent.</param>
    /// <param name="keptIds">The ids of the camera's zones as kept now. A draft keeps its id only when it is one of these, so that a
    /// zone keeps its id across edits and no list can take another camera's zone id.</param>
    /// <param name="newId">Makes the id of a zone that has none of its own yet.</param>
    public static ZoneCheck Check(IReadOnlyList<ZoneDraft?>? drafts, IReadOnlyCollection<string> keptIds, Func<string> newId)
    {
        ArgumentNullException.ThrowIfNull(keptIds);
        ArgumentNullException.ThrowIfNull(newId);
        var problems = new List<ZoneProblem>();
        if (drafts is null)
        {
            return new ZoneCheck([], [new ZoneProblem(ListPath, "The zones must be a list.")]);
        }

        if (drafts.Count > MaxZones)
        {
            problems.Add(new ZoneProblem(ListPath, Invariant($"A camera has at most {MaxZones} zones.")));
        }

        var zones = new List<Zone>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < drafts.Count; i++)
        {
            string path = Invariant($"{ListPath}[{i}]");
            if (drafts[i] is not { } draft)
            {
                problems.Add(new ZoneProblem(path, "The zone is empty."));
                continue;
            }

            int before = problems.Count;
            string name = draft.Name?.Trim() ?? string.Empty;
            if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
            {
                problems.Add(new ZoneProblem(path + ".name", Invariant($"A zone needs a name of 1 to {MaxNameLength} characters.")));
            }
            else if (!names.Add(name))
            {
                problems.Add(new ZoneProblem(path + ".name", "Another zone of this camera has this name."));
            }

            bool known = TryParseKind(draft.Kind, out ZoneKind kind);
            if (!known)
            {
                problems.Add(new ZoneProblem(path + ".kind", "Must be alert, exclude or motion_mask."));
            }

            IReadOnlyList<ZonePoint> points = Points(draft.Points, path, problems);
            IReadOnlyList<string> labels = Labels(draft.Labels, known && kind == ZoneKind.Alert, path, problems);
            WeekSchedule? schedule = Schedule(draft.Schedule, known && kind == ZoneKind.Alert, path, problems);

            // Written so that NaN, which fails every comparison, is a problem too.
            if (draft.MinBoxHeight is double height && !(height >= SettingLimits.MinBoxHeightPercent && height <= SettingLimits.MaxBoxHeightPercent))
            {
                problems.Add(new ZoneProblem(path + ".minBoxHeight", Invariant($"Must be a number from {SettingLimits.MinBoxHeightPercent} to {SettingLimits.MaxBoxHeightPercent} percent of the picture's height, or none for the camera's own.")));
            }

            if (draft.Color is not { Length: > 0 and <= MaxColorLength } color || !color.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-'))
            {
                problems.Add(new ZoneProblem(path + ".color", "Must be the name of a colour: lower-case letters, digits and dashes."));
            }

            if (problems.Count == before)
            {
                string id = draft.Id is { } given && keptIds.Contains(given) && ids.Add(given) ? given : Fresh(newId, ids);
                zones.Add(new Zone(id, name, kind, points, labels, schedule, draft.MinBoxHeight, draft.Color!));
            }
        }

        return problems.Count > 0 ? new ZoneCheck([], problems) : new ZoneCheck(zones, []);
    }

    private static string Fresh(Func<string> newId, HashSet<string> ids)
    {
        string id = newId();
        ids.Add(id);
        return id;
    }

    private static List<ZonePoint> Points(IReadOnlyList<ZonePoint?>? points, string path, List<ZoneProblem> problems)
    {
        var kept = new List<ZonePoint>();
        if (points is null || points.Count is < MinPoints or > MaxPoints)
        {
            problems.Add(new ZoneProblem(path + ".points", Invariant($"A zone has {MinPoints} to {MaxPoints} points.")));
        }

        for (int j = 0; j < (points?.Count ?? 0); j++)
        {
            // Written so that NaN, which fails every comparison, is a problem too.
            if (points![j] is { } point && point.X >= 0 && point.X <= 1 && point.Y >= 0 && point.Y <= 1)
            {
                kept.Add(point);
            }
            else
            {
                problems.Add(new ZoneProblem(Invariant($"{path}.points[{j}]"), "Must be within the picture: x and y from 0 to 1."));
            }
        }

        return kept;
    }

    private static List<string> Labels(IReadOnlyList<string?>? labels, bool alerts, string path, List<ZoneProblem> problems)
    {
        var kept = new List<string>();
        if (labels is not { Count: > 0 })
        {
            return kept;
        }

        if (!alerts)
        {
            problems.Add(new ZoneProblem(path + ".labels", "Only an alert zone has labels."));
            return kept;
        }

        for (int j = 0; j < labels.Count; j++)
        {
            string? label = labels[j];
            if (!DetectorLabels.IsKnown(label))
            {
                problems.Add(new ZoneProblem(Invariant($"{path}.labels[{j}]"), $"Must be {DetectorLabels.Words}."));
            }
            else if (kept.Contains(label!))
            {
                problems.Add(new ZoneProblem(Invariant($"{path}.labels[{j}]"), "Each label may be listed once."));
            }
            else
            {
                kept.Add(label!);
            }
        }

        return kept;
    }

    private static WeekSchedule? Schedule(IReadOnlyList<string?>? days, bool alerts, string path, List<ZoneProblem> problems)
    {
        if (days is null)
        {
            return null;
        }

        if (!alerts)
        {
            problems.Add(new ZoneProblem(path + ".schedule", "Only an alert zone has a schedule."));
            return null;
        }

        if (!WeekSchedule.TryParse(days, out WeekSchedule? schedule))
        {
            problems.Add(new ZoneProblem(path + ".schedule", "Must be 7 days, Monday first, each of 24 hours written 0 or 1."));
        }

        return schedule;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
