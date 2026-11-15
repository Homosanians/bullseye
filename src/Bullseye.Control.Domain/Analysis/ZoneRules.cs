using System.Globalization;
using Bullseye.Control.Domain.Settings;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// What a zone does, named by what it does: zones are places, masks hide. A kind added later is one more value.
/// </summary>
public enum ZoneKind
{
    /// <summary>A named place: it tags the detections inside it, and filters refer to it. It notifies nobody by itself.</summary>
    Zone,

    /// <summary>An object of one of its labels (every label when it names none) is no detection while its ground point is in it; it is still tracked.</summary>
    ObjectMask,

    /// <summary>The box's motion detection ignores it.</summary>
    MotionMask,

    /// <summary>
    /// Blacked out wherever the picture is shown: live, playback, stills, crops and exports ("a privacy mask over everything"). Detection
    /// still sees what is under it: the spec masks at display, and inside the recording only later. It takes no labels, hours or size,
    /// and is never sent to the AI host.
    /// </summary>
    PrivacyMask,
}

/// <summary>A corner of a zone, as fractions of the sub-stream picture from its top left: 0 to 1 each way.</summary>
public readonly record struct ZonePoint(double X, double Y);

/// <summary>
/// A zone as it is kept: checked by <see cref="ZoneRules"/>. <paramref name="Labels"/> are an object mask's (empty: every label).
/// A <see cref="ZoneKind.Zone"/>'s <paramref name="Labels"/> and <paramref name="Schedule"/> are only ever those of an alert zone from
/// before a project decision, read by day one (<c>DayOneRules</c>) and never answered. <paramref name="Schedule"/> null means always, and <paramref name="MinBoxHeight"/> is percent of the frame height (D27), null for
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
/// The rules of a camera's zones (1d D9; the validation of <c>PUT devices/{id}/zones</c>): at most 16 zones and masks,
/// each with 3 to 24 points within the picture (hard limits against a denial of service by anyone with write rights); a name of 1 to
/// 40 characters, one per camera whatever its case; labels on an object mask only; a minimum size from 0 to 30 percent or none. A
/// zone carries no labels or schedule (they live on filters): an older client's are taken and dropped, as its kind names
/// <c>alert</c> and <c>exclude</c> are read as <c>zone</c> and <c>object_mask</c>. Every problem is reported at once, each on the field it is about.
/// Everything the database refuses is refused here first, so a save never fails on a constraint.
/// </summary>
public static class ZoneRules
{
    public const int MaxZones = 16;
    public const int MinPoints = 3;
    public const int MaxPoints = 24;
    public const int MaxNameLength = 40;
    public const int MaxColorLength = 40;

    private const string ListPath = "zones";

    /// <summary>The names of the kinds as the API and the database write them.</summary>
    public static string NameOf(ZoneKind kind) => kind switch
    {
        ZoneKind.Zone => "zone",
        ZoneKind.ObjectMask => "object_mask",
        ZoneKind.MotionMask => "motion_mask",
        ZoneKind.PrivacyMask => "privacy_mask",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a zone kind."),
    };

    /// <summary>Reads a kind's name. The names from before a project decision are still read, as the kinds they became: <c>alert</c> a zone, <c>exclude</c> an object mask.</summary>
    public static bool TryParseKind(string? name, out ZoneKind kind)
    {
        (bool known, kind) = name switch
        {
            "zone" or "alert" => (true, ZoneKind.Zone),
            "object_mask" or "exclude" => (true, ZoneKind.ObjectMask),
            "motion_mask" => (true, ZoneKind.MotionMask),
            "privacy_mask" => (true, ZoneKind.PrivacyMask),
            _ => (false, ZoneKind.Zone),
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
            problems.Add(new ZoneProblem(ListPath, Invariant($"A camera has at most {MaxZones} zones and masks together.")));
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
                problems.Add(new ZoneProblem(path + ".kind", "Must be zone, object_mask, motion_mask or privacy_mask."));
            }

            IReadOnlyList<ZonePoint> points = Points(draft.Points, path, problems);
            // A zone's labels and schedule can only be an older client's, an alert zone's: taken, and dropped.
            bool place = known && kind == ZoneKind.Zone;
            IReadOnlyList<string> labels = place ? [] : Labels(draft.Labels, known && kind == ZoneKind.ObjectMask, path, problems);
            WeekSchedule? schedule = place ? null : Schedule(draft.Schedule, path, problems);

            if (known && kind == ZoneKind.PrivacyMask && draft.MinBoxHeight is not null)
            {
                problems.Add(new ZoneProblem(path + ".minBoxHeight", "A privacy mask has no minimum size."));
            }

            // Written so that NaN, which fails every comparison, is a problem too.
            else if (draft.MinBoxHeight is double height && !(height >= SettingLimits.MinBoxHeightPercent && height <= SettingLimits.MaxBoxHeightPercent))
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

    /// <summary>
    /// A shape of more than <paramref name="most"/> corners with that many, keeping it as closely as it can (a zone from
    /// before the 24-point limit is simplified, not refused): the corner whose triangle with its two neighbours is smallest goes first,
    /// again and again (Visvalingam). The corners kept stay in their order. A shape within the limit is given back as it is.
    /// </summary>
    public static IReadOnlyList<ZonePoint> Simplify(IReadOnlyList<ZonePoint> points, int most = MaxPoints)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentOutOfRangeException.ThrowIfLessThan(most, MinPoints);
        var kept = new List<ZonePoint>(points);
        while (kept.Count > most)
        {
            int smallest = 0;
            double least = double.MaxValue;
            for (int i = 0; i < kept.Count; i++)
            {
                ZonePoint before = kept[(i + kept.Count - 1) % kept.Count];
                ZonePoint here = kept[i];
                ZonePoint after = kept[(i + 1) % kept.Count];
                double area = Math.Abs(((here.X - before.X) * (after.Y - before.Y)) - ((after.X - before.X) * (here.Y - before.Y)));
                if (area < least)
                {
                    least = area;
                    smallest = i;
                }
            }

            kept.RemoveAt(smallest);
        }

        return kept;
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
            problems.Add(new ZoneProblem(path + ".points", Invariant($"A zone or mask has {MinPoints} to {MaxPoints} points.")));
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

    private static List<string> Labels(IReadOnlyList<string?>? labels, bool masksObjects, string path, List<ZoneProblem> problems)
    {
        var kept = new List<string>();
        if (labels is not { Count: > 0 })
        {
            return kept;
        }

        if (!masksObjects)
        {
            problems.Add(new ZoneProblem(path + ".labels", "Only an object mask has labels."));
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

    /// <summary>A mask has no schedule: none, as every client sends for one, is the only value taken.</summary>
    private static WeekSchedule? Schedule(IReadOnlyList<string?>? days, string path, List<ZoneProblem> problems)
    {
        if (days is not null)
        {
            problems.Add(new ZoneProblem(path + ".schedule", "A mask has no schedule."));
        }

        return null;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
