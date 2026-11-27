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
/// <item>A person who is no longer there reads <see cref="Deleted"/>, never their id; in the delete's own rows, which say so already,
/// <see cref="Hidden"/> ("deleted a person").</item>
/// <item>A reader the faces rules do not show the person (<see cref="FaceReaders.Shows(Principal?, Identity)"/>) reads <see cref="Hidden"/>;
/// the row itself is never hidden.</item>
/// <item>Only a faces action whose target is a person reference is read this way. Any other row keeps its words as written, a typed
/// <see cref="AuditTargets.Placeholder"/> included; a row from before, with the name in its words, stays as it was.</item>
/// </list>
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
        AuditActions.IdentityMerged,
    };

    /// <summary>The page as the API gives it, for <paramref name="who"/>.</summary>
    public IReadOnlyList<AuditEntryModel> Page(IReadOnlyList<StoredAudit> rows, Principal? who)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<string> ids = [.. rows.Select(PersonOf).OfType<string>()];
        IReadOnlyDictionary<string, Identity?> people = ids.Count == 0 ? new Dictionary<string, Identity?>() : identities.Cached(ids);
        Dictionary<string, string> shown = new(StringComparer.Ordinal);
        return [.. rows.Select(row => LogsApi.Model(PersonOf(row) is { } id ? row with { Description = Words(row, id, people, shown, who) } : row))];
    }

    /// <summary>The person a row refers to: a faces action whose target is a person reference and whose words hold the placeholder; else null.</summary>
    private static string? PersonOf(StoredAudit row) =>
        PersonActions.Contains(row.Action) && row.Description.Contains(AuditTargets.Placeholder, StringComparison.Ordinal)
            && AuditTargets.TryIdentity(row.Target, out string? id) ? id : null;

    private string Words(StoredAudit row, string id, IReadOnlyDictionary<string, Identity?> people, Dictionary<string, string> shown, Principal? who)
    {
        if (!shown.TryGetValue(id, out string? name))
        {
            name = people.GetValueOrDefault(id) is { } person ? Named(person, who) : Deleted;
            shown[id] = name;
        }

        // The delete's own rows already say the person was deleted: "deleted a person", not "deleted a deleted person".
        if (name == Deleted && row.Action is AuditActions.IdentityDeleteStarted or AuditActions.IdentityDeleted)
        {
            name = Hidden;
        }

        // One pass: a name that holds the placeholder is not read again.
        return row.Description.Replace(AuditTargets.Placeholder, name, StringComparison.Ordinal);
    }

    private string Named(Identity person, Principal? who) =>
        readers.Of(person.Module) is FaceReaders faces && faces.Shows(who, person) && person.Name is { Length: > 0 } name ? $"\"{name}\"" : Hidden;
}
