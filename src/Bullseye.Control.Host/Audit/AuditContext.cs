using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Audit;

/// <summary>One thing that happened, for the audit log. <see cref="AuditLog"/> cuts the texts to their limits.</summary>
/// <param name="Action">One of <see cref="AuditActions"/>.</param>
/// <param name="Outcome"><c>done</c> or <c>refused</c>.</param>
/// <param name="ActorKind"><c>user</c>, <c>token</c> (a program with an access token), <c>module</c> (an added module), <c>share</c> (a share link's viewer) or <c>system</c>.</param>
/// <param name="ActorId">The user's or the token's id, or the module's source; null for a system actor, and for someone who was not signed in.</param>
/// <param name="ActorName">The user's, the token's or the module's name as it was then; a name typed at a failed sign-in is never put here.</param>
/// <param name="CameraId">The camera it concerns, if one.</param>
/// <param name="Target">What it was done to, if that is not a camera: a user's name, a case's title, or a person by reference (<see cref="AuditTargets.Identity"/>, read back by
/// <see cref="AuditRenderer"/>) (at most 200 characters).</param>
/// <param name="Description">One plain sentence naming who and what (at most 300 characters). It holds no secret.</param>
/// <param name="SourceAddress">The client's address.</param>
public sealed record AuditEntry(
    string Action,
    string Outcome,
    string ActorKind,
    string? ActorId,
    string? ActorName,
    string? CameraId,
    string? Target,
    string Description,
    string? SourceAddress)
{
    /// <summary>Entries with the same non-null key within <see cref="FoldWithin"/> of the first become one row whose count grows.</summary>
    public string? FoldKey { get; init; }

    /// <summary>How long after the first entry of a key later ones fold into its row.</summary>
    public TimeSpan FoldWithin { get; init; }

    /// <summary>When it happened. <see cref="AuditLog.Write"/> sets it; an entry without it is stamped with the time its batch is written.</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>Where the audit log is written. Every task that audits something writes through this.</summary>
public interface IAuditLog
{
    /// <summary>Never blocks and never throws; a full queue (10,000) drops and counts.</summary>
    void Write(AuditEntry entry);
}

/// <summary>Makes an entry from a request.</summary>
public static class AuditContext
{
    /// <summary>
    /// The signed-in user, or the program the request was let in as, their name and the client address
    /// (<see cref="ClientAddress.Of"/>) as an entry's actor.
    /// </summary>
    public static AuditEntry Audit(this HttpContext context, string action, string description, string? cameraId = null, string outcome = "done", string? target = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(description);
        if (context.Program() is { } program)
        {
            return context.AuditAs(program, action, description, cameraId, outcome, target);
        }

        UserRecord? user = context.SignedInUser();
        return new AuditEntry(action, outcome, "user", user?.Id, user?.Name, cameraId, target, description, ClientAddress.Of(context)?.ToString());
    }

    /// <summary>The entry for <paramref name="user"/>, who is not (yet) the request's signed-in user: a sign-in, a first-run setup, an accepted invite.</summary>
    public static AuditEntry AuditAs(this HttpContext context, UserRecord user, string action, string description, string? cameraId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(user);
        return new AuditEntry(action, "done", "user", user.Id, user.Name, cameraId, null, description, ClientAddress.Of(context)?.ToString());
    }

    /// <summary>The entry for a program, let in or refused: its id finds its lines, whatever others have borne its name.</summary>
    public static AuditEntry AuditAs(this HttpContext context, ProgramCaller program, string action, string description, string? cameraId = null, string outcome = "done", string? target = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(program);
        return new AuditEntry(action, outcome, program.Module is null ? "token" : "module", program.Id, program.Name, cameraId, target, description, ClientAddress.Of(context)?.ToString());
    }

    /// <summary>Writes the entry. Nothing here waits for the disk, and nothing here throws: the audit is never why a request fails.</summary>
    public static void Record(this HttpContext context, AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            context.RequestServices.GetService<IAuditLog>()?.Write(entry);
        }
#pragma warning disable CA1031 // The request's work is never the audit's to stop.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Dropped.
        }
    }

    /// <summary>Writes an entry for whoever asks: the signed-in user, or the program.</summary>
    public static void Record(this HttpContext context, string action, string description, string? cameraId = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            context.Record(context.Audit(action, description, cameraId));
        }
#pragma warning disable CA1031 // The request's work is never the audit's to stop.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Dropped.
        }
    }
}
