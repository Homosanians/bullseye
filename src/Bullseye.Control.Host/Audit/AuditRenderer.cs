using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Audit;

/// <summary>Shows a page of audit rows to a reader.</summary>
public sealed class AuditRenderer
{
    /// <summary>The page as the API gives it.</summary>
    public IReadOnlyList<AuditEntryModel> Page(IReadOnlyList<StoredAudit> rows, Principal? who)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return [.. rows.Select(LogsApi.Model)];
    }
}
