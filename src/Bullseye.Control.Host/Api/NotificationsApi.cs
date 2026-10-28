using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Events;
using Bullseye.Control.Domain.Notifications;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Notifications;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>One row of the signed-in user's matrix as the API gives it.</summary>
/// <param name="Group"><c>system</c>, <c>cameras</c>, <c>onvif_profile_t</c> or <c>onvif_profile_m</c>.</param>
/// <param name="PushAvailable">False when the user has no way to be pushed to; <paramref name="UnavailableReason"/> says why.</param>
/// <param name="UnavailableReason">Plain words about what is missing; null when both channels can reach the user.</param>
/// <param name="RecordedOff">True for a camera-event row whose type the global settings switch off for recording (<c>events.record.*</c>): such a type makes no event, so nothing can be notified about it. False for every other row.</param>
/// <param name="AlertOff">True for a camera-event row whose type is recorded but is not an Alert in the global settings (<c>events.counted</c>): its events never notify (the dispatcher's own check). False when <paramref name="RecordedOff"/> is true, and for every other row.</param>
public sealed record NotificationRuleModel(string Trigger, string Group, bool Push, bool Email, bool PushAvailable, bool EmailAvailable, string? UnavailableReason, bool RecordedOff, bool AlertOff);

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

    private static readonly IReadOnlyDictionary<string, bool> NoEntries = new Dictionary<string, bool>(StringComparer.Ordinal);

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
            foreach (NotificationRuleRequest row in request.Rules)
            {
                if (row?.Trigger is null || !NotificationTriggers.All.Contains(row.Trigger))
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
        Dictionary<string, RuleSetting> defaults = NotificationRules.Defaults(isAdmin).ToDictionary(rule => rule.Trigger, StringComparer.Ordinal);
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
        return Results.Ok(sent
            ? new TestNotificationModel(1, 0, null)
            : new TestNotificationModel(0, 1, result.Problem ?? "The test notification could not be sent."));
    }

    private static NotificationRulesModel Describe(HttpContext context, NotificationStore store, UserRecord user)
    {
        bool isAdmin = user.Role == Role.Admin;
        INotificationChannel[] channels = [.. Channels(context)];
        string? pushReason = ReasonOf(channels, "push", user);
        string? emailReason = ReasonOf(channels, "email", user);
        EffectiveSettings global = context.RequestServices.GetService<SettingsStore>()?.ResolveGlobal().Settings ?? BuiltInDefaults.Settings;
        string? reason = pushReason is null && emailReason is null ? null : string.Join(' ', new[] { pushReason, emailReason }.OfType<string>());
        return new NotificationRulesModel(
            [
                .. store.Rules(user.Id, isAdmin)
                    .Where(rule => NotificationRules.IsListedFor(isAdmin, rule.Trigger))
                    .Select(rule =>
                    {
                        bool recordedOff = RecordedOff(global.EventRecording, rule.Trigger);
                        return new NotificationRuleModel(
                            rule.Trigger, GroupOf(rule.Trigger), rule.Push, rule.Email, pushReason is null, emailReason is null, reason,
                            recordedOff, !recordedOff && AlertOff(global, rule.Trigger));
                    }),
            ],
            UserWire.ScopeOf(store.Cameras(user.Id)));
    }

    /// <summary>
    /// True for a camera-event row whose type is not an Alert globally (<c>events.counted</c>): the dispatcher lets only counted
    /// camera events notify, so its channels do nothing until it is one.
    /// </summary>
    private static bool AlertOff(EffectiveSettings global, string trigger)
    {
        if (!NotificationTriggers.IsCameraEvent(trigger))
        {
            return false;
        }

        int dot = trigger.IndexOf('.', StringComparison.Ordinal);
        return !global.Counts(trigger[..dot], trigger[(dot + 1)..]);
    }

    /// <summary>
    /// True for a camera-event row (an alarm type) that the global settings switch off for recording, or that starts off when no layer
    /// sets it (<see cref="DetectOffByDefault"/>): it makes no event, so it cannot notify. With no settings store, the defaults apply.
    /// </summary>
    private static bool RecordedOff(IReadOnlyDictionary<string, bool>? recording, string trigger)
    {
        if (!NotificationTriggers.IsCameraEvent(trigger))
        {
            return false;
        }

        int dot = trigger.IndexOf('.', StringComparison.Ordinal);
        string source = trigger[..dot];
        string kind = trigger[(dot + 1)..];
        return EventClasses.Of(source, kind) == EventClasses.Alarm
            && !EventRecordPaths.Records(recording ?? NoEntries, source, kind);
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
