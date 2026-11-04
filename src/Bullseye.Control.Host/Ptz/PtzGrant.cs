using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Ptz;

/// <summary>
/// The audit note of the one-time grant of <see cref="Permissions.Ptz"/> to existing users, written as the grant
/// of Talk is (<see cref="Talk.TalkAudit.GrantToExistingUsers"/>).
/// </summary>
public static class PtzGrant
{
    /// <summary>
    /// Runs the one-time grant of Ptz (<see cref="AccountStore.GrantPtzOnce"/>) and notes each user who gained it in the audit log,
    /// once: a later start finds the grant done and writes nothing. Run it after the grant of Talk.
    /// </summary>
    /// <returns>How many users gained Ptz.</returns>
    public static int GrantToExistingUsers(AccountStore accounts, IAuditLog audit)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(audit);

        IReadOnlyList<UserRecord> granted = accounts.GrantPtzOnce();
        foreach (UserRecord user in granted)
        {
            string which = user.Role == Role.Admin ? "every administrator" : "everyone who may edit device settings";
            audit.Write(new AuditEntry(
                AuditActions.UserChanged,
                "done",
                "system",
                null,
                null,
                null,
                user.Name,
                $"{user.Name} gained the permission to move the camera (PTZ): the update that makes it a permission of its own gives it to {which}.",
                null));
        }

        return granted.Count;
    }
}
