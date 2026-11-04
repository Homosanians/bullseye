using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Bullseye.Security;

namespace Bullseye.Control.Host.Talk;

/// <summary>
/// Talk's access and audit (Phase 1e, Task 17): the talk ticket, refused and audited as <c>talk_refused</c> when the user may not
/// talk on the camera; the one <c>talk_session</c> row a session leaves at its end; and the audit note of the one-time grant of
/// Talk to existing users. The talk relay (Task 18) uses these and maps no check of its own: <c>RequireAccess</c> would write an
/// <c>access_refused</c> row as well, two rows for one refusal.
/// </summary>
public static class TalkAudit
{
    /// <summary>The camera takes the voice over its ONVIF backchannel.</summary>
    public const string HowBackchannel = "onvif_backchannel";

    /// <summary>The camera takes the voice over its maker's audio API.</summary>
    public const string HowVendor = "vendor";

    /// <summary>How long refusals of the same user and camera fold into one audit row: a held button pressed again and again.</summary>
    public static readonly TimeSpan RefusalFold = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A ticket for <paramref name="user"/> (through <paramref name="token"/> when there is one) to talk on the camera, or null when
    /// access control says no; a refusal is written to the audit log as <c>talk_refused</c>.
    /// </summary>
    public static string? TryIssueTicket(UserRecord user, ApiToken? token, CameraRecord camera, MediaTickets tickets, IAuditLog audit, string? sourceAddress)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(tickets);
        ArgumentNullException.ThrowIfNull(audit);

        AccessDecision decision = AccessControl.Decide(new Principal(user.ToAccessUser(), token), AccessAction.Talk, camera.Id);
        if (decision.Allowed)
        {
            return tickets.Issue(camera.Id, MediaTicket.TalkStream, MediaTicket.UseTalk);
        }

        audit.Write(new AuditEntry(
            AuditActions.TalkRefused,
            "refused",
            "user",
            user.Id,
            user.Name,
            camera.Id,
            null,
            $"{user.Name} was refused talking through {camera.Name} ({Reason(decision.Reason)}).",
            sourceAddress)
        {
            FoldKey = string.Join('|', AuditActions.TalkRefused, user.Id, camera.Id),
            FoldWithin = RefusalFold,
        });
        return null;
    }

    /// <summary>The one row a talk session leaves when it ends: who, which camera, how, and for how many whole seconds.</summary>
    public static AuditEntry Session(UserRecord user, CameraRecord camera, string how, TimeSpan length, string? sourceAddress)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(camera);
        ArgumentNullException.ThrowIfNull(how);

        long seconds = (long)Math.Round(Math.Max(0, length.TotalSeconds), MidpointRounding.AwayFromZero);
        string through = how switch
        {
            HowBackchannel => "its ONVIF backchannel",
            HowVendor => "its audio API",
            _ => throw new ArgumentException($"'{how}' is not a way to talk.", nameof(how)),
        };
        return new AuditEntry(
            AuditActions.TalkSession,
            "done",
            "user",
            user.Id,
            user.Name,
            camera.Id,
            null,
            string.Create(CultureInfo.InvariantCulture, $"{user.Name} talked through {camera.Name} for {seconds} s, over {through}."),
            sourceAddress);
    }

    /// <summary>
    /// Runs the one-time grant of Talk (<see cref="AccountStore.GrantTalkOnce"/>) and notes each user who gained it in the audit
    /// log, once: a later start finds the grant done and writes nothing.
    /// </summary>
    /// <returns>How many users gained Talk.</returns>
    public static int GrantToExistingUsers(AccountStore accounts, IAuditLog audit)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(audit);

        IReadOnlyList<UserRecord> granted = accounts.GrantTalkOnce();
        foreach (UserRecord user in granted)
        {
            string which = user.Role == Role.Admin || user.Permissions.HasFlag(PermissionRules.AllBeforePtz) ? "every set that held every permission" : "the editor's default set";
            audit.Write(new AuditEntry(
                AuditActions.UserChanged,
                "done",
                "system",
                null,
                null,
                null,
                user.Name,
                $"{user.Name} gained the talk permission: the update to two-way audio gives it to {which}.",
                null));
        }

        return granted.Count;
    }

    private static string Reason(AccessReason reason) => reason switch
    {
        AccessReason.PermissionMissing => "no talk permission",
        AccessReason.OutsideViewScope or AccessReason.OutsideEditScope => "camera not in their cameras",
        AccessReason.TokenTooNarrow => "token too narrow",
        _ => "not allowed",
    };
}
