using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>One row of the signed-in user's matrix as the API gives it.</summary>
/// <param name="Group"><c>system</c>, <c>cameras</c>, <c>onvif_profile_t</c>, <c>onvif_profile_m</c>, <c>server_analytics</c> (our detector's own rows,
/// which events alerted before the alert rules still read) or <c>alert_rules</c> (one row per alert rule).</param>
/// <param name="PushAvailable">False when the user has no way to be pushed to; <paramref name="UnavailableReason"/> says why.</param>
/// <param name="UnavailableReason">Plain words about what is missing; null when both channels can reach the user.</param>
/// <param name="RecordedOff">True for a camera-event row whose type is not detected (<c>events.record.*</c>) on any camera the user may see: such a type makes no event, so nothing can be notified about it. With no such camera, the global settings decide. False for every other row.</param>
/// <param name="AlertOff">True for a camera-event row whose type is detected but is not an Alert (<c>events.counted</c>) on every camera the user may see: its events never notify (<see cref="CameraEventReach"/>, the dispatcher's own check). With no such camera, the global settings decide. False when <paramref name="RecordedOff"/> is true, and for every other row.</param>
/// <param name="Cameras">How many cameras the user may see: what <paramref name="RecordedOffCameras"/> and <paramref name="AlertOffCameras"/> count out of. 0 for a row that is not a camera event.</param>
/// <param name="RecordedOffCameras">Of those cameras, how many do not detect the type (their own setting or the global one they follow).</param>
/// <param name="AlertOffCameras">Of those cameras, how many detect the type but do not make it an Alert.</param>
/// <param name="Name">An alert rule's row (<c>alert_rule.&lt;id&gt;</c>, group <c>alert_rules</c>): the rule's name; null for every other row.</param>
public sealed record NotificationRuleModel(
    string Trigger,
    string Group,
    bool Push,
    bool Email,
    bool PushAvailable,
    bool EmailAvailable,
    string? UnavailableReason,
    bool RecordedOff,
    bool AlertOff,
    int Cameras,
    int RecordedOffCameras,
    int AlertOffCameras,
    string? Name = null);

/// <summary>The answer of <c>GET</c> and <c>PUT notifications/rules</c>.</summary>
public sealed record NotificationRulesModel(IReadOnlyList<NotificationRuleModel> Rules, CameraScopeModel Cameras);

/// <summary>One row sent by the web app.</summary>
public sealed record NotificationRuleRequest(string? Trigger, bool? Push, bool? Email);

/// <summary>The body of <c>PUT notifications/rules</c>.</summary>
public sealed record SaveNotificationRulesRequest(IReadOnlyList<NotificationRuleRequest>? Rules, CameraScopeModel? Cameras);

/// <summary>The body of <c>POST notifications/test</c>.</summary>
public sealed record TestNotificationRequest(string? Channel);

/// <summary>The answer of <c>POST notifications/test</c>.</summary>
public sealed record TestNotificationModel(int Sent, int Failed, string? Problem);

/// <summary>
/// What the signed-in user is told about (D7): their own matrix and camera filter, and a test button. Every route is for the
/// signed-in user's own settings and nobody else's; none takes a user id. The push routes (Task 17) and the mail server (Task 16)
/// are mapped by their own tasks. The system rows are for admins: a non-admin neither sees them nor may save one.
/// </summary>
public static class NotificationsApi
{
    public const int MaxBodyBytes = 64 * 1024;

    public const string CamerasGroup = "cameras";
    public const string SystemGroup = "system";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Notifications");

        group.MapGet("notifications/rules", GetRules)
            .RequireAccess(AccessAction.UseApp)
            .WithName("GetNotificationRules")
            .Produces<NotificationRulesModel>();

