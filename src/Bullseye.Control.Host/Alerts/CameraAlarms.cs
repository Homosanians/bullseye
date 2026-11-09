using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;
using Microsoft.Data.Sqlite;

namespace Bullseye.Control.Host.Alerts;

/// <summary>
/// <c>events.counted</c> as it stood when it was retired (F8 item 7), kept in <c>meta</c> under <see cref="CountedLists.MetaKey"/>. It is taken
/// once, before anything can drop it: at the start (<see cref="CameraAlarmsMigration"/>, before the server answers) and, should that have failed,
/// inside the first settings save (whose codec leaves the retired key out of what it writes).
/// </summary>
public static class CountedBefore
{
    /// <summary>Takes the lists from the stored settings unless they were taken already; inside the caller's transaction.</summary>
    public static void Capture(SqliteConnection connection, SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (FilterPaths.Read(connection, transaction, CountedLists.MetaKey) is not null)
        {
            return;
        }

        IReadOnlyList<CountedEvent>? global = null;
        var cameras = new Dictionary<string, IReadOnlyList<CountedEvent>>(StringComparer.Ordinal);
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT scope, json FROM settings ORDER BY scope;";
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                string scope = reader.GetString(0);
                IReadOnlyList<CountedEvent>? list = Raw(reader.GetString(1));
                if (list is null)
                {
                    continue;
                }

                if (scope == SettingsStore.GlobalScope)
                {
                    global = list;
                }
                else if (scope.StartsWith(SettingsStore.CameraScopePrefix, StringComparison.Ordinal))
                {
                    cameras[scope[SettingsStore.CameraScopePrefix.Length..]] = list;
                }
            }
        }

        Switchover.Meta(connection, transaction, CountedLists.MetaKey, new CountedLists(global, cameras).ToJson());
    }

    /// <summary>The lists taken; null before they are.</summary>
    public static CountedLists? Read(SqliteConnection connection, SqliteTransaction? transaction) =>
        FilterPaths.Read(connection, transaction, CountedLists.MetaKey) is { } text ? CountedLists.Parse(text) : null;

    // The list a layer stored, read as written (the codec drops it now); a layer that cannot be read stored none this release can use.
    private static List<CountedEvent>? Raw(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("events.counted", out JsonElement value)
                && value.ValueKind == JsonValueKind.Array
                ? [.. CountedLists.Parse(JsonSerializer.Serialize(new { global = value })).Global!]
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Where the box is in the camera alarms conversion (F8 item 7). Before it, the old paths answer as <c>events.counted</c> did, from the lists
/// taken (<see cref="CountedBefore"/>): a camera's own event notifies only when it counted (and the built-in rule was on), and an event's
/// footage is kept when it counted. After it, the filters decide: a notice is a subscription's, footage is a keep-footage rule's; an event
/// that started before the conversion keeps its footage as it counted then. Once converted, always converted.
/// </summary>
public sealed class CameraAlarmsState(ControlDatabase database)
{
    private DateTimeOffset? _converted;

    /// <summary>When the conversion ran; null before.</summary>
    public DateTimeOffset? ConvertedAt
    {
        get
        {
            if (_converted is { } known)
            {
                return known;
            }

            using SqliteConnection connection = database.Connect();
            if (FilterPaths.Read(connection, null, CameraAlarmsMigration.DoneKey) is { } text)
            {
                _converted = DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(text, CultureInfo.InvariantCulture));
            }

            return _converted;
        }
    }

    /// <summary>The lists <c>events.counted</c> held when it was retired; the defaults until they are taken. Read when asked (rarely: the old routes).</summary>
    public CountedLists Lists
    {
        get
        {
            using (SqliteConnection connection = database.Connect())
            {
                if (CountedBefore.Read(connection, null) is { } taken)
                {
                    return taken;
                }
            }

            // Not taken yet (asked before the conversion's start): taken now, as a save would.
            return database.Write((connection, transaction) =>
            {
                CountedBefore.Capture(connection, transaction);
                return CountedBefore.Read(connection, transaction);
            }) ?? CountedLists.None;
        }
    }
}

/// <summary>
/// A test's choice for the host it starts: hold the camera alarms conversion back. The box registers none and converts at its start; a test
/// that pins today's matrix path is held too, as the conversion moves the matrix's camera rows into filters.
/// </summary>
public sealed record CameraAlarmsChoice(bool Hold);

