using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Updates;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// Updates as an admin sees them (release plumbing, Task 8):
/// <list type="bullet">
/// <item><paramref name="Running"/>: this server's version, <c>X.Y.Z[-pre]+commit</c>;</item>
/// <item><paramref name="Note"/>: <c>development build: updates come from its own deploy</c> on a <c>0.0.0-*</c> build, which is never
/// offered a release; null otherwise;</item>
/// <item><paramref name="Channel"/> (<c>stable</c> or <c>beta</c>) and <paramref name="Check"/>: <c>updates.channel</c> and <c>updates.check</c>;</item>
/// <item><paramref name="LastCheck"/> and <paramref name="LastCheckResult"/>: when the version check last asked GitHub, and how it ended:
/// <c>ok</c>, <c>no-info</c> (a private repository, or a release without <c>release.json</c>) or <c>failed</c> (no answer, or a rate
/// limit: "Couldn't check for updates"); both null before the first check;</item>
/// <item><paramref name="Available"/>: the newest release above the running one on the channel, or null; kept through a failed check;</item>
/// <item><paramref name="Updater"/>: <c>absent</c>, <c>idle</c>, <c>busy</c> (<paramref name="UpdaterStep"/> names the step:
/// <c>requested</c> while the request waits, then the updater's own) or <c>failed</c>;</item>
/// <item><paramref name="LastResult"/>: how the last update ended, or null;</item>
/// <item><paramref name="ManualSteps"/>: what to do by hand for the release on offer, ready to copy, or null with none;</item>
/// <item><paramref name="LastAutomatic"/>: how the last update automatic updates asked for ended, from the updater's history (no
/// reason: that is in <paramref name="LastResult"/> while it is the last one), or null when there was none (Task 10).</item>
/// </list>
/// Never a token, a path or anything the updater could be told beyond a version.
/// </summary>
public sealed record UpdatesModel(
    string Running,
    string? Note,
    string Channel,
    bool Check,
    DateTimeOffset? LastCheck,
    string? LastCheckResult,
    UpdateOfferModel? Available,
    string Updater,
    string? UpdaterStep,
    UpdateResultModel? LastResult,
    string? ManualSteps,
    UpdateResultModel? LastAutomatic,
    string Auto);

/// <summary>The release to install: the version <c>GET updates</c> offers, <c>X.Y.Z[-pre]</c>.</summary>
public sealed record UpdateInstallRequest(string? Target);