        group.MapPut("notifications/rules", SaveRulesAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("SaveNotificationRules")
            .TakesJson<SaveNotificationRulesRequest>()
            .Produces<NotificationRulesModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("notifications/test", TestAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("TestNotification")
            .TakesJson<TestNotificationRequest>()
            .Produces<TestNotificationModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    /// <summary>The group a trigger is listed under.</summary>
    public static string GroupOf(string trigger) => NotificationTriggers.GroupOf(trigger);

    private static IResult GetRules(HttpContext context, NotificationStore store)
    {
        UserRecord user = context.SignedInUser()!;
        return Results.Ok(Describe(context, store, user));
    }

    private static async Task<IResult> SaveRulesAsync(HttpContext context, NotificationStore store, CameraStore cameras)
    {
        JsonBody.Read<SaveNotificationRulesRequest> body = await JsonBody.ReadAsync<SaveNotificationRulesRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        UserRecord user = context.SignedInUser()!;
        bool isAdmin = user.Role == Role.Admin;
        SaveNotificationRulesRequest request = body.Value!;
        var errors = new List<FieldError>();

        var sent = new Dictionary<string, RuleSetting>(StringComparer.Ordinal);
        if (request.Rules is null)
        {
            errors.Add(new FieldError("rules", "Send the rules to save."));
        }
        else
        {
            HashSet<string> known = [.. NotificationTriggers.All, .. store.Rules(user.Id, isAdmin).Select(row => row.Trigger)];
            foreach (NotificationRuleRequest row in request.Rules)
            {
                if (row?.Trigger is null || !known.Contains(row.Trigger))
                {
                    errors.Add(new FieldError("rules", "A rule names a notification that does not exist."));
                }
                else if (row.Push is null || row.Email is null)
                {
                    errors.Add(new FieldError("rules", "Each rule says whether to push and whether to e-mail."));
                }
                else if (!NotificationRules.IsListedFor(isAdmin, row.Trigger))
                {
                    errors.Add(new FieldError("rules", "Only an admin sets the notifications about the whole server."));
                }
                else if (!sent.TryAdd(row.Trigger, new RuleSetting(row.Trigger, row.Push.Value, row.Email.Value)))
                {
                    errors.Add(new FieldError("rules", "Each notification appears once."));
                }
            }
        }

        CameraScope? scope = null;
        if (request.Cameras is null)
        {
            errors.Add(new FieldError("cameras", "Choose the cameras to be told about."));
        }
        else
        {
            scope = ReadScope(request.Cameras, cameras, context.Principal()!, errors);
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors.DistinctBy(error => (error.Path, error.Message))]);
        }

        // The rows not sent keep what they are now. Only the rows that differ from the defaults are stored, so that a row the user
        // never changed follows the defaults of a later release. A user keeps no row they are not listed for.
        Dictionary<string, RuleSetting> defaults = store.Defaults(user.Id, isAdmin).ToDictionary(rule => rule.Trigger, StringComparer.Ordinal);
        RuleSetting[] changed =
        [
            .. store.Rules(user.Id, isAdmin)
                .Select(current => sent.GetValueOrDefault(current.Trigger) ?? current)
                .Where(row => NotificationRules.IsListedFor(isAdmin, row.Trigger) && row != defaults[row.Trigger]),
        ];
        store.Save(user.Id, changed, scope!);
        return Results.Ok(Describe(context, store, user));
    }

