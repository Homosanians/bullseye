using System.Globalization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.Time;
using Bullseye.Control.Host.Analysis;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Media;
using Bullseye.Control.Host.Store;
using Wire = Bullseye.Contracts.Media;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// One open problem on System, Health: the server event, whether a user dismissed it (a warning only; an error never is), how many episodes it
/// stands for and the seconds of recorded video it lost (one and zero for an event that is not a camera health problem).
/// </summary>
public sealed record HealthProblemModel(BoxEventModel Event, bool Dismissed, int Count, long LostSeconds);

/// <summary>The answer to <c>GET health/problems</c>.</summary>
public sealed record HealthProblemListModel(IReadOnlyList<HealthProblemModel> Items);

/// <summary>
/// What the top bar's health indicator shows: what is wrong right now, and how full the recordings
/// location is. Needs a session like every route but the session's own: it names cameras by id and
/// passes on the media core's messages. The container's health check is a route of its own,
/// <c>GET health/ready</c>, which needs no session and says nothing about any camera.
/// </summary>
public static class HealthApi
{
    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("health", (HttpContext context, HealthReport report, CameraStore cameras, AnalysisConfigurationPusher analysis, Events.OpenEvents openEvents) =>
                For(context.Principal(), WithoutDismissed(report.Now(analysis.Last), openEvents.Open()), cameras.List().Select(camera => camera.Id)))
            .WithName("GetHealth").WithTags("Health")

            // UseApp: any signed-in user, who is told of the cameras they may watch and of the recorder not answering, and
            // not of the rest of the box.
            .RequireAccess(AccessAction.UseApp)
            .Produces<HealthModel>();

        api.MapGet("health/problems", ListProblems)
            .WithName("ListHealthProblems").WithTags("Health")
            .WithDescription("System, Health's active list: the open server events, newest first. Left out: a health problem that has cleared and waits out health.merge_within (shown as ended), a recorder outage already told (quiet), and an event about a deleted camera. A dismissed warning is listed with dismissed: true.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<HealthProblemListModel>();

        api.MapPost("health/problems/{eventId}/dismiss", Dismiss)
            .WithName("DismissHealthProblem").WithTags("Health")
            .WithDescription("Dismisses an open warning: it leaves the health indicator and stays in the event history. It holds while the same event stays open (a relapse within health.merge_within too); a problem that opens anew after it ended shows again. 409 for an error, which cannot be dismissed; 404 when the event is not open.")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        // For the container's health check, which has no session. It says whether the control plane answers and
        // whether the media core does, and nothing else: no camera, address or version. It reads what the link last
        // saw and never waits for the media core, nor makes the link ask it. A media core that is away leaves the box
        // ready, as ruled: a runtime that restarts an unready container (autoheal) would stop the recording with it.
        api.MapGet("health/ready", (MediaLink link) => new ReadyModel(true, link.Reachable ? "answers" : "away"))
            .WithName("GetReady").WithTags("Health")
            .AllowWithoutSession()
            .Produces<ReadyModel>();

        // For the update gate (--update-check), run inside the container by the updater: the version, the database's schema, whether the
        // media core answers and runs this database's configuration, and the cameras whose main stream is receiving. It answers only the
        // loopback with this start's token (UpdateToken), and everything else, a wrong token from 127.0.0.1 included, gets the 404 of a
        // route that is not there: a reverse proxy on the same machine makes outside callers look like the loopback. Not in the API's
        // document: it is the container's own, not the app's.
        api.MapGet("health/update", async (HttpContext context, UpdateToken token, MediaLink link, ControlDatabase database, ControlOptions options, IAiHost ai) =>
                IsUpdateGate(context, token)
                    ? Results.Ok(UpdateFactsOf(link, database) with { Ai = await ExternalAiOfAsync(options, ai, context.RequestAborted).ConfigureAwait(false) })
                    : Results.NotFound())
            .AllowWithoutSession()
            .ExcludeFromDescription();
    }

    /// <summary>A request from the loopback that carries this start's update token, once.</summary>
    internal static bool IsUpdateGate(HttpContext context, UpdateToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(token);
        return ClientAddress.Of(context) is { } from && System.Net.IPAddress.IsLoopback(from)
            && context.Request.Headers.TryGetValue(UpdateToken.Header, out Microsoft.Extensions.Primitives.StringValues presented)
            && presented.Count == 1 && token.Matches(presented[0]);
    }

