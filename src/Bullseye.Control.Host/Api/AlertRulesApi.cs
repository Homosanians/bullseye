using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Alerts;
using Bullseye.Control.Domain.Analysis;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Alerts;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Security;
using Microsoft.Data.Sqlite;
using Rule = Bullseye.Control.Domain.Alerts.AlertRule;

namespace Bullseye.Control.Host.Api;

/// <summary>A condition's include and leave-out lists: an empty include list is everything; a value left out never passes.</summary>
public sealed record RulePickModel(IReadOnlyList<string> Include, IReadOnlyList<string> LeaveOut);

/// <summary>A zone a rule names: by <paramref name="Name"/> (every zone of that name, whatever its case, on the rule's cameras) or one zone by <paramref name="Id"/>.</summary>
public sealed record ZonePickModel(string? Name, string? Id);

/// <summary>The zones a rule includes and leaves out.</summary>
public sealed record ZonesPickModel(IReadOnlyList<ZonePickModel> Include, IReadOnlyList<ZonePickModel> LeaveOut);

/// <summary>What a rule matches. Labels are the detector's (person, vehicle, animal); sources and kinds those of the events.</summary>
public sealed record RuleConditionsModel(RulePickModel Cameras, ZonesPickModel Zones, RulePickModel Labels, RulePickModel Sources, RulePickModel Kinds);

/// <summary>A rule's trigger: <c>enters</c>, or <c>stays</c> with <paramref name="StaysSeconds"/> of 5 to 600.</summary>
public sealed record RuleTriggerModel(string Kind, int? StaysSeconds);

/// <summary>
/// An alert rule as the rules routes answer it. <paramref name="Builtin"/> is <c>camera_events</c> for the built-in rule, which
/// can be switched off but not deleted, and whose conditions are the Alert column of the event types. <paramref name="Schedule"/> is seven
/// strings of 24 <c>0</c>/<c>1</c>, Monday first, on the box's clock; null is always. <paramref name="CooldownSeconds"/> null is the camera's
/// break, 0 none. <paramref name="Summary"/> says the rule in words. Cameras the user may not see are left out of the conditions and counted
/// in <paramref name="HiddenCameras"/>. <paramref name="MutedUntil"/> is the asking user's own mute of the rule, or null.
/// </summary>
public sealed record AlertRuleModel(
    string Id,
    string Name,
    bool Enabled,
    string? Builtin,
    RuleConditionsModel Conditions,
    RuleTriggerModel Trigger,
    IReadOnlyList<string>? Schedule,
    double? MinScore,
    string Priority,
    bool Push,
    int? CooldownSeconds,
    bool ArmedOnly,
    bool PtzAwayWholeFrame,
    int Position,
    string Summary,
    int HiddenCameras,
    DateTimeOffset? MutedUntil);

/// <summary>A condition as sent; a list left out is empty.</summary>
public sealed record RulePickRequest(IReadOnlyList<string?>? Include, IReadOnlyList<string?>? LeaveOut);

/// <summary>The zones as sent; a list left out is empty.</summary>
public sealed record ZonesPickRequest(IReadOnlyList<ZonePickModel?>? Include, IReadOnlyList<ZonePickModel?>? LeaveOut);

/// <summary>The conditions as sent; a condition left out says nothing.</summary>
public sealed record RuleConditionsRequest(RulePickRequest? Cameras, ZonesPickRequest? Zones, RulePickRequest? Labels, RulePickRequest? Sources, RulePickRequest? Kinds);

/// <summary>The trigger as sent; left out is Enters.</summary>
public sealed record RuleTriggerRequest(string? Kind, int? StaysSeconds);

/// <summary>
/// A rule as <c>POST alert-rules</c>, <c>PUT alert-rules/{id}</c> and the preview take it: the whole rule; what is left out takes its
/// starting value (on, every camera, Enters, always, normal, push off, the camera's break, not armed-only). <paramref name="Builtin"/> is read
/// by the preview only, to preview the built-in rule; a rule is never made built-in.
/// </summary>
public sealed record AlertRuleRequest(
    string? Name,
    bool? Enabled,
    RuleConditionsRequest? Conditions,
    RuleTriggerRequest? Trigger,
    IReadOnlyList<string?>? Schedule,
    double? MinScore,
    string? Priority,
    bool? Push,
    int? CooldownSeconds,
    bool? ArmedOnly,
    bool? PtzAwayWholeFrame,
    string? Builtin = null);

/// <summary>Every rule's id, in the order wanted.</summary>
public sealed record RuleOrderRequest(IReadOnlyList<string>? Ids);

/// <summary>A rule's matches today (on the box's clock) and its last match, on cameras the user may see.</summary>
public sealed record RuleSummaryModel(int MatchesToday, DateTimeOffset? LastMatch);