    private static async Task<IResult> TestAsync(HttpContext context, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<TestNotificationRequest> body = await JsonBody.ReadAsync<TestNotificationRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        if (body.Value!.Channel is not ("push" or "email"))
        {
            return Problems.Invalid(new FieldError("channel", "Choose push or email."));
        }

        UserRecord user = context.SignedInUser()!;
        string name = body.Value.Channel;
        if (Channels(context).FirstOrDefault(candidate => candidate.Name == name) is MailChannel && !context.RequestServices.GetRequiredService<IMailSender>().IsConfigured)
        {
            return Problems.Of(StatusCodes.Status422UnprocessableEntity, Problems.MailNotConfigured, "No mail server is set.", "Set up the mail server first.");
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        INotificationChannel? channel = Channels(context).FirstOrDefault(candidate => candidate.Name == name);
        string? unavailable = channel is null ? NotSetUp(name) : channel.UnavailableReason(user);
        if (unavailable is not null)
        {
            ControlLog.NotificationTested(logger, user.Id, name, "unavailable");
            return Results.Ok(new TestNotificationModel(0, 0, unavailable));
        }

        // Only to the signed-in user, through the channel they chose; it belongs to no event and is not in the delivery log.
        DeliveryResult result;
        try
        {
            using var limit = new CancellationTokenSource(NotificationDispatcher.SendLimit, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, limit.Token);
            result = await channel!.DeliverAsync(user, NoticeTexts.Test(time.GetUtcNow()), linked.Token).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // A channel that throws is a test that failed; only the kind of exception is kept.
        catch (Exception error) when (error is not OperationCanceledException || !context.RequestAborted.IsCancellationRequested)
#pragma warning restore CA1031
        {
            ControlLog.NotificationChannelThrew(logger, name, "-", error.GetType().Name);
            result = new DeliveryResult(DeliveryOutcome.Failed, null);
        }

        bool sent = result.Outcome == DeliveryOutcome.Sent;
        ControlLog.NotificationTested(logger, user.Id, name, sent ? "sent" : "failed");
        string problem = result.Problem ?? "The test notification could not be sent.";
        if (!sent && result.Outcome == DeliveryOutcome.Failed && channel is PushChannel
            && context.RequestServices.GetRequiredService<PushContact>().Current is null
            && context.RequestServices.GetRequiredService<PushSubscriptionStore>().ForUser(user.Id).Any(device => PushContact.IsApple(device.Endpoint)))
        {
            problem += " " + PushContact.MissingHint;
        }

        return Results.Ok(sent ? new TestNotificationModel(1, 0, null) : new TestNotificationModel(0, 1, problem));
    }

    private static NotificationRulesModel Describe(HttpContext context, NotificationStore store, UserRecord user)
    {
        bool isAdmin = user.Role == Role.Admin;
        INotificationChannel[] channels = [.. Channels(context)];
        string? pushReason = ReasonOf(channels, "push", user);
        string? emailReason = ReasonOf(channels, "email", user);
        string? reason = pushReason is null && emailReason is null ? null : string.Join(' ', new[] { pushReason, emailReason }.OfType<string>());

        // The settings each camera the user may see follows (its own layer over the global one), resolved once for every row: the
        // dispatcher asks the same of the event's camera. With no camera to see, the global settings stand in.
        SettingsStore? settings = context.RequestServices.GetService<SettingsStore>();
        EffectiveSettings global = settings?.ResolveGlobal().Settings ?? BuiltInDefaults.Settings;
        string[] seenIds = [.. VisibleCameras(context)];
        EffectiveSettings[] seen = [.. seenIds.Select(camera => settings?.Resolve(camera).Settings ?? global)];

        // F8 item 7: before the camera alarms conversion a camera's kind alerts where events.counted (as taken) counts it; after, a filter decides.
        CameraAlarmsState? alarms = context.RequestServices.GetService<CameraAlarmsState>();
        Func<string?, string, string, bool> counted = alarms is null || alarms.ConvertedAt is not null
            ? (_, _, _) => true
            : alarms.Lists.Counts;
        Dictionary<string, string> names = (context.RequestServices.GetService<AlertRuleStore>()?.List() ?? [])
            .ToDictionary(rule => rule.MatrixTrigger, rule => rule.Name, StringComparer.Ordinal);

        return new NotificationRulesModel(
            [
                .. store.Shown(user.Id, isAdmin)
                    .Where(rule => NotificationRules.IsListedFor(isAdmin, rule.Trigger))
                    .Select(rule =>
                    {
                        Reach reach = ReachOf(rule.Trigger, seenIds, seen, global, counted);
                        return new NotificationRuleModel(
                            rule.Trigger, GroupOf(rule.Trigger), rule.Push, rule.Email, pushReason is null, emailReason is null, reason,
                            reach.RecordedOff, reach.AlertOff, reach.Cameras, reach.RecordedOffCameras, reach.AlertOffCameras, names.GetValueOrDefault(rule.Trigger));
                    }),
            ],
            UserWire.ScopeOf(store.Cameras(user.Id)));
    }

    /// <summary>Whether a row can notify, over the cameras the user may see; see <see cref="NotificationRuleModel"/>.</summary>
    private readonly record struct Reach(bool RecordedOff, bool AlertOff, int Cameras, int RecordedOffCameras, int AlertOffCameras);

    private static Reach ReachOf(string trigger, string[] ids, EffectiveSettings[] cameras, EffectiveSettings global, Func<string?, string, string, bool> counted)
    {
        if (!NotificationTriggers.IsCameraEvent(trigger))
        {
            return default;
        }

        int dot = trigger.IndexOf('.', StringComparison.Ordinal);
        string source = trigger[..dot];
        string kind = trigger[(dot + 1)..];
        if (cameras.Length == 0)
        {
            bool notDetected = !CameraEventReach.IsDetected(global, source, kind);
            return new Reach(notDetected, !notDetected && !CameraEventReach.MayAlert(global, source, kind, counted(null, source, kind)), 0, 0, 0);
        }

        int recordedOff = cameras.Count(camera => !CameraEventReach.IsDetected(camera, source, kind));
        int alertOff = cameras.Select((camera, i) => CameraEventReach.IsDetected(camera, source, kind) && !CameraEventReach.MayAlert(camera, source, kind, counted(ids[i], source, kind)))
            .Count(off => off);
        return new Reach(recordedOff == cameras.Length, alertOff == cameras.Length, cameras.Length, recordedOff, alertOff);
    }

    /// <summary>The cameras whose events the signed-in user may see (<see cref="AccessAction.ViewEvents"/>), as the dispatcher's Q3 check allows.</summary>
    private static IEnumerable<string> VisibleCameras(HttpContext context)
    {
        CameraStore? cameras = context.RequestServices.GetService<CameraStore>();
        Principal? viewer = context.Principal();
        if (cameras is null || viewer is null)
        {
            return [];
        }

        return cameras.List().Select(camera => camera.Id).Where(id => AccessControl.Decide(viewer, AccessAction.ViewEvents, id).Allowed);
    }


    private static string? ReasonOf(INotificationChannel[] channels, string name, UserRecord user) =>
        channels.FirstOrDefault(channel => channel.Name == name) is { } found ? found.UnavailableReason(user) : NotSetUp(name);

    private static string NotSetUp(string channel) => channel == "push"
        ? "Push notifications are not set up on this server."
        : "E-mail is not set up on this server.";

    private static IEnumerable<INotificationChannel> Channels(HttpContext context) => context.RequestServices.GetServices<INotificationChannel>();

    private static CameraScope? ReadScope(CameraScopeModel model, CameraStore cameras, Principal viewer, List<FieldError> errors)
    {
        if (model.Kind is not ("allExcept" or "noneExcept"))
        {
            errors.Add(new FieldError("cameras", "The kind of a scope is allExcept or noneExcept."));
            return null;
        }

        // Only cameras the user may see can be named, and a camera they may not see answers exactly as one that does not exist:
        // this route must not tell a scoped user which other cameras the box has.
        var known = cameras.List().Select(camera => camera.Id)
            .Where(id => AccessControl.Decide(viewer, AccessAction.ViewEvents, id).Allowed)
            .ToHashSet(StringComparer.Ordinal);
        string[] named = [.. model.Cameras ?? []];
        if (named.Any(id => !known.Contains(id)))
        {
            errors.Add(new FieldError("cameras", "This names a camera that does not exist."));
            return null;
        }

        return model.Kind == "allExcept" ? CameraScope.AllExcept(named) : CameraScope.NoneExcept(named);
    }
}