    /// <summary>
    /// A separate AI host (<see cref="ControlOptions.AiAddress"/>) and the contract revision it reports now, asked within
    /// <see cref="UpdateGate.AiProbeTimeout"/> whether or not a camera uses the detector; its contract is null when it does not answer. Null for the AI host in the image: it is updated with it.
    /// </summary>
    internal static async Task<UpdateAiFacts?> ExternalAiOfAsync(ControlOptions options, IAiHost ai, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(ai);
        if (options.AiAddress is not { } address)
        {
            return null;
        }

        int? contract = await ai.ContractRevisionAsync(UpdateGate.AiProbeTimeout, cancellation).ConfigureAwait(false);
        return new UpdateAiFacts(address.GetLeftPart(UriPartial.Authority), contract);
    }

    /// <summary>What the update gate weighs, read from what the media link last saw: it never makes the link ask the media core.</summary>
    internal static UpdateFacts UpdateFactsOf(MediaLink link, ControlDatabase database)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(database);
        Wire.StatusReply? status = link.Reachable ? link.LastStatus : null;
        string[] recording = status is null
            ? []
            : [.. status.Streams
                .Where(stream => stream.Role == Wire.StreamRole.Main && stream.State == Wire.StreamStatusState.Receiving)
                .Select(stream => stream.CameraId)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)];

        // The running process migrated the database to its own schema at start, and refuses one newer than that.
        return new UpdateFacts(ProductVersion.Current.ToString(), ControlDatabase.Migrations.Count, status is null ? "away" : "answers",
            status is not null && status.AppliedVersion == database.ConfigVersion, recording);
    }

    /// <summary>
    /// Health as <paramref name="who"/> may see it. An admin sees all of it. Anyone else keeps an alert about a camera they may
    /// watch and the recorder not answering (their live view stops with it), and drops every other alert, the camera-less ones
    /// too; the status is that of the alerts kept, so a dropped error does not colour it. The storage figures stay (they are the
    /// box's), without the per-stream rows of cameras the user may not watch.
    /// </summary>
    internal static HealthModel For(Principal? who, HealthModel health, IEnumerable<string> cameraIds)
    {
        ArgumentNullException.ThrowIfNull(health);
        if (who?.User.Role == Role.Admin)
        {
            return health;
        }

        bool MayWatch(string? camera) => camera is not null && AccessControl.Decide(who, AccessAction.ViewLive, camera).Allowed;
        bool MayPlay(string? camera) => camera is not null && AccessControl.Decide(who, AccessAction.ViewRecordings, camera).Allowed;
        List<HealthAlertModel> kept = [.. health.Alerts.Where(alert => alert.Kind == AlertKinds.MediaCoreUnreachable || MayWatch(alert.CameraId))];
        string status = kept.Exists(alert => alert.Severity == "error") ? "error" : kept.Exists(alert => alert.Severity != "info") ? "warning" : "ok";
        StorageHealthModel? storage = health.Storage is { } figures
            ? figures with
            {
                // Footage facts (what a stream holds, how far back it reaches) are for whoever may play footage back: a row per camera they may,
                // and the box-wide reach only when they may play back at least one camera. TotalDays is the configured setting and stays.
                Streams = [.. figures.Streams.Where(stream => MayPlay(stream.CameraId))],
                DeletedCameras = [.. figures.DeletedCameras.Where(camera => MayPlay(camera.CameraId))],
                ReachDays = cameraIds.Any(MayPlay) ? figures.ReachDays : null,
            }
            : null;
        return new HealthModel(status, kept, storage);
    }

    /// <summary>
    /// Health without the warnings a user dismissed: an alert whose open server event is dismissed (<see cref="HealthData.IsDismissed"/>) leaves the
    /// indicator, and the status is that of the alerts kept. Done here, at the route, and never in <see cref="HealthReport.Now"/>: the alerts kept as
    /// events (<see cref="Health.HealthAlertEvents"/>) read that, and an alert gone from it would end its event.
    /// </summary>
    internal static HealthModel WithoutDismissed(HealthModel health, IEnumerable<BoxEvent> open)
    {
        ArgumentNullException.ThrowIfNull(health);
        HashSet<(string Kind, string? Camera, string? Module)> dismissed = [.. open
            .Where(e => e.Source == EventSources.System && HealthData.IsDismissed(e))
            .Select(e => (Kind: AlertKindOf(e), e.CameraId, Module: e.Data.GetValueOrDefault(Health.HealthAlertEvents.FromModule)))
            .Where(each => each.Kind is not null)
            .Select(each => (each.Kind!, each.CameraId, each.Module))];
        if (dismissed.Count == 0)
        {
            return health;
        }

        List<HealthAlertModel> kept = [.. health.Alerts.Where(alert => alert.Severity == "error" || !dismissed.Contains((alert.Kind, alert.CameraId, alert.ModuleId)))];
        string status = kept.Exists(alert => alert.Severity == "error") ? "error" : kept.Exists(alert => alert.Severity != "info") ? "warning" : "ok";
        return health with { Status = status, Alerts = kept };
    }

    /// <summary>The health alert an open server event stands for: the alert it was kept from, a storage alert by its key, or a health kind's own.</summary>
    private static string? AlertKindOf(BoxEvent e) =>
        e.Data.TryGetValue(Health.HealthAlertEvents.FromAlert, out string? alert) ? alert
        : e.Kind == SystemEventKinds.StorageProblem ? e.Data.GetValueOrDefault(Events.OpenEvents.KeyName)
        : SystemEventKinds.Health.Contains(e.Kind) ? e.Kind.Replace('_', '-')
        : null;

    /// <summary>
    /// The open server events for System, Health, newest first: not a cleared health problem waiting out <c>health.merge_within</c>, not a recorder
    /// outage already told (quiet), not about a deleted camera.
    /// </summary>
    private static IResult ListProblems(Events.OpenEvents openEvents, CameraStore cameras)
    {
        HashSet<string> ids = [.. cameras.List().Select(camera => camera.Id)];
        return Results.Ok(new HealthProblemListModel([.. openEvents.Open()
            .Where(e => e.Source == EventSources.System && e.EndUtc is null && !HealthData.IsCleared(e)
                && !(e.Kind == SystemEventKinds.RecorderUnreachable && e.Data.ContainsKey(OutageData.Quiet))
                && (e.CameraId is null || ids.Contains(e.CameraId)))
            .OrderByDescending(e => e.StartUtc).ThenByDescending(e => e.Id, StringComparer.Ordinal)
            .Select(e => new HealthProblemModel(EventsApi.Model(e), HealthData.IsDismissed(e), EventsApi.HealthCount(e), EventsApi.HealthLost(e)))]));
    }

    /// <summary>Marks an open warning dismissed by the user, published as an update that tells no one (no trigger opens on these facts).</summary>
    private static IResult Dismiss(string eventId, HttpContext context, Events.OpenEvents openEvents, TimeProvider time)
    {
        if (context.Principal() is not { } who)
        {
            return Problems.NoSession();
        }

        if (openEvents.Open().FirstOrDefault(e => e.Id == eventId) is not { Source: EventSources.System } open
            || HealthData.IsCleared(open)
            || !open.Data.TryGetValue(Events.OpenEvents.KeyName, out string? key))
        {
            return Problems.Missing("The open problem");
        }

        // Decided again under the events' lock: the snapshot above may be stale (ended, a new episode, grown into an error).
        (Events.MarkOutcome outcome, BoxEvent? now) = openEvents.Mark(
            open.Source,
            open.Kind,
            open.CameraId,
            key,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HealthData.DismissedBy] = who.User.Id,
                [HealthData.DismissedAt] = time.GetUtcNow().ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            },
            open.Id,
            e => e.Severity != EventSeverity.Error && !HealthData.IsCleared(e));
        return outcome switch
        {
            Events.MarkOutcome.Marked => Results.NoContent(),
            Events.MarkOutcome.Refused when now is { Severity: EventSeverity.Error } =>
                Problems.Of(StatusCodes.Status409Conflict, Problems.CannotDismissError, "An error cannot be dismissed."),
            _ => Problems.Missing("The open problem"),
        };
    }
}

