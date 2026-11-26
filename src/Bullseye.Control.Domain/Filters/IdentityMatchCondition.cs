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

    public override bool Passes(FilterEvent e, FilterContext context) => false;

    public override string Sql(FilterSqlWriter sql, FilterContext context, string e) => "0";
}
