namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event names one of these people (1h Task 13, the "a face from a list" by person): a module's read event whose data's
/// <see cref="DataKey"/> is one of <see cref="Identities"/> and that carries the confidence word the name was given with
/// (<see cref="ListMatchCondition.WordKey"/>). Only a naming match writes the key, so a suggestion, a small face that only linked a track and
/// a body link never pass. A person is named by their id, so renaming them keeps the filter; one who is gone matches nothing new.
/// </summary>
public sealed record IdentityMatchCondition(IReadOnlyList<string> Identities) : EventCondition
{
    public const string Name = "identity_match";

    /// <summary>The key of <c>events.data</c> that holds the id of the person a read named.</summary>
    public const string DataKey = "identityId";

    /// <summary>The most people one condition names.</summary>
    public const int MaxIdentities = 50;

    public override string Kind => Name;

    /// <summary>
    /// Search's own ask only: the cameras whose faces the asker may read (the module's rule, <c>FaceReaders</c>); an event of any other
    /// camera never passes. Null for a saved filter's, which is never stored with it.
    /// </summary>
    public IReadOnlySet<string>? Cameras { get; init; }

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return Identities.Count > 0 && !ReadAlerting.Refuses(e, context) && OnCameras(Cameras, e.CameraId)
            && e.Data.TryGetValue(DataKey, out string? named) && Identities.Contains(named, StringComparer.Ordinal)
            && e.Data.TryGetValue(ListMatchCondition.WordKey, out string? word) && !string.IsNullOrEmpty(word);
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        if (Identities.Count == 0 || Cameras is { Count: 0 })
        {
            return "0";
        }

        string named = $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(DataKey))})";
        string word = $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(ListMatchCondition.WordKey))})";
        return $"({CamerasSql(sql, Cameras, e)}{named} IN ({sql.List(Identities)}) AND COALESCE({word}, '') <> ''{UncalibratedSql(sql, context, e)})";
    }

    /// <summary>Whether an event of <paramref name="cameraId"/> is on the cameras Search asked over (any while none were given).</summary>
    internal static bool OnCameras(IReadOnlySet<string>? cameras, string? cameraId) =>
        cameras is null || (cameraId is not null && cameras.Contains(cameraId));

    /// <summary>The query form of <see cref="OnCameras"/>, with its <c>AND</c>; empty while no cameras were given.</summary>
    internal static string CamerasSql(FilterSqlWriter sql, IReadOnlySet<string>? cameras, string e) =>
        cameras is null ? string.Empty : $"{e}.camera_id IN ({sql.List(cameras.Order(StringComparer.Ordinal))}) AND ";

    /// <summary>The query form of <see cref="ReadAlerting.Refuses"/>: an uncalibrated read alerts no one.</summary>
    internal static string UncalibratedSql(FilterSqlWriter sql, FilterContext context, string e) =>
        context.Alerting ? $" AND COALESCE(json_extract({e}.data, {sql.Value(EventFacts.PathOf(FilterEvent.UncalibratedKey))}), '') <> 'true'" : string.Empty;
}