/// <summary>
/// Puts health together from what the media link knows (never waiting for the media core), the
/// stored cameras and the stored settings. Every alert has a kind from <see cref="AlertKinds"/> or
/// one the media core sent, a message in plain words that holds no address and no login, and the
/// camera's id or null. An alert's <c>since</c> is when the media core says it began, or else when
/// this report first saw it; an alert that goes away and comes back starts again.
/// </summary>
public sealed class HealthReport(MediaLink link, CameraStore cameras, SettingsStore settings, ControlDatabase database, TimeProvider time, Ptz.PtzStopAlerts? ptzStops = null, Time.CameraClockWatch? clocks = null, CaseStore? cases = null, Events.CameraEventPaths? eventPaths = null, CameraStates? states = null, Notifications.MailFailureAlerts? mailFailures = null, AiLoad.AiLoadSampler? aiLoad = null, Events.OpenEvents? openEvents = null, LogDatabase? logs = null)
{
    private readonly Lock _gate = new();
    private Dictionary<(string Kind, string? Camera, string? Module), DateTimeOffset> _seen = [];

    /// <summary>Health now. <paramref name="analysis"/> is the AI host's answer to the last configuration push, which may refuse the model or cameras.</summary>
    public HealthModel Now(ApplyOutcome? analysis = null)
    {
        MediaLinkSnapshot known = link.Snapshot;
        DateTimeOffset now = time.GetUtcNow();
        var alerts = new List<GatheredAlert>();
        Wire.StatusReply? status = known.Reachable ? known.Status : null;
        StoredSettings stored = settings.Snapshot();
        IReadOnlyList<CameraRecord> all = cameras.List();
        HashSet<string> ids = [.. all.Select(camera => camera.Id)];

        if (status is null)
        {
            alerts.Add((AlertKinds.MediaCoreUnreachable, true, "The recorder process does not answer. Recording may still be running; live view, playback and changes are not available.", null, known.UnreachableSince));
        }
        else
        {
            foreach (Wire.Alert alert in status.Alerts.Where(alert => alert.Kind.Length > 0 && !Media.SpaceLimitAlerts.Hidden(alert, status, settings)))
            {
                string message = alert.Message.Length > 0 ? alert.Message : "The recorder reports a problem.";
                DateTimeOffset? since = alert.SinceUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(alert.SinceUnixMs) : null;

                // A camera is named only by the id of a device that exists: the web app looks the name up by it.
                // Another id (a deleted camera's footage, say) is left out; the message still says what is wrong.
                alerts.Add((alert.Kind, alert.Severity == Wire.AlertSeverity.Error, message, ids.Contains(alert.CameraId) ? alert.CameraId : null, since));
            }
        }

        HashSet<string> runsSomething = status is null ? [] : [.. status.Streams.Select(stream => stream.CameraId), .. status.Cameras.Where(camera => camera.HasRunsVersion).Select(camera => camera.CameraId)];
        foreach (string id in known.NeedsLogin.Where(ids.Contains).Order(StringComparer.Ordinal))
        {
            string message = CameraAttention.LoginMessage(runsSomething.Contains(id));
            alerts.Add((AlertKinds.CameraNeedsLogin, true, message, id, null));
        }

        PushResult? push = known.LastPush;

        if (push is { Outcome: PushOutcome.Refused })
        {
            alerts.Add((AlertKinds.ConfigurationRefused, true, $"The recorder refused the configuration and goes on with what it ran: {push.Reason}", null, push.At));
        }

        if (status is not null)
        {
            AddCameraAlerts(alerts, (Wire.StatusReply)status, push, known, ids);
            if (cases is not null && !Wire.ContractRevision.KeepsLockedFootage(status) && cases.HasLockedClips())
            {
                alerts.Add((AlertKinds.CaseLocksUnsupported, false, "The recorder is too old to keep the footage of cases: it ignores the lock, so it may delete that footage as it ages out. Update the recorder.", null, null));
            }

            // Under the automatic (space) retention the box manages the proportion itself, so "not enough space for the days
            // asked" can never be true: it belongs to the fixed-days strategy alone.
            if (stored.ResolveGlobal().Settings.RetentionStrategy == RetentionStrategy.Days
                && status.Storage is { HasReachDays: true } figures
                && !status.Alerts.Any(alert => alert.Kind == AlertKinds.RetentionLimitNotMet))
            {
                int totalDays = stored.ResolveGlobal().Settings.RetentionTotalDays;
                if (figures.ReachDays < totalDays)
                {
                    alerts.Add((AlertKinds.RetentionTargetNotMet, false, string.Create(CultureInfo.InvariantCulture, $"The space limit holds about {Math.Floor(figures.ReachDays):0} days of footage; {totalDays} are asked for."), null, null));
                }
            }
        }

        if (known.ReplacementHeld is { } hold)
        {
            string why = hold.AnotherControlPlane
                ? "Another control plane is pushing its configuration to this recorder."
                : string.Create(CultureInfo.InvariantCulture, $"The recorder runs a newer configuration than this database knows (restored from a backup, or made anew), and this database's would stop recording {hold.WouldStop.Count} camera(s).");
            alerts.Add((AlertKinds.ConfigurationReplacementHeld, true, why + " Nothing is changed on the recorder until an admin confirms the replacement (POST api/v1/media/replace).", null, hold.Since));
        }

        if (known.DatabaseBehindAt is { } replaced)
        {
            alerts.Add((AlertKinds.DatabaseBehindMediaCore, false, "The recorder ran a newer configuration than this database knew (it was restored from a backup or made anew). The database's cameras and settings replaced it; cameras it does not list stopped recording, and their footage stays.", null, replaced));
        }

        foreach (string? scope in stored.Unreadable.Select(problem => problem.CameraId).Distinct())
        {
            alerts.Add((AlertKinds.SettingsUnreadable, false, "Part of the stored settings cannot be read and is not used. Saving those settings again replaces it.", scope, null));
        }

        foreach (CameraRecord damaged in all.Where(camera => camera.Problem is not null))
        {
            alerts.Add((AlertKinds.CameraRecordDamaged, false, "Part of this camera's stored record cannot be read and is shown without it.", damaged.Id, null));
        }

        foreach (CameraRecord changed in all.Where(camera => camera.OfferedCertificate is not null))
        {
            // Under "Require a trusted certificate" a certificate the box does not trust is refused for the
            // setting, even the one a user trusted before: that is not a change, and trusting it again fails.
            bool samePin = changed.Certificate is { } pin && string.Equals(pin.Sha256, changed.OfferedCertificate!.Sha256, StringComparison.Ordinal);
            if (samePin || (changed.Certificate is null && stored.Resolve(changed.Id).Settings.TlsTrust == CameraTlsTrust.RequireTrusted))
            {
                alerts.Add((AlertKinds.CameraCertificateUntrusted, false, "The setting requires a certificate from an authority this server trusts, and this camera presents another one, so Bullseye does not connect to its ONVIF service. Recording goes on. Give the camera a trusted certificate, or set its certificate trust to \"Trust on first use\" in the camera's settings.", changed.Id, null));
                continue;
            }

            string message = CameraAttention.CertificateMessage(changed.Certificate is not null);
            alerts.Add((AlertKinds.CameraCertificateChanged, false, message, changed.Id, null));
        }

        foreach ((string cameraId, DateTimeOffset since) in ptzStops?.Current() ?? [])
        {
            if (ids.Contains(cameraId))
            {
                alerts.Add((AlertKinds.PtzStopFailing, false, "A stop could not be sent to this camera for a minute. If it is moving, it may keep moving: check the camera and its network. Bullseye keeps trying.", cameraId, since));
            }
        }

        // A camera's clock: its name and what is wrong, never the camera's own words or its address.
        foreach (CameraRecord camera in all)
        {
            if (clocks?.StatusOf(camera.Id) is not { } clock)
            {
                continue;
            }

            if (clock is { State: ClockState.Drifting, Offset: { } offset })
            {
                alerts.Add((AlertKinds.CameraClockDrift, false, Time.ClockWords.DriftAlert(camera.Name, offset, clock.MeasuredAt), camera.Id, null));
            }
            else if (clock.State == ClockState.Refused)
            {
                alerts.Add((AlertKinds.CameraClockRefused, false, $"The server could not set the clock of {camera.Name}. {clock.Problem}", camera.Id, null));
            }
        }

        foreach ((string cameraId, DateTimeOffset since) in eventPaths?.Failing() ?? [])
        {
            if (ids.Contains(cameraId))
            {
                alerts.Add((AlertKinds.CameraEventsFailing, false, "This camera's events have stopped coming in and the server cannot subscribe again. Recording is not affected. Bullseye keeps trying.", cameraId, since));
            }
        }

        // A camera that is not coming through, by the state the Devices page shows (one source): one that was sending and
        // stopped is a problem at once (a warning, then an error after health.stream_down_after); one that never connected
        // is only starting up until that delay passes, then it is offline as well.
        if (states is not null && status is not null)
        {
            HashSet<string> explained = [.. alerts.Where(alert => alert.Kind is AlertKinds.CameraRefused or AlertKinds.CameraNotRecorded or AlertKinds.CameraNeedsLogin && alert.Camera is not null).Select(alert => alert.Camera!)];
            foreach (CameraRecord camera in all.Where(camera => !explained.Contains(camera.Id)))
            {
                DeviceModel device = states.Model(camera, known, stored.Resolve(camera.Id).Settings);
                if (device.Status == "unreachable")
                {
                    alerts.Add((AlertKinds.CameraOffline, true, device.Dropped ? $"{camera.Name} stopped sending video and has not come back." : $"{camera.Name} is not sending video.", camera.Id, null));
                }
                else if (device.Dropped)
                {
                    alerts.Add((AlertKinds.CameraReconnecting, false, $"{camera.Name} stopped sending video. Bullseye keeps trying to reconnect.", camera.Id, null));
                }
            }
        }

        // The logs database refused at the start (architecture review, 2026-12-02): kept as it is, and what is built on it is off.
        if (logs?.Problem is { } refused)
        {
            alerts.Add((AlertKinds.LogsDatabaseRefused, true, $"The event and audit log database (logs.sqlite) is not in use: {refused}. It is kept as it is, and nothing in it is deleted. Events, faces, background analysis and the audit log are off; recording, live view and playback go on. Run the release that wrote it, or put back the copy taken before an update, as the documentation on going back to an earlier release says.", null, null));
        }

        AddAnalysisAlerts(alerts, analysis, stored, all);

        if (mailFailures?.Current() is { } mail)
        {
            alerts.Add((AlertKinds.MailFailing, false, "Mail could not be sent three times in a row. " + Notifications.MailTexts.Describe(mail.Last) + " Check the mail server in the notification settings.", null, mail.Since));
        }

        // AI load (2026-11-15): a module whose job does not return, or that runs far over its usual load, through this one alarm path.
        foreach (AiLoad.AiLoadTrouble trouble in aiLoad?.Troubles ?? [])
        {
            // Each names its module (Module), as a camera's problem names its camera: two modules are two problems, never one.
            alerts.Add(trouble.Stuck
                ? new GatheredAlert(AlertKinds.AiModuleStuck, true, $"{trouble.Name} has a job that does not return, so it takes no more work. Detection and recording go on. Restarting the AI service frees it; System, AI load shows its figures.", null, trouble.Since, trouble.Source)
                : new GatheredAlert(AlertKinds.AiModuleOverUsual, false, $"{trouble.Name} has worked far more than its usual live load for the last 10 minutes. System, AI load shows its figures.", null, null, trouble.Source));
        }

        AddHealthProblems(alerts, ids);
        List<HealthAlertModel> models = Stamp(alerts, now);
        string worst = models.Exists(alert => alert.Severity == "error") ? "error" : models.Exists(alert => alert.Severity != "info") ? "warning" : "ok";
        StorageHealthModel? storage = status?.Storage is { } space
            ? new StorageHealthModel(
                space.LimitBytes,
                space.UsedBytes,
                space.HasFilesystemBytes ? space.FilesystemBytes : null,
                space.HasReachDays ? Math.Round(space.ReachDays, 1) : null,
                stored.ResolveGlobal().Settings.RetentionTotalDays,
                space.LimitCapped)
            {
                Strategy = space.Strategy == Wire.RetentionStrategy.Space ? "space" : "days",
                Streams = [.. space.Estimates.Select(estimate => new StreamEstimateModel(
                    estimate.CameraId,
                    estimate.Role == Wire.StreamRole.Main ? "main" : "sub",
                    estimate.BudgetBytes,
                    estimate.UsedBytes,
                    estimate.HasDailyBytes ? Math.Round(estimate.DailyBytes) : null,
                    estimate.HasEstimatedDays ? Math.Round(estimate.EstimatedDays, 2) : null,
                    estimate.HasOldestUnixMs ? DateTimeOffset.FromUnixTimeMilliseconds(estimate.OldestUnixMs) : null,
                    estimate.Settled)
                {
                    EventBytesPerDay = estimate.HasEventDailyBytes ? Math.Round(estimate.EventDailyBytes) : null,
                    EventUsedBytes = estimate.HasEventUsedBytes ? estimate.EventUsedBytes : null,
                    EventOldest = estimate.HasEventOldestUnixMs ? DateTimeOffset.FromUnixTimeMilliseconds(estimate.EventOldestUnixMs) : null,
                    ContinuousOldest = estimate.HasContinuousOldestUnixMs ? DateTimeOffset.FromUnixTimeMilliseconds(estimate.ContinuousOldestUnixMs) : null,
                    Provisional = estimate.Provisional,
                })],
                DeletedCameras = DeletedWithFootage(space.Estimates),
                AudioSpaceFreed = space.HasAudioSpaceFreed ? space.AudioSpaceFreed : null,
                LockedBytes = space.HasLockedBytes ? space.LockedBytes : null,
                CasesOnlyBytes = space.HasCasesOnlyBytes ? space.CasesOnlyBytes : null,
            }
            : null;
        return new HealthModel(worst, models, storage, database.SiteId());
    }

