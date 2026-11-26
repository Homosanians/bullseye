namespace Bullseye.Control.Domain.Filters;

/// <summary>
/// The event is a face that names no one (1h Task 13, the "an unknown face"): a module's read event whose data's
/// <see cref="DataKey"/> is <c>true</c>, written by the module's ingest for every face it could not name (a suggestion included: a
/// suggestion is never a name). An event of any other kind has no such key and never passes.
/// </summary>
public sealed record UnknownFaceCondition : EventCondition
{
    public const string Name = "unknown_face";

    /// <summary>The key of <c>events.data</c> set to <c>true</c> on a face event that names no one.</summary>
    public const string DataKey = "unknownFace";

    public override string Kind => Name;

    /// <summary>
    /// Search's own ask only: the cameras whose faces the asker may read (the module's rule); an event of any other camera never passes.
    /// Null for a saved filter's, which is never stored with it.
    /// </summary>
    public IReadOnlySet<string>? Cameras { get; init; }

    public override bool Passes(FilterEvent e, FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(context);
        return !ReadAlerting.Refuses(e, context) && IdentityMatchCondition.OnCameras(Cameras, e.CameraId)
            && e.Data.TryGetValue(DataKey, out string? unknown) && unknown == "true";
    }

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(context);
        if (Cameras is { Count: 0 })
        {
            return "0";
        }

        string unknown = $"json_extract({e}.data, {sql.Value(EventFacts.PathOf(DataKey))})";
        return $"({IdentityMatchCondition.CamerasSql(sql, Cameras, e)}COALESCE({unknown}, '') = 'true'{IdentityMatchCondition.UncalibratedSql(sql, context, e)})";
    }
}