/// <summary>A mute of a rule for the user: minutes from now, 1 to 1440.</summary>
public sealed record RuleMuteRequest(int? Minutes);

/// <summary>The user's mute of a rule: until when.</summary>
public sealed record RuleMuteModel(DateTimeOffset MutedUntil);

/// <summary>One match of a preview: the camera, when, how (<c>enters</c>, <c>stays</c>, <c>no_zone</c>, <c>whole_frame</c>, <c>event</c>), the
/// label or event kind, the zone ids, the object and the event.</summary>
public sealed record RulePreviewRowModel(string CameraId, DateTimeOffset At, string Trigger, string Label, IReadOnlyList<string> Zones, string? ObjectId, string EventId);

/// <summary>"Would have matched <paramref name="Count"/> times in the last 24 h" (about, when <paramref name="Estimated"/>), and the newest rows.
/// <paramref name="StaysApproximate"/>: a Stays rule counts the objects that entered its zones, an upper bound; how long they stayed is not
/// checked (only the zones an object was in are stored).</summary>
public sealed record RulePreviewModel(int Count, bool Estimated, IReadOnlyList<RulePreviewRowModel> Rows, bool StaysApproximate);

/// <summary>Armed or Disarmed now; <paramref name="ByHand"/> when the switch decides rather than the schedule; <paramref name="Until"/> is when
/// the schedule next changes it; <paramref name="Schedule"/> is the weekly schedule (an hour <c>1</c> is armed), null for none.</summary>
public sealed record ArmedModel(bool Armed, bool ByHand, DateTimeOffset? Until, IReadOnlyList<string>? Schedule);

/// <summary><c>PUT armed</c>: <paramref name="Armed"/> switches by hand; <paramref name="Schedule"/> sets the schedule (admins), null removes it. A field left out is not changed.</summary>
public sealed record ArmedRequest(bool? Armed, IReadOnlyList<string>? Schedule);

/// <summary>
/// The alert rules (1d Task 15b), "Mute this rule for 1 h", and Armed/Disarmed.
/// <list type="bullet">
/// <item><c>GET alert-rules</c>, <c>GET alert-rules/{id}/summary</c>: anyone signed in (the matrix and the feed need the names); a camera the
/// user may not see is counted, never named.</item>
/// <item><c>POST</c>, <c>PUT alert-rules/{id}</c>, <c>DELETE alert-rules/{id}</c>, <c>PUT alert-rules/order</c>, <c>POST alert-rules/preview</c>:
/// admins. 422 with one field error per problem (<see cref="AlertRuleRules"/>); the built-in rule is switched off, not deleted (409).</item>
/// <item><c>PUT</c>/<c>DELETE alert-rules/{id}/mute</c>: the user's own mute (question 9).</item>
/// <item><c>GET armed</c>: anyone signed in. <c>PUT armed</c>: the switch for users with Live on a camera (question 8), the schedule for admins.</item>
/// </list>
/// Every change is audited and logged.
/// </summary>
public static class AlertRulesApi
{
    /// <summary>A rule of 64 lists of 64 entries fits well within this.</summary>
    public const int MaxBodyBytes = 256 * 1024;

    /// <summary>The longest mute, in minutes: a day.</summary>
    public const int MaxMuteMinutes = 24 * 60;

    private static readonly RandomNumberGenerator Random = RandomNumberGenerator.Create();

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("alert-rules", List)
            .Deprecated()
            .WithName("ListAlertRules").WithTags("Alert rules")
            .RequireAccess(AccessAction.UseApp)
            .Produces<IReadOnlyList<AlertRuleModel>>();