/// <summary>What the camera alarms conversion made.</summary>
/// <param name="Filters">Filters made or rewritten: "Camera alarms" (one per distinct set) and our detector's footage filters.</param>
/// <param name="Subscriptions">Subscriptions written to them.</param>
/// <param name="Retired">The system filters of the cameras' own notification rows removed (their subscriptions moved to the alarms).</param>
/// <param name="Dropped">Subscriptions not carried because the built-in rule was off (they sent nothing).</param>
/// <param name="Wider">Subscriptions to other filters that pass a camera kind which was not ticked Alert on some camera: they notify of it now.</param>
public sealed record CameraAlarmsCopy(int Filters, int Subscriptions, int Retired, int Dropped, int Wider)
{
    /// <summary>Other filters that held the retired counted condition, written out as Camera alarms' kinds.</summary>
    public int Rewritten { get; init; }
}

/// <summary>
/// The camera alarms conversion (F8 item 7): once, in one transaction, after F5b's switch. The built-in rule "Camera events
/// ticked Alert" and the Alert column become ordinary public filters with explicit conditions (<see cref="CameraAlarmsPlan"/>), named
/// "Camera alarms"; the first keeps the built-in's id, so its places, subscriptions and rules stay as they are. Each takes the subscriptions of
/// the notification rows of its kinds (whose system filters go: alerts are filters now), a keep-footage rule, and the built-in's priority rule;
/// a user made later is given what their notification rows would have given them (the filter's audience). The Keep footage column of our
/// detector's kinds becomes a filter that keeps their footage. Then the built-in rule goes. It never stops the host: a failure writes nothing,
/// is logged, and is tried again at the next start, and meanwhile the box answers as <c>events.counted</c> did.
/// </summary>
/// <param name="channels">Every channel the box sends by (its registered ones): what a following subscription's level is read by when it is
/// copied as an override; null: push and e-mail.</param>
public sealed partial class CameraAlarmsMigration(
    ControlDatabase database, TimeProvider time, ILogger logger, bool hold = false, IReadOnlyList<string>? channels = null) : IHostedService
{
    /// <summary>The meta key: when the conversion ran (milliseconds).</summary>
    public const string DoneKey = "camera_alarms_from_counted";

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            database.Write((connection, transaction) =>
            {
                CountedBefore.Capture(connection, transaction);
                return 0;
            });
            if (!hold && Run() is { } copy)
            {
                Made(logger, copy.Filters, copy.Subscriptions, copy.Retired, copy.Dropped);
                if (copy.Wider > 0)
                {
                    Wider(logger, copy.Wider);
                }
            }
        }
#pragma warning disable CA1031 // A failed conversion writes nothing and is tried again at the next start; it must never stop the host.
        catch (Exception error)