    /// <summary>
    /// The open health problems (system events of <see cref="SystemEventKinds.Health"/>) that hold now: not cleared and waiting out
    /// <c>health.merge_within</c>, and not dismissed. One the computed alerts already name for the camera is not listed twice.
    /// </summary>
    private void AddHealthProblems(List<GatheredAlert> alerts, HashSet<string> ids)
    {
        if (openEvents is null)
        {
            return;
        }

        HashSet<(string, string?)> named = [.. alerts.Select(alert => (alert.Kind, alert.Camera))];
        foreach (BoxEvent open in openEvents.Open().Where(e => e.Source == EventSources.System && SystemEventKinds.Health.Contains(e.Kind)))
        {
            if (HealthData.IsCleared(open) || HealthData.IsDismissed(open)
                || (open.CameraId is { } camera && !ids.Contains(camera)))
            {
                continue;
            }

            string kind = open.Kind.Replace('_', '-');
            if (named.Add((kind, open.CameraId)))
            {
                alerts.Add((kind, open.Severity == EventSeverity.Error, open.Message, open.CameraId, open.StartUtc));
            }
        }
    }

    /// <summary>The deleted cameras the media core still reports footage of, with the name each had when it was deleted.</summary>
    private List<DeletedCameraModel> DeletedWithFootage(IEnumerable<Wire.StreamEstimate> estimates)
    {
        var withFootage = new HashSet<string>(estimates.Select(estimate => estimate.CameraId), StringComparer.Ordinal);
        return withFootage.Count == 0
            ? []
            : [.. cameras.RetiredIds().Where(retired => withFootage.Contains(retired.Id)).Select(retired => new DeletedCameraModel(retired.Id, retired.Name, retired.RetiredUtc))];
    }