        api.MapPost("alert-rules", CreateAsync)
            .Deprecated()
            .WithName("CreateAlertRule").WithTags("Alert rules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<AlertRuleRequest>()
            .Produces<AlertRuleModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        // Before "alert-rules/{id}", so "order" is never taken for an id.
        api.MapPut("alert-rules/order", OrderAsync)
            .Deprecated()
            .WithName("OrderAlertRules").WithTags("Alert rules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<RuleOrderRequest>()
            .Produces<IReadOnlyList<AlertRuleModel>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPost("alert-rules/preview", PreviewAsync)
            .Deprecated()
            .WithName("PreviewAlertRule").WithTags("Alert rules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<AlertRuleRequest>()
            .Produces<RulePreviewModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapPut("alert-rules/{id}", UpdateAsync)
            .Deprecated()
            .WithName("UpdateAlertRule").WithTags("Alert rules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<AlertRuleRequest>()
            .Produces<AlertRuleModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("alert-rules/{id}", Delete)
            .Deprecated()
            .WithName("DeleteAlertRule").WithTags("Alert rules")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        api.MapGet("alert-rules/{id}/summary", Summary)
            .Deprecated()
            .WithName("GetAlertRuleSummary").WithTags("Alert rules")
            .RequireAccess(AccessAction.UseApp)
            .Produces<RuleSummaryModel>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapPut("alert-rules/{id}/mute", MuteAsync)
            .Deprecated()
            .WithName("MuteAlertRule").WithTags("Alert rules")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<RuleMuteRequest>()
            .Produces<RuleMuteModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapDelete("alert-rules/{id}/mute", Unmute)
            .Deprecated()
            .WithName("UnmuteAlertRule").WithTags("Alert rules")
            .RequireAccess(AccessAction.UseApp)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("armed", Armed)
            .WithName("GetArmed").WithTags("Alert rules")
            .RequireAccess(AccessAction.UseApp)
            .Produces<ArmedModel>();

        api.MapPut("armed", PutArmedAsync)
            .WithName("PutArmed").WithTags("Alert rules")
            .RequireAccess(AccessAction.UseApp)
            .TakesJson<ArmedRequest>()
            .Produces<ArmedModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult List(HttpContext context, AlertRuleStore rules, RuleMuteStore mutes, ZoneStore zones, TimeProvider time) =>
        Results.Ok(Models(rules.List(), context, mutes, zones, time));

    private static async Task<IResult> CreateAsync(HttpContext context, ControlDatabase database, AlertRuleStore rules, RuleMuteStore mutes, ZoneStore zones, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<AlertRuleRequest> body = await JsonBody.ReadAsync<AlertRuleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        string id = GlobalIds.New(time.GetUtcNow(), Random);
        Written written = Write(database, all =>
        {
            (Rule? rule, List<FieldError> errors) = Draft(body.Value!, id, null, all.Count == 0 ? 0 : all.Max(rule => rule.Position) + 1);
            return (rule, errors, [.. all, .. rule is null ? [] : new[] { rule }]);
        }, (connection, transaction, rule) =>
        {
            rules.Insert(connection, transaction, rule);
            FilterSync.Rule(connection, transaction, rule, context.SignedInUser()?.Id, time.GetUtcNow());
        });
        if (written.Refusal is { } refusal)
        {
            return refusal;
        }

        Audit(context, loggers, written.Rule!, "created");
        return Results.Created($"alert-rules/{id}", Models([written.Rule!], context, mutes, zones, time)[0]);
    }

    private static async Task<IResult> UpdateAsync(string id, HttpContext context, ControlDatabase database, AlertRuleStore rules, RuleMuteStore mutes, ZoneStore zones, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<AlertRuleRequest> body = await JsonBody.ReadAsync<AlertRuleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        bool found = true;
        Rule? before = null;
        Written written = Write(database, all =>
        {
            if (all.FirstOrDefault(rule => rule.Id == id) is not { } existing)
            {
                found = false;
                return (null, [], all);
            }

            before = existing;
            (Rule? rule, List<FieldError> errors) = Draft(body.Value!, id, existing, existing.Position);
            if (rule is not null && existing.Builtin is not null)
            {
                errors.AddRange(BuiltinChanges(existing, rule));
            }

            return (rule, errors, [.. all.Select(other => other.Id == id && rule is not null ? rule : other)]);
        }, (connection, transaction, rule) =>
        {
            rules.Update(connection, transaction, rule);
            FilterSync.Rule(connection, transaction, rule, context.SignedInUser()?.Id, time.GetUtcNow(), before);
        });
        if (!found)
        {
            return Problems.Missing("The alert rule");
        }

        if (written.Refusal is { } refusal)
        {
            return refusal;
        }

        // A rule only switched on or off says so; any other change is a change.
        Rule after = written.Rule!;
        bool switched = before!.Enabled != after.Enabled && Same(before with { Enabled = after.Enabled, Position = 0 }, after with { Position = 0 });
        Audit(context, loggers, after, switched ? (after.Enabled ? "switched on" : "switched off") : "changed");
        return Results.Ok(Models([written.Rule!], context, mutes, zones, time)[0]);
    }

    private static IResult Delete(string id, HttpContext context, ControlDatabase database, ILoggerFactory loggers)
    {
        (Rule? rule, bool deleted) = database.Write((connection, transaction) =>
        {
            Rule? rule = AlertRuleStore.List(connection, transaction).FirstOrDefault(rule => rule.Id == id);
            if (rule is null || rule.Builtin is not null)
            {
                return (rule, false);
            }

            AlertRuleStore.Delete(connection, transaction, rule);
            FilterSync.RuleGone(connection, transaction, rule.Id);
            return (rule, true);
        });
        if (rule is null)
        {
            return Problems.Missing("The alert rule");
        }

        if (!deleted)
        {
            return Problems.Of(StatusCodes.Status409Conflict, Problems.BuiltinRule, "A built-in rule cannot be deleted", "Switch it off instead.");
        }

        Audit(context, loggers, rule, "deleted");
        return Results.NoContent();
    }

    private static async Task<IResult> OrderAsync(HttpContext context, ControlDatabase database, AlertRuleStore rules, RuleMuteStore mutes, ZoneStore zones, TimeProvider time, ILoggerFactory loggers)
    {
        JsonBody.Read<RuleOrderRequest> body = await JsonBody.ReadAsync<RuleOrderRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        IReadOnlyList<string> ids = body.Value!.Ids ?? [];
        bool ordered = database.Write((connection, transaction) =>
        {
            IReadOnlyList<Rule> all = AlertRuleStore.List(connection, transaction);
            if (ids.Count != all.Count || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count || !all.All(rule => ids.Contains(rule.Id, StringComparer.Ordinal)))
            {
                return false;
            }

            foreach (Rule rule in all)
            {
                int position = ids.ToList().IndexOf(rule.Id);
                if (rule.Position != position)
                {
                    rules.Update(connection, transaction, rule with { Position = position });
                }
            }

            return true;
        });
        if (!ordered)
        {
            return Problems.Invalid(new FieldError("ids", "Send every rule's id once."));
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.AlertRuleChanged(logger, "*", "ordered");
        context.Record(AuditActions.AlertRuleChanged, $"{UserName(context)} changed the order of the alert rules.");
        return Results.Ok(Models(rules.List(), context, mutes, zones, time));
    }

    private static async Task<IResult> PreviewAsync(HttpContext context, RulePreview previews, AlertRuleStore rules, ILoggerFactory loggers)
    {
        JsonBody.Read<AlertRuleRequest> body = await JsonBody.ReadAsync<AlertRuleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        // The built-in rule is previewed by its own conditions: the Alert column of the event types.
        Rule? builtin = body.Value!.Builtin is { } kind ? rules.List().FirstOrDefault(rule => rule.Builtin == kind) : null;
        (Rule? draft, List<FieldError> errors) = Draft(body.Value!, "preview", builtin, 0);
        if (draft is not null)
        {
            // A draft need not be named yet; every other limit holds.
            errors.AddRange(AlertRuleRules.Check([draft with { Name = string.IsNullOrWhiteSpace(draft.Name) ? "Draft" : draft.Name }])
                .Where(found => found.Path.StartsWith("rules[0].", StringComparison.Ordinal))
                .Select(found => new FieldError(FieldOf(found.Path["rules[0].".Length..]), found.Message)));
        }

        if (draft is null || errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        Principal principal = context.Principal()!;
        Stopwatch watch = Stopwatch.StartNew();
        PreviewResult result = previews.Run(draft, camera => AccessControl.Decide(principal, AccessAction.ViewLive, camera).Allowed);
        long elapsedMs = watch.ElapsedMilliseconds;
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.RulePreviewed(logger, elapsedMs, result.Count, result.Estimated);
        return Results.Ok(new RulePreviewModel(result.Count, result.Estimated,
            [.. result.Rows.Select(row => new RulePreviewRowModel(row.CameraId, row.At, row.Trigger, row.Label, row.Zones, row.ObjectId, row.EventId))], result.StaysApproximate));
    }

    private static IResult Summary(string id, HttpContext context, AlertRuleStore rules, AlertMatchStore matches, SettingsStore settings, TimeProvider time)
    {
        if (rules.Find(id) is null)
        {
            return Problems.Missing("The alert rule");
        }

        Principal principal = context.Principal()!;
        DateTimeOffset now = time.GetUtcNow();
        TimeZoneInfo boxZone = settings.ResolveGlobal().Settings.TimeZone;
        DateTimeOffset local = TimeZoneInfo.ConvertTime(now, boxZone);
        DateTimeOffset midnight = new DateTimeOffset(local.Date, local.Offset);
        var seen = matches.RuleByCamera(id, midnight).Where(camera => AccessControl.Decide(principal, AccessAction.ViewLive, camera.CameraId).Allowed).ToList();
        return Results.Ok(new RuleSummaryModel(seen.Sum(camera => camera.Since), seen.Count == 0 ? null : seen.Max(camera => camera.Last)));
    }

    private static async Task<IResult> MuteAsync(string id, HttpContext context, ControlDatabase database, AlertRuleStore rules, TimeProvider time)
    {
        JsonBody.Read<RuleMuteRequest> body = await JsonBody.ReadAsync<RuleMuteRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        if (body.Value!.Minutes is not (>= 1 and <= MaxMuteMinutes) || rules.Find(id) is null)
        {
            return rules.Find(id) is null
                ? Problems.Missing("The alert rule")
                : Problems.Invalid(new FieldError("minutes", string.Create(CultureInfo.InvariantCulture, $"Must be 1 to {MaxMuteMinutes} minutes.")));
        }

        DateTimeOffset until = time.GetUtcNow().AddMinutes(body.Value.Minutes.Value);
        UserRecord user = context.SignedInUser()!;
        bool cameraEvents = rules.Find(id)?.Builtin == BuiltinRules.CameraEvents;
        // R9: the mute and the pause of the user's own subscription to the rule's filter, in one write; nothing more: a mute is notifications
        // only.
        try
        {
            database.Write((connection, transaction) =>
            {
                RuleMuteStore.Mute(connection, transaction, user.Id, id, until);
                FilterSync.Muted(connection, transaction, user.Id, id, cameraEvents, until, null, time.GetUtcNow());
                return 0;
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19)
        {
            // SQLITE_CONSTRAINT: the user or the rule went away in the meantime.
            return Problems.Missing("The alert rule");
        }

        return Results.Ok(new RuleMuteModel(until));
    }

    private static IResult Unmute(string id, HttpContext context, ControlDatabase database, AlertRuleStore rules, TimeProvider time)
    {
        if (rules.Find(id) is null)
        {
            return Problems.Missing("The alert rule");
        }

        UserRecord user = context.SignedInUser()!;
        bool cameraEvents = rules.Find(id)?.Builtin == BuiltinRules.CameraEvents;
        database.Write((connection, transaction) =>
        {
            DateTimeOffset? ended = RuleMuteStore.Unmute(connection, transaction, user.Id, id);
            FilterSync.Muted(connection, transaction, user.Id, id, cameraEvents, null, ended, time.GetUtcNow());
            return 0;
        });
        return Results.NoContent();
    }

    private static IResult Armed(ArmedService armed) => Results.Ok(ArmedOf(armed));

    private static async Task<IResult> PutArmedAsync(HttpContext context, ArmedService armed, CameraStore cameras, ILoggerFactory loggers)
    {
        JsonBody.Read<Dictionary<string, JsonElement>> body = await JsonBody.ReadAsync<Dictionary<string, JsonElement>>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is { } problem)
        {
            return problem;
        }

        Principal principal = context.Principal()!;
        bool? switchTo = null;
        if (body.Value!.TryGetValue("armed", out JsonElement armedValue))
        {
            if (armedValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return Problems.Invalid(new FieldError("armed", "Must be true or false."));
            }

            // Question 8: anyone who may watch a camera may arm and disarm (a household member leaving home).
            if (!cameras.List().Any(camera => AccessControl.Decide(principal, AccessAction.ViewLive, camera.Id).Allowed))
            {
                return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only someone with Live on a camera may arm or disarm");
            }

            switchTo = armedValue.GetBoolean();
        }

        bool setSchedule = body.Value.TryGetValue("schedule", out JsonElement scheduleValue);
        IReadOnlyList<string>? schedule = null;
        if (setSchedule)
        {
            if (!AccessControl.Decide(principal, AccessAction.ChangeSystemSettings, null).Allowed)
            {
                return Problems.Of(StatusCodes.Status403Forbidden, Problems.Forbidden, "Only an admin may set the arming schedule");
            }

            if (scheduleValue.ValueKind != JsonValueKind.Null)
            {
                schedule = scheduleValue.ValueKind == JsonValueKind.Array && scheduleValue.EnumerateArray().All(day => day.ValueKind == JsonValueKind.String)
                    ? [.. scheduleValue.EnumerateArray().Select(day => day.GetString()!)]
                    : null;
                if (schedule is null || !WeekSchedule.TryParse(schedule, out _))
                {
                    return Problems.Invalid(new FieldError("schedule", "Must be seven days of 24 hours, each 0 or 1, Monday first."));
                }
            }
        }

        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        if (switchTo is { } on)
        {
            if (armed.Switch(on) is { Count: > 0 } problems)
            {
                return Problems.Invalid([.. problems.Select(found => new FieldError("armed", found.Message))]);
            }

            ControlLog.ArmedChanged(logger, on ? "armed" : "disarmed");
            context.Record(AuditActions.ArmedChanged, $"{UserName(context)} {(on ? "armed" : "disarmed")} the box.");
        }

        if (setSchedule)
        {
            if (armed.SetSchedule(schedule) is { Count: > 0 } problems)
            {
                return Problems.Invalid([.. problems.Select(found => new FieldError("schedule", found.Message))]);
            }

            ControlLog.ArmedChanged(logger, schedule is null ? "given no schedule" : "given a schedule");
            context.Record(AuditActions.ArmedChanged, $"{UserName(context)} {(schedule is null ? "removed" : "changed")} the arming schedule.");
        }

        return Results.Ok(ArmedOf(armed));
    }

    private static ArmedModel ArmedOf(ArmedService armed)
    {
        ArmedNow now = armed.Now();
        return new ArmedModel(now.Armed, now.ByHand, now.Until, armed.Schedule());
    }

    private sealed record Written(Rule? Rule, IResult? Refusal);

    /// <summary>
    /// Checks and writes one rule in one transaction of the control database: <paramref name="draft"/> makes the rule from the stored list and
    /// gives the list as it would be; every problem of the rule is refused at its field.
    /// </summary>
    private static Written Write(
        ControlDatabase database,
        Func<IReadOnlyList<Rule>, (Rule? Rule, List<FieldError> Errors, IReadOnlyList<Rule> After)> draft,
        Action<SqliteConnection, SqliteTransaction, Rule> write)
    {
        try
        {
            return database.Write((connection, transaction) =>
            {
                (Rule? rule, List<FieldError> errors, IReadOnlyList<Rule> after) = draft(AlertRuleStore.List(connection, transaction));
                if (rule is null && errors.Count == 0)
                {
                    return new Written(null, null);
                }

                if (rule is not null)
                {
                    int at = after.ToList().FindIndex(other => other.Id == rule.Id);
                    string prefix = string.Create(CultureInfo.InvariantCulture, $"rules[{at}].");
                    foreach (RuleProblem found in AlertRuleRules.Check(after))
                    {
                        if (found.Path == "rules")
                        {
                            errors.Add(new FieldError(string.Empty, found.Message));
                        }
                        else if (found.Path.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            errors.Add(new FieldError(FieldOf(found.Path[prefix.Length..]), found.Message));
                        }
                    }
                }

                if (errors.Count > 0)
                {
                    return new Written(null, Problems.Invalid([.. errors.DistinctBy(error => (error.Path, error.Message))]));
                }

                write(connection, transaction, rule!);
                return new Written(rule, null);
            });
        }
        catch (SqliteException failure) when (failure.SqliteErrorCode == 19)
        {
            // A constraint of the database that the checks above did not see: the 64 rules, or a name taken meanwhile.
            return new Written(null, Problems.Invalid(new FieldError("name", "Another rule has this name, or there are 64 rules already.")));
        }
    }

    /// <summary>Two rules alike in everything they hold.</summary>
    private static bool Same(Rule a, Rule b) =>
        a with { Conditions = RuleConditions.Any, Schedule = null, MatrixFrom = [] } == b with { Conditions = RuleConditions.Any, Schedule = null, MatrixFrom = [] }
        && AlertRuleStore.ConditionsText(a.Conditions) == AlertRuleStore.ConditionsText(b.Conditions)
        && (a.Schedule?.Days ?? []).SequenceEqual(b.Schedule?.Days ?? [], StringComparer.Ordinal)
        && a.MatrixFrom.SequenceEqual(b.MatrixFrom, StringComparer.Ordinal);

    /// <summary>The request's field a problem of <see cref="AlertRuleRules"/> is about.</summary>
    private static string FieldOf(string path) => path switch
    {
        "cooldown" => "cooldownSeconds",
        "builtin" or "id" => string.Empty,
        _ => path,
    };

    /// <summary>
    /// The rule as sent, with what is missing at its starting value; the problems the rules of <see cref="AlertRuleRules"/> do not see (a
    /// value that is not one of its kind) at their fields. Null when it cannot be made at all.
    /// </summary>
    private static (Rule? Rule, List<FieldError> Errors) Draft(AlertRuleRequest request, string id, Rule? existing, int position)
    {
        var errors = new List<FieldError>();
        RuleConditionsRequest conditions = request.Conditions ?? new RuleConditionsRequest(null, null, null, null, null);
        RuleConditions made = new(
            Strings(conditions.Cameras, "conditions.cameras", errors),
            Zones(conditions.Zones, errors),
            Strings(conditions.Labels, "conditions.labels", errors),
            Strings(conditions.Sources, "conditions.sources", errors),
            Strings(conditions.Kinds, "conditions.kinds", errors));

        RuleTrigger trigger = RuleTrigger.Enters;
        switch (request.Trigger?.Kind)
        {
            case null or "enters":
                trigger = request.Trigger?.StaysSeconds is { } seconds ? new RuleTrigger(RuleTriggerKind.Enters, seconds) : RuleTrigger.Enters;
                break;
            case "stays":
                trigger = new RuleTrigger(RuleTriggerKind.Stays, request.Trigger.StaysSeconds);
                break;
            default:
                errors.Add(new FieldError("trigger.kind", "Must be enters or stays."));
                break;
        }

        WeekSchedule? schedule = null;
        if (request.Schedule is not null && !WeekSchedule.TryParse(request.Schedule, out schedule))
        {
            errors.Add(new FieldError("schedule", "Must be seven days of 24 hours, each 0 or 1, Monday first."));
        }

        Priority priority = Priority.Normal;
        switch (request.Priority)
        {
            case null or "normal":
                break;
            case "urgent":
                priority = Priority.Urgent;
                break;
            default:
                errors.Add(new FieldError("priority", "Must be normal or urgent."));
                break;
        }

        var rule = new Rule(
            id,
            request.Name ?? string.Empty,
            request.Enabled ?? true,
            existing?.Builtin,
            made,
            trigger,
            schedule,
            request.MinScore,
            priority,
            request.Push ?? false,
            request.CooldownSeconds is { } cooldown ? TimeSpan.FromSeconds(cooldown) : null,
            request.ArmedOnly ?? false,
            request.PtzAwayWholeFrame ?? false,
            existing?.FromZoneId,
            existing?.MatrixFrom ?? [],
            position);
        return (rule, errors);
    }

    /// <summary>What the built-in rule does not take from the rule editor: its conditions are the Alert column of the event types.</summary>
    private static IEnumerable<FieldError> BuiltinChanges(Rule stored, Rule sent)
    {
        const string Message = "The camera events rule takes the event types ticked in the Alert column; this is not one of its settings.";
        if (AlertRuleStore.ConditionsText(stored.Conditions) != AlertRuleStore.ConditionsText(sent.Conditions))
        {
            yield return new FieldError("conditions", Message);
        }

        if (stored.Trigger != sent.Trigger)
        {
            yield return new FieldError("trigger", Message);
        }

        if (!(stored.Schedule?.Days ?? []).SequenceEqual(sent.Schedule?.Days ?? [], StringComparer.Ordinal))
        {
            yield return new FieldError("schedule", Message);
        }

        if (stored.MinScore != sent.MinScore)
        {
            yield return new FieldError("minScore", Message);
        }

        if (stored.PtzAwayWholeFrame != sent.PtzAwayWholeFrame)
        {
            yield return new FieldError("ptzAwayWholeFrame", Message);
        }
    }

    private static Pick<string> Strings(RulePickRequest? pick, string path, List<FieldError> errors) =>
        new(Entries(pick?.Include, path + ".include", errors), Entries(pick?.LeaveOut, path + ".leaveOut", errors));

    private static List<string> Entries(IReadOnlyList<string?>? values, string path, List<FieldError> errors)
    {
        var kept = new List<string>();
        for (int i = 0; i < (values?.Count ?? 0); i++)
        {
            if (values![i] is { Length: > 0 } value && value.Trim().Length == value.Length)
            {
                kept.Add(value);
            }
            else
            {
                errors.Add(new FieldError(string.Create(CultureInfo.InvariantCulture, $"{path}[{i}]"), "Must not be empty or start or end with a space."));
            }
        }

        return kept;
    }

    private static Pick<ZonePick> Zones(ZonesPickRequest? pick, List<FieldError> errors)
    {
        List<ZonePick> Of(IReadOnlyList<ZonePickModel?>? values, string path)
        {
            var kept = new List<ZonePick>();
            for (int i = 0; i < (values?.Count ?? 0); i++)
            {
                if (values![i] is { } value)
                {
                    kept.Add(new ZonePick(value.Name, value.Id));
                }
                else
                {
                    errors.Add(new FieldError(string.Create(CultureInfo.InvariantCulture, $"{path}[{i}]"), "Name one zone by its name or by its id."));
                }
            }

            return kept;
        }

        return new Pick<ZonePick>(Of(pick?.Include, "conditions.zones.include"), Of(pick?.LeaveOut, "conditions.zones.leaveOut"));
    }

    /// <summary>The rules as the asking user may read them: cameras they may not see left out and counted, and their own mutes.</summary>
    private static List<AlertRuleModel> Models(IReadOnlyList<Rule> rules, HttpContext context, RuleMuteStore mutes, ZoneStore zones, TimeProvider time)
    {
        Principal principal = context.Principal()!;
        bool Sees(string camera) => AccessControl.Decide(principal, AccessAction.ViewLive, camera).Allowed;
        IReadOnlyDictionary<string, DateTimeOffset> muted = context.SignedInUser() is { } user ? mutes.Until(user.Id, time.GetUtcNow()) : new Dictionary<string, DateTimeOffset>();
        return [.. FromFilters(rules, context).Select(rule => Model(rule, Sees, muted.TryGetValue(rule.Id, out DateTimeOffset until) ? until : null, zones))];
    }

    /// <summary>
    /// R9, F5b: once switched, the new tables are the truth, so a rule reads its filter's name and its filter's priority rule (written through
    /// <c>filters/{id}</c> and <c>filters/{id}/rules</c>, or synced from this route). Before the switch, as stored.
    /// </summary>
    private static IEnumerable<Rule> FromFilters(IReadOnlyList<Rule> rules, HttpContext context)
    {
        if (context.RequestServices.GetService<FilterPaths>() is not { SwitchedAt: not null })
        {
            return rules;
        }

        Dictionary<string, Domain.Filters.Filter> filters = context.RequestServices.GetRequiredService<FilterStore>().All().ToDictionary(filter => filter.Id, StringComparer.Ordinal);
        Dictionary<string, Priority> priorities = context.RequestServices.GetRequiredService<FilterRuleStore>().All()
            .Where(rule => rule.Params is Domain.Filters.PriorityParams)
            .GroupBy(rule => rule.FilterId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => ((Domain.Filters.PriorityParams)group.First().Params!).Level, StringComparer.Ordinal);
        return rules.Select(rule => filters.TryGetValue(rule.Id, out Domain.Filters.Filter? filter) && filter.BuiltIn is null
            ? rule with { Name = filter.Name, Priority = priorities.TryGetValue(rule.Id, out Priority priority) ? priority : rule.Priority }
            : rule);
    }

    private static AlertRuleModel Model(Rule rule, Func<string, bool> sees, DateTimeOffset? mutedUntil, ZoneStore zones)
    {
        RuleConditions conditions = rule.Conditions;
        string[] hidden = [.. conditions.Cameras.Include.Concat(conditions.Cameras.LeaveOut).Where(camera => !sees(camera)).Distinct(StringComparer.Ordinal)];
        static ZonePickModel Zone(ZonePick pick) => new(pick.Name, pick.Id);
        return new AlertRuleModel(
            rule.Id,
            rule.Name,
            rule.Enabled,
            rule.Builtin,
            new RuleConditionsModel(
                new RulePickModel([.. conditions.Cameras.Include.Where(sees)], [.. conditions.Cameras.LeaveOut.Where(sees)]),
                new ZonesPickModel([.. conditions.Zones.Include.Select(Zone)], [.. conditions.Zones.LeaveOut.Select(Zone)]),
                new RulePickModel(conditions.Labels.Include, conditions.Labels.LeaveOut),
                new RulePickModel(conditions.Sources.Include, conditions.Sources.LeaveOut),
                new RulePickModel(conditions.Kinds.Include, conditions.Kinds.LeaveOut)),
            new RuleTriggerModel(rule.Trigger.Kind == RuleTriggerKind.Stays ? "stays" : "enters", rule.Trigger.StaysSeconds),
            rule.Schedule?.Days,
            rule.MinScore,
            AlertRuleStore.PriorityName(rule.Priority),
            rule.Push,
            rule.Cooldown is { } cooldown ? (int)cooldown.TotalSeconds : null,
            rule.ArmedOnly,
            rule.PtzAwayWholeFrame,
            rule.Position,
            SummaryOf(rule, zones),
            hidden.Length,
            mutedUntil);
    }

    /// <summary>The rule in a few words, for the Rules tab's list: what, how, where, and on how many cameras (never which).</summary>
    internal static string SummaryOf(Rule rule, ZoneStore zones)
    {
        if (rule.Builtin == BuiltinRules.CameraEvents)
        {
            return "Camera events ticked in the Alert column of Event types";
        }

        RuleConditions conditions = rule.Conditions;
        string what = conditions.Labels.Include.Count > 0 ? string.Join(", ", conditions.Labels.Include.Select(label => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(label))) : "Any object";
        string how = rule.Trigger is { Kind: RuleTriggerKind.Stays, StaysSeconds: { } seconds }
            ? string.Create(CultureInfo.InvariantCulture, $"stays {seconds} s")
            : "enters";
        string where = conditions.Zones.Include.Count > 0
            ? string.Join(", ", conditions.Zones.Include.Select(pick => pick.Name ?? ZoneName(pick.Id!, conditions, zones)))
            : "anywhere";
        string cameras = conditions.Cameras.Include.Count switch
        {
            0 => "every camera",
            1 => "1 camera",
            int count => string.Create(CultureInfo.InvariantCulture, $"{count} cameras"),
        };
        return conditions.Zones.Include.Count > 0 ? $"{what} {how} {where}, on {cameras}" : $"{what} {(how == "enters" ? "seen" : how)} {where}, on {cameras}";
    }

    /// <summary>A zone picked by id, by its name when one of the rule's cameras has it; "a zone" otherwise.</summary>
    private static string ZoneName(string id, RuleConditions conditions, ZoneStore zones) =>
        conditions.Cameras.Include.SelectMany(zones.List).FirstOrDefault(zone => zone.Id == id)?.Name ?? "a zone";

    private static void Audit(HttpContext context, ILoggerFactory loggers, Rule rule, string change)
    {
        ILogger logger = loggers.CreateLogger(ControlLog.ApiCategory);
        ControlLog.AlertRuleChanged(logger, rule.Id, change);
        // The rule's id is the target, so the filters copy finds a rule's creator after a rename.
        context.Record(context.Audit(AuditActions.AlertRuleChanged, $"{UserName(context)} {change} the alert rule {rule.Name}.", target: rule.Id));
    }

    private static string UserName(HttpContext context) => context.SignedInUser()?.Name ?? "A user";
}
