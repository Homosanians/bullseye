using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>The active mode and why: <c>schedule</c>, <c>manual_until</c> (with <paramref name="Until"/>), <c>manual_held</c> or <c>manual_no_scheduled_change</c>.</summary>
public sealed record ActiveModeModel(string Mode, string Reason, DateTimeOffset? Until);

/// <summary>A mode there is to switch to: <c>home</c> and <c>away</c>, both built in.</summary>
public sealed record ModeInfoModel(string Id, bool BuiltIn);

/// <summary>Who switched: <paramref name="Kind"/> is <c>user</c> or <c>token</c>.</summary>
public sealed record ModeActorModel(string Kind, string Id, string Name);

/// <summary>The manual switch in effect or stored: its mode, when the server made it, and <paramref name="Hold"/> <c>schedule</c> or <c>indefinite</c>.</summary>
public sealed record ManualModeModel(string Mode, DateTimeOffset SetAt, string Hold, ModeActorModel? By);

/// <summary>
/// The modes: the active one, the modes there are, the weekly schedule (168 mode ids, Monday 00:00 first, on the server's clock; null for
/// none), the manual switch, and the next hour at which the schedule changes mode (null when it never does).
/// </summary>
public sealed record ModesModel(ActiveModeModel Active, IReadOnlyList<ModeInfoModel> Modes, IReadOnlyList<string>? Schedule, ManualModeModel? Manual, DateTimeOffset? NextChange);

/// <summary>A switch: the mode and how long it holds, <c>schedule</c> (the default) or <c>indefinite</c>. The server stamps the time.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SwitchModeRequest(string? Mode, string? Hold);

/// <summary>The weekly schedule: 168 mode ids, or null for no schedule (Home all week).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ModeScheduleRequest(IReadOnlyList<string>? Hours);

/// <summary>
/// Home and Away (spec 2026-11-23). <c>GET modes</c> for any signed-in user; <c>PUT</c> and <c>DELETE modes/active</c> (switch, and back to the
/// schedule) for whoever holds <see cref="Permissions.SwitchMode"/>; <c>PUT modes/schedule</c> for admins.
/// </summary>
public static class ModesApi
{
    /// <summary>The largest body these routes read: 168 ids of a few characters each fit many times over.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    private const string HoldSchedule = "schedule";
    private const string HoldIndefinite = "indefinite";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder modes = api.MapGroup("modes").WithTags("Modes");

        modes.MapGet(string.Empty, (ModeClock clock) => Results.Ok(Model(clock)))
            .WithName("GetModes")
            .RequireAccess(AccessAction.UseApp)
            .Produces<ModesModel>();

        modes.MapPut("active", SwitchAsync)
            .WithName("SwitchMode")
            .RequireAccess(AccessAction.SwitchMode)
            .TakesJson<SwitchModeRequest>()
            .Produces<ModesModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        modes.MapDelete("active", (HttpContext context, ModeClock clock) =>
            {
                clock.BackToSchedule(ActorOf(context));
                return Results.Ok(Model(clock));
            })
            .WithName("BackToModeSchedule")
            .RequireAccess(AccessAction.SwitchMode)
            .Produces<ModesModel>();

        modes.MapPut("schedule", SaveScheduleAsync)
            .WithName("SaveModeSchedule")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<ModeScheduleRequest>()
            .Produces<ModesModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> SwitchAsync(HttpContext context, ModeClock clock)
    {
        JsonBody.Read<SwitchModeRequest> body = await JsonBody.ReadAsync<SwitchModeRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        SwitchModeRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (request.Mode is null || !BuiltInModes.All.Contains(request.Mode, StringComparer.Ordinal))
        {
            errors.Add(new FieldError("mode", $"Choose one of: {string.Join(", ", BuiltInModes.All)}."));
        }

        ManualHold? hold = request.Hold switch
        {
            null or HoldSchedule => ManualHold.UntilNextScheduledChange,
            HoldIndefinite => ManualHold.Indefinite,
            _ => null,
        };
        if (hold is null)
        {
            errors.Add(new FieldError("hold", "Choose schedule or indefinite."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        clock.Switch(request.Mode!, hold!.Value, ActorOf(context));
        return Results.Ok(Model(clock));
    }

    private static async Task<IResult> SaveScheduleAsync(HttpContext context, ModeClock clock, ModeStore store)
    {
        JsonBody.Read<ModeScheduleRequest> body = await JsonBody.ReadAsync<ModeScheduleRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ModeSchedule? schedule = body.Value!.Hours is { } hours ? new ModeSchedule([.. hours]) : null;
        IReadOnlyList<SettingProblem> problems = SettingsValidator.Validate(schedule, BuiltInModes.All);
        if (problems.Count > 0)
        {
            return Problems.Invalid([.. problems.Select(problem => new FieldError(FieldOf(problem.Path), problem.Message))]);
        }

        store.SaveSchedule(schedule);
        clock.ScheduleSaved();
        string who = context.SignedInUser()?.Name ?? "Someone";
        context.Record(AuditActions.SettingsChanged, schedule is null ? $"{who} removed the mode schedule." : $"{who} changed the mode schedule.");
        return Results.Ok(Model(clock));
    }

    /// <summary>The validator's path (<c>modes.schedule[3]</c>) as the field of this body (<c>hours[3]</c>).</summary>
    private static string FieldOf(string path)
    {
        int bracket = path.IndexOf('[', StringComparison.Ordinal);
        return bracket >= 0 ? "hours" + path[bracket..] : "hours";
    }

    private static ModeActor ActorOf(HttpContext context)
    {
        UserRecord user = context.SignedInUser()!;
        return new ModeActor(ModeActor.User, user.Id, user.Name, ClientAddress.Of(context)?.ToString());
    }

    internal static ModesModel Model(ModeClock clock)
    {
        ActiveMode active = clock.Current;
        ModeState state = clock.State;
        // The switch only while it is what decides: once its hold has ended, the schedule does, and no switch is shown.
        ManualModeModel? manual = state.Manual is { } m && active.Reason != ActiveModeReason.Schedule
            ? new ManualModeModel(
                m.Mode,
                m.SetAt,
                m.Hold == ManualHold.Indefinite ? HoldIndefinite : HoldSchedule,
                state.By is { } by ? new ModeActorModel(by.Kind, by.Id, by.Name) : null)
            : null;
        return new ModesModel(
            new ActiveModeModel(active.Mode, ModeClock.ReasonName(active.Reason), active.Until),
            [.. BuiltInModes.All.Select(id => new ModeInfoModel(id, BuiltIn: true))],
            state.Schedule?.Hours,
            manual,
            clock.NextScheduledChange());
    }
}
