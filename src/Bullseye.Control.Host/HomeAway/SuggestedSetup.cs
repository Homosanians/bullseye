using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.HomeAway;

/// <summary>
/// Where the perimeter is, as the admin picked it in the dialog: cameras on their whole picture, and cameras in some of their zones only
/// (camera id to zone ids). The filter editor's own places (<c>web/src/filters/places.ts</c>), so the filter opens there as it was made.
/// </summary>
public sealed record SuggestedPlaces(IReadOnlyList<string> Whole, IReadOnlyDictionary<string, IReadOnlyList<string>> Zoned)
{
    /// <summary>True when nothing is picked: the perimeter is never guessed, so the setup asks for it.</summary>
    public bool IsEmpty => Whole.Count == 0 && Zoned.Count == 0;
}

/// <summary>
/// The suggested filters, in their order (Perimeter at night, Any person), and whether both were there already, so nothing was made.
/// <see cref="NeedsPlaces"/>: the perimeter was to be made and nothing was picked, so nothing was made.
/// </summary>
public sealed record SuggestedResult(IReadOnlyList<string> FilterIds, IReadOnlyList<Filter> Made, bool Already, bool NeedsPlaces = false);

/// <summary>
/// Set up as suggested (modes spec 2026-11-23, §4 card 3; the owner's O3): two ordinary public filters that an admin edits and deletes as any
/// other, never built in and never a hidden switch.
/// <list type="bullet">
/// <item>"Perimeter at night": Home, 22:00 to 07:00 every day, the places the admin picks (the perimeter is never guessed).</item>
/// <item>"Any person": Away, a person on any camera, and a <c>keep_footage</c> rule: event footage is kept as the camera's event retention
/// says. Away keeps more as event footage through this rule; retention itself never depends on the mode.</item>
/// </list>
/// The admin who ran it is subscribed to both, following their level. It runs only when asked. An earlier run is found by name and conditions,
/// never by a stored flag, so deleting the filters undoes it and lets it run again; a second run makes only what is missing.
/// </summary>
public static partial class SuggestedSetup
{
    public const string PerimeterName = "Perimeter at night";
    public const string AnyPersonName = "Any person";

    /// <summary>The label "Any person" matches.</summary>
    public const string Person = "person";

    /// <summary>The first and the last hour of the night, on the server's clock: 22:00 to 07:00.</summary>
    public const int NightStarts = 22;
    public const int NightEnds = 7;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    /// <summary>Every day from 22:00 to 07:00: the hours 22 and 23, and 0 to 6.</summary>
    public static WeekSchedule NightHours { get; } = MakeNight();

    private static WeekSchedule MakeNight()
    {
        string day = new([.. Enumerable.Range(0, WeekSchedule.HoursInDay).Select(hour => hour >= NightStarts || hour < NightEnds ? '1' : '0')]);
        return WeekSchedule.TryParse([.. Enumerable.Repeat(day, WeekSchedule.DaysInWeek)], out WeekSchedule? night)
            ? night
            : throw new InvalidOperationException("The night hours do not parse.");
    }

    /// <summary>
    /// "Perimeter at night"'s conditions: Home, the night, and the places as the filter editor writes them. Whole-picture cameras alone are one
    /// camera condition; once a camera has zones, one OR group: a group for the whole-picture cameras, and "this camera AND these zones" per
    /// zoned camera.
    /// </summary>
    public static FilterConditions Perimeter(SuggestedPlaces places)
    {
        ArgumentNullException.ThrowIfNull(places);
        FilterCondition where = places.Zoned.Count == 0
            ? new CameraCondition(Pick.Only([.. places.Whole]))
            : new AnyOfCondition(
            [
                .. places.Whole.Count == 0 ? [] : new[] { (IReadOnlyList<FilterCondition>)[new CameraCondition(Pick.Only([.. places.Whole]))] },
                .. places.Zoned.Select(zoned => (IReadOnlyList<FilterCondition>)
                [
                    new CameraCondition(Pick.Only(zoned.Key)),
                    new ZoneCondition(Pick.Only([.. zoned.Value.Select(ZonePick.ById)])),
                ]),
            ]);
        return new FilterConditions([new ModeCondition(Pick.Only(BuiltInModes.Home)), new TimeCondition(NightHours), where]);
    }

    /// <summary>"Any person"'s conditions: Away, and a person on any camera.</summary>
    public static FilterConditions AnyPerson() =>
        new([new ModeCondition(Pick.Only(BuiltInModes.Away)), new LabelCondition(Pick.Only(Person), null)]);

    /// <summary>
    /// The earlier run's filters among <paramref name="existing"/>: a public filter of the suggested name (or that name with a number, where it
    /// was taken) that still checks its mode alone and its night or its person. Its places, hours and rules are the admin's to change.
    /// </summary>
    public static (Filter? Perimeter, Filter? AnyPerson) Find(IReadOnlyList<Filter> existing)
    {
        ArgumentNullException.ThrowIfNull(existing);
        Filter[] suggested = [.. existing.Where(filter => filter is { Visibility: FilterVisibility.Public, BuiltIn: null, OwnerUserId: null, Conditions: not null })];
        return (
            suggested.FirstOrDefault(filter => Named(filter.Name, PerimeterName)
                && ChecksOnly(filter.Conditions!, BuiltInModes.Home)
                && filter.Conditions!.All.OfType<TimeCondition>().Any()),
            suggested.FirstOrDefault(filter => Named(filter.Name, AnyPersonName)
                && ChecksOnly(filter.Conditions!, BuiltInModes.Away)
                && filter.Conditions!.All.OfType<LabelCondition>().Any(label => label.Labels.Include.Contains(Person, StringComparer.Ordinal))));
    }