    /// <summary>
    /// What the AI host refused at the last push: the model (one alert, naming the model and the cameras with detection on, which go on with
    /// the model it had) and each camera whose analysis settings it refused.
    /// </summary>
    private static void AddAnalysisAlerts(List<GatheredAlert> alerts, ApplyOutcome? analysis, StoredSettings stored, IReadOnlyList<CameraRecord> all)
    {
        if (analysis is null)
        {
            return;
        }

        if (analysis.RefusedModel is { Length: > 0 } model)
        {
            string[] detecting = [.. all.Where(camera => stored.Resolve(camera.Id).Settings.DetectionEnabled).Select(camera => camera.Name)];
            string affected = detecting.Length == 0
                ? "No camera has detection on."
                : $"Detection on {string.Join(", ", detecting)} goes on with the model it had.";
            alerts.Add((AlertKinds.AiModelRefused, false, $"The AI host refused the detector model {model}, or did not load it in time. {affected} See Settings, Intelligence.", null, null));
        }

        foreach (CameraRecord camera in all.Where(camera => analysis.RefusedCameras.Contains(camera.Id, StringComparer.Ordinal)))
        {
            alerts.Add((AlertKinds.AiModelRefused, false, $"The AI host refused the analysis settings of {camera.Name}, so it does not look for objects on it. See Settings, Intelligence.", camera.Id, null));
        }
    }

