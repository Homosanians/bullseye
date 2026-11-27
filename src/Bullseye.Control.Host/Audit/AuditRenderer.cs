using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Faces;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Audit;

/// <summary>
/// Shows a page of audit rows to a reader. A row about a person refers to them by its target (<see cref="AuditTargets"/>)
/// and holds <see cref="AuditTargets.Placeholder"/> where the name goes; the name is the one the person has now, read for the whole page in
/// one query (<see cref="IdentityStore.Cached"/>, none when every person is cached), so the cost of a page follows its size alone.
/// <list type="bullet">
/// <item>A person who is no longer there reads <see cref="Deleted"/>, never their id.</item>
/// <item>A reader the faces rules do not show the person (<see cref="FaceReaders.Shows(Principal?, Identity)"/>) reads <see cref="Hidden"/>;
/// the row itself is never hidden.</item>
/// <item>A row whose target is no person reference reads <see cref="Hidden"/> too, so the placeholder never shows.</item>
/// <item>A row from before, with the name in its words, stays as it was.</item>
/// </list>
/// Only the faces actions hold the placeholder, so only their rows are read this way.
/// </summary>
public sealed class AuditRenderer(IdentityStore identities, ListReaders readers)
{
    /// <summary>What a row says for a person who is no longer there.</summary>
    public const string Deleted = "a deleted person";

    /// <summary>What a row says for a person the reader is not shown, or one it cannot tell.</summary>
    public const string Hidden = "a person";

    private static readonly HashSet<string> PersonActions = new(StringComparer.Ordinal)
    {
        AuditActions.IdentityChanged, AuditActions.ListChanged, AuditActions.IdentityDeleteStarted, AuditActions.IdentityDeleted,
    };

    /// <summary>The page as the API gives it, for <paramref name="who"/>.</summary>
    public IReadOnlyList<AuditEntryModel> Page(IReadOnlyList<StoredAudit> rows, Principal? who)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<string> ids = [];
        foreach (StoredAudit row in rows)
        {
            if (HoldsPerson(row) && AuditTargets.TryIdentity(row.Target, out string? id))
            {
                ids.Add(id);
            }
        }

        IReadOnlyDictionary<string, Identity?> people = ids.Count == 0 ? new Dictionary<string, Identity?>() : identities.Cached(ids);
        Dictionary<string, string> shown = new(StringComparer.Ordinal);
        return [.. rows.Select(row => LogsApi.Model(HoldsPerson(row) ? row with { Description = Words(row, people, shown, who) } : row))];
    }

    private static bool HoldsPerson(StoredAudit row) =>
        PersonActions.Contains(row.Action) && row.Description.Contains(AuditTargets.Placeholder, StringComparison.Ordinal);

    private string Words(StoredAudit row, IReadOnlyDictionary<string, Identity?> people, Dictionary<string, string> shown, Principal? who)
    {
        string name = Hidden;
        if (AuditTargets.TryIdentity(row.Target, out string? id))
        {
            if (!shown.TryGetValue(id, out string? known))
            {
                known = people.GetValueOrDefault(id) is not { } person ? Deleted : Named(person, who);
                shown[id] = known;
            }

            name = known;
        }

        // One pass: a name that holds the placeholder is not read again.
        return row.Description.Replace(AuditTargets.Placeholder, name, StringComparison.Ordinal);
    }

    private string Named(Identity person, Principal? who) =>
        readers.Of(person.Module) is FaceReaders faces && faces.Shows(who, person) && person.Name is { Length: > 0 } name ? $"\"{name}\"" : Hidden;
}