    private static bool ChecksOnly(FilterConditions conditions, string mode) =>
        conditions.All.OfType<ModeCondition>().Any(condition => condition.Modes.Include is [var only] && only == mode);

    /// <summary>The name, or the name with a number after it ("Any person (2)") as <see cref="FreeName"/> gives it.</summary>
    private static bool Named(string name, string suggested) =>
        string.Equals(name, suggested, StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith(suggested, StringComparison.OrdinalIgnoreCase) && Numbered().IsMatch(name[suggested.Length..]));

    [GeneratedRegex(@"^ \([0-9]+\)$")]
    private static partial Regex Numbered();

    /// <summary>
    /// Makes what is missing, in one transaction with the search for it, so two presses at once make nothing twice: each filter placed in every
    /// user's list, "Any person"'s <c>keep_footage</c> rule, and <paramref name="adminId"/>'s subscription to each filter made.
    /// </summary>
    public static SuggestedResult Run(ControlDatabase database, string adminId, SuggestedPlaces places, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(adminId);
        ArgumentNullException.ThrowIfNull(places);
        now = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        return database.Write((connection, transaction) =>
        {
            (Filter? perimeter, Filter? anyPerson) = Find(FilterStore.All(connection, transaction));
            if (perimeter is not null && anyPerson is not null)
            {
                return new SuggestedResult([perimeter.Id, anyPerson.Id], [], Already: true);
            }

            // The perimeter is never guessed: with nothing picked it is not made, and neither is the rest.
            if (perimeter is null && places.IsEmpty)
            {
                return new SuggestedResult([], [], Already: false, NeedsPlaces: true);
            }

            var made = new List<Filter>();
            perimeter ??= Make(connection, transaction, adminId, PerimeterName, Perimeter(places), keepsFootage: false, now, made);
            anyPerson ??= Make(connection, transaction, adminId, AnyPersonName, AnyPerson(), keepsFootage: true, now, made);
            return new SuggestedResult([perimeter.Id, anyPerson.Id], made, Already: false);
        });
    }

    private static Filter Make(
        SqliteConnection connection, SqliteTransaction transaction, string adminId, string name, FilterConditions conditions, bool keepsFootage, DateTimeOffset now,
        List<Filter> made)
    {
        var filter = new Filter(GlobalIds.New(now, Random), FreeName(connection, transaction, name), null, FilterVisibility.Public, null, conditions, 1, adminId, now, now);
        FilterStore.Insert(connection, transaction, filter);
        FilterStore.PlaceForEveryone(connection, transaction, filter.Id);
        if (keepsFootage)
        {
            FilterRuleStore.Insert(connection, transaction,
                new FilterRule(GlobalIds.New(now, Random), filter.Id, FilterRuleKinds.KeepFootage, new KeepFootageParams(), true, null, adminId, now, now));
        }

        // The admin's own subscription, as Notify me makes it: their level's channels in their Settings, at the filter's urgency.
        var subscription = new Subscription(GlobalIds.New(now, Random), adminId, filter.Id, [], NoticeLevel.Normal, null, null, SubscriptionSetBy.Self, null,
            SubscriptionPolicy.MayLeave, null)
        { FollowsLevel = true, Nudge = 0 };
        SubscriptionStore.Insert(connection, transaction, subscription, now);
        Notifications.SubscriptionSync.Matrix(connection, transaction, adminId, filter.Id);
        made.Add(filter);
        return filter;
    }

    /// <summary>The name, or with the first number after it no public filter has ("Any person (2)").</summary>
    private static string FreeName(SqliteConnection connection, SqliteTransaction transaction, string name)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM filters WHERE owner_user_id IS NULL AND lower(name) = lower($name);";
        SqliteParameter asked = command.Parameters.Add("$name", SqliteType.Text);
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name} ({n})");
            asked.Value = candidate;
            if (command.ExecuteScalar() is null)
            {
                return candidate;
            }
        }
    }

    /// <summary>
    /// Automatic autotrack per mode, only where the mode has no value yet: Home off, Away on. Every other value of the mode's layer stays. The
    /// modes whose layer changed, in that order.
    /// </summary>
    public static IReadOnlyList<string> SetAutotrack(ModeStore modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        var changed = new List<string>();
        foreach ((string mode, bool on) in new[] { (BuiltInModes.Home, false), (BuiltInModes.Away, true) })
        {
            SettingsLayer layer = modes.Layer(mode) ?? SettingsLayer.Empty;
            if (layer.AutotrackEnabled is null)
            {
                modes.SaveLayer(mode, layer with { AutotrackEnabled = on });
                changed.Add(mode);
            }
        }

        return changed;
    }
}