    /// <summary>Cameras that do not run what they were asked to: refused by the media core, or not there at all.</summary>
    private void AddCameraAlerts(List<GatheredAlert> alerts, Wire.StatusReply status, PushResult? push, MediaLinkSnapshot known, HashSet<string> ids)
    {
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Wire.CameraState camera in status.Cameras.Where(camera => camera.RefusedReason.Length > 0))
        {
            refused[camera.CameraId] = camera.HasRunsVersion
                ? string.Create(CultureInfo.InvariantCulture, $"The recorder refused this camera's new settings and goes on with those of version {camera.RunsVersion}: {camera.RefusedReason}")
                : $"The recorder refused this camera's settings and does not run it: {camera.RefusedReason}";
        }

        // A media core older than the per-camera states says it only in its answer to the push.
        if (status.Cameras.Count == 0 && push is { Outcome: PushOutcome.Applied or PushOutcome.Superseded })
        {
            foreach (CameraRefusal refusal in push.Refused)
            {
                refused.TryAdd(refusal.CameraId, $"The recorder refused this camera's settings: {refusal.Reason}");
            }
        }

        // A camera kept as it runs is reported with a reason too; its own alert (needs its login) says it.
        foreach ((string id, string message) in refused.Where(entry => ids.Contains(entry.Key) && !known.NeedsLogin.Contains(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            alerts.Add((AlertKinds.CameraRefused, true, message, id, null));
        }

        // Only once the media core runs this database's version: before that, a new camera is simply not pushed yet.
        if (status.AppliedVersion != database.ConfigVersion || push is { Outcome: PushOutcome.Refused })
        {
            return;
        }

        HashSet<string> present = [.. status.Cameras.Select(camera => camera.CameraId), .. status.Streams.Select(stream => stream.CameraId)];
        foreach (string id in ids.Where(id => !present.Contains(id) && !refused.ContainsKey(id) && !known.NeedsLogin.Contains(id)).Order(StringComparer.Ordinal))
        {
            alerts.Add((AlertKinds.CameraNotRecorded, true, "The recorder runs the current configuration and has nothing of this camera.", id, null));
        }
    }

    private List<HealthAlertModel> Stamp(List<GatheredAlert> alerts, DateTimeOffset now)
    {
        lock (_gate)
        {
            var seen = new Dictionary<(string, string?, string?), DateTimeOffset>();
            var models = new List<HealthAlertModel>(alerts.Count);
            foreach ((string kind, bool error, string message, string? camera, DateTimeOffset? since, string? module) in alerts)
            {
                DateTimeOffset first = since ?? (_seen.TryGetValue((kind, camera, module), out DateTimeOffset earlier) ? earlier : now);
                seen.TryAdd((kind, camera, module), first);
                string severity = error ? "error" : string.Equals(kind, AlertKinds.RetentionShortHistory, StringComparison.Ordinal) ? "info" : "warning";
                models.Add(new HealthAlertModel(kind, severity, message, camera, first, module));
            }

            _seen = seen;
            return models;
        }
    }
}

/// <summary>
/// One alert as the health report gathers it: its kind, whether it is an error, its message, the camera it is of, since when (null: since it was
/// first seen), and the module it is of (an AI module's problem). A camera's or a module's id is part of what tells two alerts of a kind apart.
/// </summary>
internal readonly record struct GatheredAlert(string Kind, bool Error, string Message, string? Camera, DateTimeOffset? Since, string? Module = null)
{
    public static implicit operator GatheredAlert((string Kind, bool Error, string Message, string? Camera, DateTimeOffset? Since) alert) =>
        new(alert.Kind, alert.Error, alert.Message, alert.Camera, alert.Since);
}