/// <summary>
/// <c>GET updates</c>, <c>POST updates/check</c> (Check now, at most once a minute; 409 <c>check-off</c> while <c>updates.check</c> is
/// off, so nothing is sent) and <c>POST updates/install</c> (Update now: writes one request for the updater, audited with the admin who
/// asked). Admins only (<see cref="AccessAction.ChangeSystemSettings"/>). Every refusal is 409 <see cref="Problems.Update"/> with a reason.
/// </summary>
public static class UpdatesApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("updates", (UpdateCheck check, UpdaterLink link, SettingsStore settings, ControlOptions options) =>
                Results.Ok(Model(check, link, settings, options)))
            .WithName("GetUpdates").WithTags("Updates")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<UpdatesModel>();

        api.MapPost("updates/check", async (UpdateCheck check, UpdaterLink link, SettingsStore settings, ControlOptions options, CancellationToken cancellation) =>
            {
                CheckNowOutcome outcome = await check.CheckNowAsync(cancellation).ConfigureAwait(false);
                return outcome == CheckNowOutcome.Off
                    ? Refused("check-off", "The version check is off", "Turn on Check for updates first. While it is off, no request leaves the server.")
                    : Results.Ok(Model(check, link, settings, options));
            })
            .WithName("CheckForUpdates").WithTags("Updates")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<UpdatesModel>()
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapPost("updates/install", Install)
            .WithName("InstallUpdate").WithTags("Updates")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<UpdatesModel>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult Install(UpdateInstallRequest? body, HttpContext context, UpdateCheck check, UpdaterLink link, SettingsStore settings, ControlOptions options)
    {
        if (body?.Target is not { Length: > 0 } target)
        {
            return Problems.Invalid(new FieldError("target", "Give the version to install."));
        }

        if (check.IsDevelopmentBuild)
        {
            return Refused("development-build", "This is a development build", DevelopmentNote + ".");
        }

        UpdatesModel now = Model(check, link, settings, options);
        if (now.Available is not { } offered || !string.Equals(offered.Version, target, StringComparison.Ordinal))
        {
            return Refused("not-offered", "That release is not on offer", "Only the newest release the version check found can be installed. Check for updates, then try again.");
        }

        if (!offered.OneClick)
        {
            return offered.ManualReason == "updater-absent"
                ? Refused("updater-absent", "The updater is not running", "Turn on the updater, or update by hand.")
                : Refused("manual-only", "This release is installed by hand", "It is breaking, changes the compose file, or needs an earlier release first. Follow its release notes.");
        }

        UserRecord? user = context.SignedInUser();
        if (user is null)
        {
            return Refused("not-offered", "That release is not on offer", "Only a signed-in admin can ask for an update.");
        }

        UpdateRequestResult result = link.Request(target, user.Id);
        switch (result.Refusal)
        {
            case UpdateRequestRefusal.None:
                break;
            case UpdateRequestRefusal.Pending:
                return Refused("pending", "An update is already asked for", "The updater has not taken the earlier request yet.");
            case UpdateRequestRefusal.Busy:
                return Refused("busy", "An update is running", "Wait for it to end.");
            case UpdateRequestRefusal.Absent:
                return Refused("updater-absent", "The updater is not running", "Turn on the updater, or update by hand.");
            default:
                return Refused("not-offered", "That release is not on offer", "Only a version can be installed.");
        }

        string who = user.Name;
        context.RequestServices.GetRequiredService<IAuditLog>().Write(
            context.Audit(AuditActions.UpdateRequested, $"{who} asked to update Bullseye from {now.Running} to {target} (request {result.Id}).", target: result.Id));
        return Results.Ok(Model(check, link, settings, options));
    }

    internal static UpdatesModel Model(UpdateCheck check, UpdaterLink link, SettingsStore settings, ControlOptions options)
    {
        var resolved = settings.ResolveGlobal().Settings;
        UpdateCheckSnapshot snapshot = check.Snapshot;
        UpdaterView updater = link.Read();
        ProductVersion running = check.Running;
        UpdateOfferModel? offer = Offer(check, snapshot, updater, settings, options);
        UpdateResultModel? lastAutomatic = link.History()?.LastOrDefault(ended => ended.Automatic) is { } automatic
            ? new UpdateResultModel(automatic.State, automatic.From, automatic.To, null, automatic.At, Automatic: true)
            : null;
        return new UpdatesModel(
            running.ToString(),
            check.IsDevelopmentBuild ? DevelopmentNote : null,
            resolved.UpdatesChannel == UpdateChannel.Beta ? "beta" : "stable",
            resolved.UpdatesCheck,
            snapshot.LastCheck,
            snapshot.Result switch
            {
                CheckResult.Ok => "ok",
                CheckResult.NoInfo => "no-info",
                CheckResult.Failed => "failed",
                _ => null,
            },
            offer,
            updater.Presence,
            updater.Step,
            updater.LastResult,
            offer is null ? null : UpdateOffer.ManualSteps(snapshot.Available!, options.ComposeContract),
            lastAutomatic,
            resolved.UpdatesAuto switch { UpdateAuto.Off => "off", UpdateAuto.Install => "install", _ => "notify" });
    }

    /// <summary>
    /// The release offered, as <c>available</c> says it and as the schedule (<see cref="AutoUpdate"/>) takes it: the newest release above the
    /// running one that the version check found, on the channel now chosen (a release found on beta is not offered once the channel is
    /// stable again, before the next check says so), never on a development build.
    /// </summary>
    internal static UpdateOfferModel? Offer(UpdateCheck check, UpdaterView updater, SettingsStore settings, ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(check);
        return Offer(check, check.Snapshot, updater, settings, options);
    }

    // With the snapshot the caller read, so that the offer and the steps by hand are of one answer.
    private static UpdateOfferModel? Offer(UpdateCheck check, UpdateCheckSnapshot snapshot, UpdaterView updater, SettingsStore settings, ControlOptions options)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        UpdateChannel channel = settings.ResolveGlobal().Settings.UpdatesChannel;
        ProductVersion running = check.Running;
        return !check.IsDevelopmentBuild && snapshot.Available is { } release && release.Facts.Version > running
            && (channel == UpdateChannel.Beta || release.Facts.Version.Prerelease is null)
            ? UpdateOffer.Of(release, running, options.ComposeContract, updater.Presence != "absent")
            : null;
    }

    /// <summary>What <c>note</c> says on a <c>0.0.0-*</c> build (owner, PR 468).</summary>
    public const string DevelopmentNote = "development build: updates come from its own deploy";

    private static IResult Refused(string reason, string title, string detail) =>
        Problems.Of(StatusCodes.Status409Conflict, Problems.Update, title, detail, extensions: new Dictionary<string, object?> { ["reason"] = reason });
}