#pragma warning restore CA1031
        {
            Failed(logger, error.GetType().Name);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Runs the conversion unless it ran already, or the box has not switched to the filters yet (the next start tries again).</summary>
    /// <returns>What it made; null when it did nothing.</returns>
    public CameraAlarmsCopy? Run(Action<string>? step = null)
    {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds());
        return database.Write((connection, transaction) =>
        {
            if (FilterPaths.Read(connection, transaction, DoneKey) is not null || !SubscriptionSync.Switched(connection, transaction))
            {
                return (CameraAlarmsCopy?)null;
            }

            CountedBefore.Capture(connection, transaction);
            CountedLists lists = CountedBefore.Read(connection, transaction)!;
            AlertRule? builtin = AlertRuleStore.List(connection, transaction).FirstOrDefault(rule => rule.Builtin == BuiltinRules.CameraEvents);
            Filter? builtinFilter = builtin is null ? null : FilterStore.Find(connection, transaction, builtin.Id);
            bool on = builtin?.Enabled != false;
            string[] cameras = [.. CameraIds(connection, transaction)];
            // A subscription that follows its level is read by the channels it goes by: what the conversion copies is always an override.
            // Each at the level it goes at (its filter's urgency with its nudge); the copies are written by that level, and
            // their nudge is worked out again against the filter they land on (Channels).
            IReadOnlyList<FilterRule> rulesBefore = FilterRuleStore.All(connection, transaction);
            IReadOnlyList<Subscription> subscriptions = [.. SubscriptionStore.All(connection, transaction)
                .Select(subscription => Urgencies.Effective(subscription, FilterRuleReader.UrgencyOf(rulesBefore, subscription.FilterId)))
                .Select(subscription => subscription.FollowsLevel
                ? subscription with { Channels = subscription.Resolved(DeliverySettingsStore.Of(connection, transaction, subscription.UserId), channels), FollowsLevel = false }
                : subscription)];
            Dictionary<string, string> systemTrigger = NotificationTriggers.All.Where(IsCameraOwn)
                .ToDictionary(SystemFilters.IdOf, trigger => trigger, StringComparer.Ordinal);
            var byTrigger = subscriptions.Where(subscription => systemTrigger.ContainsKey(subscription.FilterId))
                .ToLookup(subscription => systemTrigger[subscription.FilterId], StringComparer.Ordinal);
            Dictionary<string, Subscription> onBuiltin = subscriptions.Where(subscription => subscription.FilterId == builtinFilter?.Id)
                .ToDictionary(subscription => subscription.UserId, StringComparer.Ordinal);
            IReadOnlyList<RuleSetting> defaults = NotificationRules.Defaults(isAdmin: false);

            IReadOnlyList<PlannedFilter> plan = CameraAlarmsPlan.Make(lists, cameras, id => CameraName(connection, transaction, id));
            step?.Invoke("planned");

            FilterRule? priority = builtinFilter is null ? null
                : FilterRuleStore.All(connection, transaction).FirstOrDefault(rule => rule.FilterId == builtinFilter.Id && rule.Params is UrgencyParams);
            var made = new List<string>();
            int written = 0;
            int dropped = 0;
            bool builtinTaken = false;
            string? footageId = null;
            List<(string Id, bool Admin)> users = Users(connection, transaction);
            IReadOnlyList<string> alarmTriggers = CameraAlarmsPlan.Triggers(lists, cameras);
            var privates = new Dictionary<string, (Subscription? Common, List<(FilterConditions Conditions, string Kinds, Subscription Subscription)> Own)>(StringComparer.Ordinal);
            bool privatesMade = false;

            // A user's channels per kind of Camera alarms: the common part on Camera alarms, each other set on a private filter of its kinds.
            (Subscription? Common, List<(FilterConditions Conditions, string Kinds, Subscription Subscription)> Own) SplitFor(string user, Subscription? own)
            {
                var per = alarmTriggers.ToDictionary(trigger => trigger, trigger =>
                    Merge([.. byTrigger[trigger].Where(subscription => subscription.UserId == user), .. own is null ? Array.Empty<Subscription>() : [own]]),
                    StringComparer.Ordinal);
                string[] common = per.Count == 0 ? []
                    : [.. per.Values.Select(one => (IEnumerable<string>)(one?.Channels ?? [])).Aggregate((a, b) => a.Intersect(b, StringComparer.Ordinal)).Order(StringComparer.Ordinal)];
                Subscription[] all = [.. per.Values.OfType<Subscription>()];
                Subscription? shared = common.Length > 0 && Merge(all) is { } merged ? merged with { Channels = common } : null;
                var own2 = new List<(FilterConditions, string, Subscription)>();
                foreach (IGrouping<string, KeyValuePair<string, Subscription?>> group in per
                    .Where(pair => pair.Value is { } one && !one.Channels.Order(StringComparer.Ordinal).SequenceEqual(common, StringComparer.Ordinal))
                    .GroupBy(pair => Shape(pair.Value!), StringComparer.Ordinal))
                {
                    HashSet<string> kinds = [.. group.Select(pair => pair.Key)];
                    foreach (FilterConditions conditions in CameraAlarmsPlan.Covering(lists, cameras, kinds.Contains))
                    {
                        own2.Add((conditions, KindsName(kinds, alarmTriggers), group.First().Value!));
                    }
                }

                return (shared, own2);
            }
            foreach (PlannedFilter planned in plan)
            {
                bool keepsBuiltin = planned.Alarms && builtinFilter is not null && !builtinTaken;
                builtinTaken |= keepsBuiltin;
                string id = keepsBuiltin ? builtinFilter!.Id : NewId(now);
                string name = FreeName(connection, transaction, planned.Name, id);
                string note = planned.Alarms ? "Made from the Alert column of Settings › Events." : "Made from the Keep footage column of Settings › Events.";
                if (keepsBuiltin)
                {
                    Rewrite(connection, transaction, id, name, planned.Conditions, note, now);
                }
                else
                {
                    FilterStore.Insert(connection, transaction, new Filter(id, name, null, FilterVisibility.Public, null, planned.Conditions, 1, null, now, now) { Note = note });
                    FilterStore.PlaceForEveryone(connection, transaction, id);
                }

                made.Add(id);
                FilterRuleStore.Insert(connection, transaction, new FilterRule(NewId(now), id, FilterRuleKinds.KeepFootage, new KeepFootageParams(), true, null, null, now, now));
                if (!planned.Alarms)
                {
                    // Our detector's kept footage carries a rule only, which only an administrator writes: hidden from everyone else's list.
                    footageId ??= id;
                    foreach ((string user, bool admin) in users)
                    {
                        if (!admin)
                        {
                            HideFor(connection, transaction, user, id);
                        }
                    }

                    continue;
                }

                if (!keepsBuiltin && priority is not null)
                {
                    FilterRuleStore.Insert(connection, transaction, priority with { Id = NewId(now), FilterId = id, Kind = FilterRuleKinds.Urgency, Created = now, Updated = now });
                }

                // The subscriptions (channels stay on each subscription). A user's subscription to Camera alarms carries the
                // channels every one of its kinds had for them (their row's, with their own subscription to the built-in); a kind that had more
                // is their own private filter, named by its kinds, with those channels, made first so that it is asked first. Every notice of
                // before, on every channel, and no other.
                bool first = privates.Count == 0 && !privatesMade;
                privatesMade = true;
                foreach ((string user, _) in users)
                {
                    Subscription? own = onBuiltin.GetValueOrDefault(user);
                    Subscription[] rows = [.. byTrigger.SelectMany(group => group).Where(subscription => subscription.UserId == user)];
                    if (!on)
                    {
                        dropped += first ? rows.Length + (own is not null ? 1 : 0) : 0;
                        continue;
                    }

                    if (first)
                    {
                        privates[user] = SplitFor(user, own);
                        foreach ((FilterConditions conditions, string covered, Subscription subscription) in privates[user].Own)
                        {
                            string privateId = NewId(now);
                            FilterStore.Insert(connection, transaction, new Filter(privateId, FreeOwnName(connection, transaction, $"{CameraAlarmsPlan.AlarmsName}, {covered}", user),
                                user, FilterVisibility.Private, null, conditions, 1, user, now, now)
                            { Note = "Made from your notification rows of the Alert column's kinds." });
                            FilterStore.Place(connection, transaction, user, privateId);
                            SubscriptionStore.Insert(connection, transaction, Channels(subscription) with { Id = NewId(now), UserId = user, FilterId = privateId }, now);
                            made.Add(privateId);
                            written++;
                        }
                    }

                    if (keepsBuiltin && own is not null)
                    {
                        Execute(connection, transaction, "DELETE FROM subscriptions WHERE id = $id;", own.Id);
                    }

                    if (privates[user].Common is { } common)
                    {
                        SubscriptionStore.Insert(connection, transaction, Channels(common) with { Id = NewId(now), UserId = user, FilterId = id }, now);
                        written++;
                    }
                }

                // A user made later: the channels every kind of Camera alarms had for them by their role's rows.
                string[][] fresh =
                [
                    .. alarmTriggers.Select(trigger => defaults.FirstOrDefault(row => row.Trigger == trigger) is { } row
                        ? new[] { row.Push ? "push" : null, row.Email ? "email" : null }.OfType<string>().ToArray()
                        : []),
                ];
                string[] channels = fresh.Length == 0 ? [] : [.. fresh.Aggregate((a, b) => [.. a.Intersect(b, StringComparer.Ordinal)]).Order(StringComparer.Ordinal)];
                if (on && channels.Length > 0)
                {
                    Audience(connection, transaction, id, channels, now);
                }
            }

            if (!on && builtinFilter is not null)
            {
                // The rule was off: nothing it held sent anything, and nothing it holds now does.
                foreach (Subscription own in onBuiltin.Values)
                {
                    Execute(connection, transaction, "DELETE FROM subscriptions WHERE id = $id;", own.Id);
                }
            }

            if (builtinFilter is not null && !builtinTaken)
            {
                // Nothing was ticked Alert anywhere: the built-in filter's place goes with it.
                FilterStore.Delete(connection, transaction, builtinFilter.Id);
            }

            if (footageId is not null)
            {
                Switchover.Meta(connection, transaction, FootageKey, footageId);
            }

            // Any other filter that still holds the retired counted condition (a copy of the built-in's): the kinds written out.
            int rewritten = 0;
            PlannedFilter[] kinds = [.. plan.Where(planned => planned.Alarms)];
            foreach (Filter other in FilterStore.All(connection, transaction).Where(filter => !made.Contains(filter.Id) && filter.Conditions is { } held && Holds(held)))
            {
                if (WrittenOut(other.Conditions!, kinds) is { } conditions)
                {
                    Rewrite(connection, transaction, other.Id, other.Name, conditions, other.Note, now);
                    rewritten++;
                }
            }

            step?.Invoke("written");
            int wider = Wider(connection, transaction, lists, cameras, made, systemTrigger.Keys);

            // The cameras' own rows: their system filters go, with what is left on them (the subscriptions moved above). The guard that keeps
            // a system filter is the box's own rows'; these lose their built-in mark first, here only.
            int retired = 0;
            foreach (string id in systemTrigger.Keys)
            {
                if (FilterStore.Find(connection, transaction, id) is not null)
                {
                    Execute(connection, transaction, "UPDATE filters SET built_in = NULL WHERE id = $id;", id);
                    FilterStore.Delete(connection, transaction, id);
                    retired++;
                }
            }

            if (builtin is not null)
            {
                AlertRuleStore.Delete(connection, transaction, builtin);
                Execute(connection, transaction, "DELETE FROM rule_mutes WHERE rule_id = $id;", builtin.Id);
            }

            Switchover.Meta(connection, transaction, DoneKey, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
            step?.Invoke("done");
            return new CameraAlarmsCopy(made.Count, written, retired, dropped, wider) { Rewritten = rewritten };
        });
    }

    /// <summary>True for a notification row of a camera's own kinds (Profile T, Profile M), never our detector's.</summary>
    public static bool IsCameraOwn(string trigger) =>
        NotificationTriggers.IsCameraEvent(trigger) && CameraEventSources.All.Any(source => trigger.StartsWith(source + ".", StringComparison.Ordinal));

    /// <summary>The meta key naming our detector's kept-footage filter, hidden from a user who is not an administrator, those made later too.</summary>
    public const string FootageKey = "camera_alarms_footage_filter";

    /// <summary>
    /// Our detector's kept-footage filter in a user's list as their role has it (a user made or given another role after the conversion): an
    /// administrator's, who writes its rule; hidden from everyone else.
    /// </summary>
    public static void PlaceFootageFor(SqliteConnection connection, SqliteTransaction transaction, string userId, bool admin)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (FilterPaths.Read(connection, transaction, FootageKey) is { } id && FilterStore.Find(connection, transaction, id) is not null)
        {
            HideFor(connection, transaction, userId, id, hidden: !admin);
        }
    }

    private static void HideFor(SqliteConnection connection, SqliteTransaction transaction, string userId, string filterId, bool hidden = true)
    {
        FilterStore.Place(connection, transaction, userId, filterId);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE filter_places SET hidden = $hidden WHERE user_id = $user AND filter_id = $filter;";
        command.Parameters.AddWithValue("$user", userId);
        command.Parameters.AddWithValue("$filter", filterId);
        command.Parameters.AddWithValue("$hidden", hidden ? 1 : 0);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// A user's subscriptions by the camera rows and to the built-in, as one: every channel any had, the highest level, the shortest break
    /// (none set: the camera's), and a pause only where all were paused, until the first ends. Nothing a user got is lost.
    /// </summary>
    private static Subscription? Merge(Subscription[] all)
    {
        if (all.Length == 0)
        {
            return null;
        }

        return all[0] with
        {
            Channels = [.. all.SelectMany(one => one.Channels).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Level = (NoticeLevel)all.Max(one => (int)one.Level),
            Break = all.Any(one => one.Break is null) ? null : all.Min(one => one.Break),
            PausedUntil = all.Any(one => one.PausedUntil is null) ? null : all.Min(one => one.PausedUntil),
        };
    }

    /// <summary>
    /// The one place the conversion sets a subscription's channels. Today a subscription carries its channels; once PR 158's urgency → channels
    /// table and its per-subscription override land, this keeps them as an override only where they differ from the user's table.
    /// Its nudge is left to the write, which takes the one that keeps its level under the filter it lands on.
    /// </summary>
    private static Subscription Channels(Subscription subscription) => subscription with { FollowsLevel = false, Nudge = null };

    private static string Shape(Subscription s) => string.Create(CultureInfo.InvariantCulture,
        $"{string.Join(",", s.Channels.Order(StringComparer.Ordinal))} {s.Level} {s.Break} {s.PausedUntil?.ToUnixTimeMilliseconds()}");

    /// <summary>A private filter's kinds in words: the kinds it covers, or, when that is shorter, "except" the ones it leaves to Camera alarms.</summary>
    private static string KindsName(HashSet<string> kinds, IReadOnlyList<string> all)
    {
        static string Words(IEnumerable<string> triggers) => string.Join(", ", triggers.Select(trigger => CameraEventKinds.PlainWords(trigger[(trigger.IndexOf('.', StringComparison.Ordinal) + 1)..])).Distinct());
        string[] rest = [.. all.Where(trigger => !kinds.Contains(trigger))];
        string named = kinds.Count <= rest.Length || rest.Length == 0 ? Words(all.Where(kinds.Contains)) : "except " + Words(rest);
        int room = FilterLimits.MaxNameLength - CameraAlarmsPlan.AlarmsName.Length - 2;
        return named.Length <= room ? named : named[..(room - 1)].TrimEnd(' ', ',') + "…";
    }

    private static string FreeOwnName(SqliteConnection connection, SqliteTransaction transaction, string name, string ownerId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM filters WHERE owner_user_id = $owner AND lower(name) = lower($name);";
        command.Parameters.AddWithValue("$owner", ownerId);
        SqliteParameter asked = command.Parameters.Add("$name", SqliteType.Text);
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name[..Math.Min(name.Length, FilterLimits.MaxNameLength - 5)]} ({n})");
            asked.Value = candidate;
            if (command.ExecuteScalar() is null)
            {
                return candidate;
            }
        }
    }

    private static bool Holds(FilterConditions conditions) =>
        conditions.All.Any(condition => condition is CountedCondition || condition is AnyOfCondition any && any.Groups.Any(group => group.Any(one => one is CountedCondition)));

    /// <summary>
    /// The conditions with the retired counted condition written out as Camera alarms' (its kinds per camera); null where that cannot be held
    /// (a counted inside an OR group where the kinds need a group of their own, or past the limits): such a filter is left as it is.
    /// </summary>
    private static FilterConditions? WrittenOut(FilterConditions conditions, PlannedFilter[] kinds)
    {
        List<FilterCondition>? Flat() => kinds.Length == 1 && kinds[0].Conditions.All.All(one => one is not AnyOfCondition) ? [.. kinds[0].Conditions.All] : null;
        List<FilterCondition> Top() => kinds.Length == 0 ? [new AnyOfCondition([])]
            : Flat() ?? (kinds.Length == 1 ? [.. kinds[0].Conditions.All] : [new AnyOfCondition([.. kinds.Select(one => one.Conditions.All)])]);
        var all = new List<FilterCondition>();
        foreach (FilterCondition condition in conditions.All)
        {
            if (condition is CountedCondition)
            {
                all.AddRange(Top());
            }
            else if (condition is AnyOfCondition any && any.Groups.Any(group => group.Any(one => one is CountedCondition)))
            {
                if (Flat() is not { } flat)
                {
                    return null;
                }

                all.Add(new AnyOfCondition([.. any.Groups.Select(group => (IReadOnlyList<FilterCondition>)[.. group.SelectMany(one => one is CountedCondition ? flat : [one])])]));
            }
            else
            {
                all.Add(condition);
            }
        }

        var written = new FilterConditions(all);
        return FilterConditions.Check(written).Count == 0 || kinds.Length == 0 ? written : null;
    }

    private static string CameraName(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM cameras WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        return command.ExecuteScalar() as string ?? id;
    }

    /// <summary>
    /// The subscriptions to other filters (not these, not a system filter) that pass a camera's own kind which did not count on that camera:
    /// gated by <c>events.counted</c> before, they notify of it now. Only counted, for the log: a filter decides alone now.
    /// </summary>
    private static int Wider(SqliteConnection connection, SqliteTransaction transaction, CountedLists lists, string[] cameras, List<string> made, IEnumerable<string> retiring)
    {
        var skip = new HashSet<string>(made.Concat(retiring), StringComparer.Ordinal);
        Dictionary<string, Filter> filters = FilterStore.All(connection, transaction).ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        var context = new FilterContext([], TimeZoneInfo.Utc);
        (string Camera, string Source, string Kind)[] quiet =
        [
            .. cameras.SelectMany(camera => NotificationTriggers.All.Where(IsCameraOwn).Select(trigger => trigger.Split('.', 2))
                .Where(pair => !lists.Counts(camera, pair[0], pair[1])).Select(pair => (camera, pair[0], pair[1]))),
        ];
        return SubscriptionStore.All(connection, transaction).Count(subscription => !skip.Contains(subscription.FilterId)
            && filters.TryGetValue(subscription.FilterId, out Filter? filter) && SystemFilters.TriggerOf(filter.BuiltIn) is null
            && quiet.Any(e => filter.Conditions?.Passes(new FilterEvent("-", e.Camera, e.Source, e.Kind, DateTimeOffset.UnixEpoch, []), context) == true));
    }

    private static void Rewrite(SqliteConnection connection, SqliteTransaction transaction, string id, string name, FilterConditions conditions, string? note, DateTimeOffset now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE filters SET name = $name, conditions = $conditions, revision = revision + 1, note = $note, updated_ms = $now WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$conditions", conditions.ToJson());
        command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static void Audience(SqliteConnection connection, SqliteTransaction transaction, string filterId, string[] channels, DateTimeOffset now)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO filter_audiences (filter_id, audience, channels, level, set_by_user_id, updated_ms) VALUES ($filter, 'everyone', $channels, 'normal', NULL, $now)
            ON CONFLICT (filter_id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$filter", filterId);
        command.Parameters.AddWithValue("$channels", JsonSerializer.Serialize(channels));
        command.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static string FreeName(SqliteConnection connection, SqliteTransaction transaction, string name, string selfId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM filters WHERE owner_user_id IS NULL AND built_in IS NULL AND id <> $self AND lower(name) = lower($name);";
        command.Parameters.AddWithValue("$self", selfId);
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

    private static List<string> CameraIds(SqliteConnection connection, SqliteTransaction transaction) => Ids(connection, transaction, "SELECT id FROM cameras ORDER BY id;");

    private static List<(string Id, bool Admin)> Users(SqliteConnection connection, SqliteTransaction transaction) =>
    [
        .. Ids(connection, transaction, "SELECT id || char(9) || role FROM users ORDER BY id;").Select(row => row.Split('\t'))
            .Select(parts => (parts[0], string.Equals(parts[1], "admin", StringComparison.OrdinalIgnoreCase))),
    ];

    private static List<string> Ids(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        var ids = new List<string>();
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql, string id)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    private static string NewId(DateTimeOffset now) => Bullseye.Security.GlobalIds.New(now, Random);

    [LoggerMessage(Level = LogLevel.Information, Message = "Filters: the Alert column became {Filters} filters (Camera alarms, and our detector's kept footage) with {Subscriptions} subscriptions; {Retired} system filters of camera rows retired; {Dropped} subscriptions of the switched-off built-in rule not carried")]
    private static partial void Made(ILogger logger, int filters, int subscriptions, int retired, int dropped);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Filters: {Count} subscriptions to other filters pass camera kinds that were not ticked Alert; they notify of them now")]
    private static partial void Wider(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Filters: the camera alarms conversion failed ({ErrorType}); nothing was changed, the box answers as events.counted did, and the next start tries again")]
    private static partial void Failed(ILogger logger, string errorType);
}
