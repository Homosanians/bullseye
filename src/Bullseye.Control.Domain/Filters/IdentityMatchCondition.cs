namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event names one of these known things (a person, a vehicle), of whatever module: a module's read event that names one of
/// <see cref="Identities"/> (<see cref="NamedBy"/>). A thing is named by its id, so renaming it keeps the filter; one that is gone matches
/// nothing new.
/// </summary>
public sealed record IdentityMatchCondition(IReadOnlyList<string> Identities) : EventCondition
{
    public const string Name = "identity_match";

    /// <summary>The key of <c>events.data</c> that holds the id of the person or the thing a read named.</summary>
    public const string DataKey = "identityId";

    /// <summary>The most known things one condition names.</summary>
    public const int MaxIdentities = 50;

    public override string Kind => Name;

    /// <summary>
    /// By a thing's id, the cameras whose reads of it the reader may read (its module's own rule), set on every reading for a person
    /// (<see cref="FilterScope"/>), as a list's are (<see cref="ListMatchCondition.Cameras"/>). One with no entry is read on every camera, and
    /// null reads every one so (a rule's system reading); never stored with the filter.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>>? Cameras { get; init; }

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return Identities.Count > 0 && !ReadAlerting.RefusesName(e, context)
            && NamedBy(e.Data).Any(id => Identities.Contains(id, StringComparer.Ordinal) && FilterScope.OnCameras(Cameras?.GetValueOrDefault(id), e.CameraId));
    }

    /// <summary>
    /// The ids of the known things an event's read names, the read's own first: the one it named (<see cref="DataKey"/>), and those that put it
    /// on its lists (<see cref="ListMatchCondition.IdentitiesKey"/>: all that says whose an older read was). A name counts only with what it was
    /// given by: the confidence word of a read that recognised someone (<see cref="ListMatchCondition.WordKey"/>), or the text of a read that has
    /// one (<see cref="TextMatchCondition.DataKey"/>). So a suggestion, and a small face that only linked a track, name no one.
    /// </summary>
    public static IReadOnlyList<string> NamedBy(IReadOnlyDictionary<string, string> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.GetValueOrDefault(ListMatchCondition.WordKey) is not { Length: > 0 } && data.GetValueOrDefault(TextMatchCondition.DataKey) is not { Length: > 0 })
        {
            return [];
        }

        IEnumerable<string> listed = ListMatchCondition.Identities(data).Values;
        return [.. (data.TryGetValue(DataKey, out string? named) ? listed.Prepend(named) : listed).Distinct(StringComparer.Ordinal)];
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Identities.Count == 0)
        {
            return "0";
        }

        string Of(string key) => $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(key))})";
        string listed = Of(ListMatchCondition.IdentitiesKey);
        string OneOf(IReadOnlyList<string> ids)
        {
            string l = sql.NextObjectAlias();
            return $"(COALESCE({Of(DataKey)}, '') IN ({sql.List(ids)})"
                + $" OR EXISTS (SELECT 1 FROM json_each(CASE WHEN json_valid({listed}) THEN {listed} ELSE '{{}}' END) {l}"
                + $" WHERE typeof({l}.key) = 'text' AND {l}.type = 'text' AND {l}.value IN ({sql.List(ids)})))";
        }

        return $"((COALESCE({Of(ListMatchCondition.WordKey)}, '') <> '' OR COALESCE({Of(TextMatchCondition.DataKey)}, '') <> '')"
            + $" AND {FilterScope.EachOnItsCameras(sql, e, Identities, Cameras, OneOf)}"
            + $"{UncalibratedSql(sql, context, e)}{UnsureSql(sql, context, e)})";
    }

    /// <summary>The ids of the known things the conditions name, each once, in an any-of too.</summary>
    public static IReadOnlyList<string> Named(IEnumerable<FilterCondition> conditions) =>
        FilterScope.IdsOf(conditions, condition => condition is IdentityMatchCondition named ? named.Identities : []);

    /// <summary>The query form of what <see cref="ReadAlerting.RefusesName"/> adds: an unsure read, or one of old footage, alerts no one.</summary>
    private static string UnsureSql(FilterSqlWriter sql, FilterContext context, string e) =>
        context.Alerting
            ? string.Concat(new[] { FilterEvent.LowKey, ListMatchCondition.QuietKey }
                .Select(key => $" AND COALESCE(json_extract({e}.data, {sql.Value(EventFacts.PathOf(key))}), '') <> 'true'"))
            : string.Empty;

    /// <summary>The query form of <see cref="ReadAlerting.Refuses"/>: an uncalibrated read alerts no one.</summary>
    internal static string UncalibratedSql(FilterSqlWriter sql, FilterContext context, string e) =>
        context.Alerting ? $" AND COALESCE(json_extract({e}.data, {sql.Value(EventFacts.PathOf(FilterEvent.UncalibratedKey))}), '') <> 'true'" : string.Empty;
}
