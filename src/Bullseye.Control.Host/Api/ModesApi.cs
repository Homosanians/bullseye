using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.HomeAway;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>The active mode and why: <c>schedule</c>, <c>manual_until</c> (with <paramref name="Until"/>), <c>manual_held</c> or <c>manual_no_scheduled_change</c>.</summary>
public sealed record ActiveModeModel(string Mode, string Reason, DateTimeOffset? Until);

/// <summary>A mode there is to switch to: <c>home</c> and <c>away</c>, both built in.</summary>
public sealed record ModeInfoModel(string Id, bool BuiltIn);

/// <summary>Who switched: <paramref name="Kind"/> is <c>user</c> or <c>token</c>.</summary>
public sealed record ModeActorModel(string Kind, string Id, string Name);

/// <summary>The manual switch in effect or stored: its mode, when the server made it, and <paramref name="Hold"/> <c>schedule</c> or <c>indefinite</c>. <paramref name="By"/> is null for a token, which is not told who.</summary>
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

/// <summary>A mode token as it is listed: its name, who made it (their name then), when, and when it was last used. Never its secret.</summary>
public sealed record ModeTokenModel(string Id, string Name, string CreatedBy, DateTimeOffset Created, DateTimeOffset? LastUsed);

/// <summary>The mode tokens, oldest first.</summary>
public sealed record ModeTokensModel(IReadOnlyList<ModeTokenModel> Items);

/// <summary>A token just made and its secret: the one answer that holds the secret.</summary>
public sealed record ModeTokenCreatedModel(ModeTokenModel Token, string Secret);

/// <summary>A new mode token's name: what the "Mode changed" log names it by.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateModeTokenRequest(string? Name);

/// <summary>
/// Set up as suggested: where the perimeter is, as the filter editor's places. <paramref name="Whole"/> the cameras on their whole picture,
/// <paramref name="Zoned"/> each camera in some of its zones (camera id to zone ids). At least one is required: the perimeter is never guessed.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SuggestedSetupRequest(IReadOnlyList<string?>? Whole, IReadOnlyDictionary<string, IReadOnlyList<string?>?>? Zoned);

/// <summary>The suggested filters, Perimeter at night then Any person, and <paramref name="Already"/> true when both were there, so nothing was made.</summary>
public sealed record SuggestedSetupModel(IReadOnlyList<string> FilterIds, bool Already);

/// <summary>
/// Home and Away (2026-11-23). <c>GET modes</c> for any signed-in user; <c>PUT</c> and <c>DELETE modes/active</c> (switch, and back to the
/// schedule) for whoever holds <see cref="Permissions.SwitchMode"/>; <c>PUT modes/schedule</c> for admins. The first three also take an
/// access token with the right for it (<see cref="TokenGate"/>); admins alone list, make and revoke tokens (<c>modes/tokens</c>), and only
/// the answer that makes one holds its secret.
/// </summary>
public static class ModesApi
{
    /// <summary>The largest body these routes read: 168 ids of a few characters each fit many times over.</summary>
    public const int MaxBodyBytes = 16 * 1024;

    internal const string HoldSchedule = "schedule";
    internal const string HoldIndefinite = "indefinite";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder modes = api.MapGroup("modes").WithTags("Modes");

        modes.MapGet(string.Empty, (HttpContext context, ModeClock clock) => Answer(context, clock))
            .WithName("GetModes")
            .AcceptsToken()
            .RequireAccess(AccessAction.SeeMode)
            .Produces<ModesModel>();

        modes.MapPut("active", SwitchAsync)
            .WithName("SwitchMode")
            .AcceptsToken()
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
                return Answer(context, clock);
            })
            .WithName("BackToModeSchedule")
            .AcceptsToken()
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

        modes.MapPost("suggested", SetUpAsSuggestedAsync)
            .WithName("SetUpModesAsSuggested")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<SuggestedSetupRequest>()
            .Produces<SuggestedSetupModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        MapTokens(modes);
    }

    /// <summary>
    /// Set up as suggested: the two filters, the admin's subscriptions, and automatic autotrack per mode where no value is set.
    /// Only when asked; a second run makes nothing and answers the filters there are.
    /// </summary>
    private static async Task<IResult> SetUpAsSuggestedAsync(
        HttpContext context, ControlDatabase database, CameraStore cameras, ZoneStore zones, ModeStore modes, SettingsStore settings, ModeClock clock, TimeProvider time)
    {
        JsonBody.Read<SuggestedSetupRequest> body = await JsonBody.ReadAsync<SuggestedSetupRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        (SuggestedPlaces? places, List<FieldError> errors) = PlacesOf(body.Value!, cameras, zones);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        UserRecord user = context.SignedInUser()!;
        SuggestedResult result = SuggestedSetup.Run(database, user.Id, places!, time.GetUtcNow());
        if (result.NeedsPlaces)
        {
            return Problems.Invalid(new FieldError("whole", NeedsPlaces));
        }

        if (result.Already)
        {
            return Results.Ok(new SuggestedSetupModel(result.FilterIds, Already: true));
        }

        foreach (Filter made in result.Made)
        {
            context.Record(context.Audit(AuditActions.FilterChanged, $"{user.Name} created the filter {made.Name} (Set up as suggested).", target: made.Id));
        }

        IReadOnlyList<string> set = SuggestedSetup.SetAutotrack(modes);
        foreach (string mode in set)
        {
            context.Record(AuditActions.SettingsChanged, $"{user.Name} changed the settings of {ModeClock.NameOf(mode)}: {SettingPaths.AutotrackEnabled}.", null);
        }

        if (set.Contains(clock.Current.Mode, StringComparer.Ordinal))
        {
            settings.NoteActiveModeChanged();
        }

        return Results.Ok(new SuggestedSetupModel(result.FilterIds, Already: false));
    }

    private const string NeedsPlaces = "Pick the cameras or zones of the perimeter: Bullseye does not guess them.";

    /// <summary>
    /// The places picked, each camera known and each zone its camera's. None picked is no places: refused only when the perimeter is to be
    /// made (<see cref="SuggestedResult.NeedsPlaces"/>), as a run that makes only Any person needs none.
    /// </summary>
    private static (SuggestedPlaces? Places, List<FieldError> Errors) PlacesOf(SuggestedSetupRequest request, CameraStore cameras, ZoneStore zones)
    {
        var errors = new List<FieldError>();
        IReadOnlyList<string?> wholeSent = request.Whole ?? [];
        IReadOnlyDictionary<string, IReadOnlyList<string?>?> zonedSent = request.Zoned ?? new Dictionary<string, IReadOnlyList<string?>?>();

        var whole = new List<string>();
        for (int i = 0; i < wholeSent.Count; i++)
        {
            if (wholeSent[i] is not { } id || cameras.Find(id) is null)
            {
                errors.Add(new FieldError(string.Create(CultureInfo.InvariantCulture, $"whole[{i}]"), "No such camera."));
            }
            else if (!whole.Contains(id, StringComparer.Ordinal))
            {
                whole.Add(id);
            }
        }

        var zoned = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach ((string cameraId, IReadOnlyList<string?>? sent) in zonedSent)
        {
            string field = $"zoned.{cameraId}";
            if (cameras.Find(cameraId) is null)
            {
                errors.Add(new FieldError(field, "No such camera."));
                continue;
            }

            if (whole.Contains(cameraId, StringComparer.Ordinal))
            {
                errors.Add(new FieldError(field, "Pick the camera's whole picture or some of its zones, not both."));
                continue;
            }

            IReadOnlyCollection<string> own = zones.Ids(cameraId);
            string[] ids = [.. (sent ?? []).OfType<string>().Distinct(StringComparer.Ordinal)];
            if (ids.Length == 0)
            {
                errors.Add(new FieldError(field, "Pick at least one of the camera's zones, or its whole picture."));
            }
            else if (ids.FirstOrDefault(id => !own.Contains(id)) is { } unknown)
            {
                errors.Add(new FieldError(field, $"The camera has no zone {unknown}."));
            }
            else
            {
                zoned[cameraId] = ids;
            }
        }

        return errors.Count > 0 ? (null, errors) : (new SuggestedPlaces(whole, zoned), errors);
    }

    /// <summary>What a mode token may do: see the mode and switch it.</summary>
    private const TokenRights ModeRights = TokenRights.SeeMode | TokenRights.SwitchMode;

    /// <summary>The tokens that are the mode's alone. One that may do more is not shown here, where it would pass for less than it is.</summary>
    private static IEnumerable<AccessToken> OfTheMode(AccessTokens tokens) =>
        tokens.List().Where(token => token.Rights != TokenRights.None && (token.Rights & ~ModeRights) == TokenRights.None);

    private static void MapTokens(RouteGroupBuilder modes)
    {
        modes.MapGet("tokens", (AccessTokens tokens) => Results.Ok(new ModeTokensModel([.. OfTheMode(tokens).Select(TokenModel)])))
            .WithName("ListModeTokens")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces<ModeTokensModel>();

        modes.MapPost("tokens", CreateTokenAsync)
            .WithName("CreateModeToken")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .TakesJson<CreateModeTokenRequest>()
            .Produces<ModeTokenCreatedModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        modes.MapDelete("tokens/{tokenId}", (string tokenId, HttpContext context, AccessTokens tokens) =>
            {
                if (!OfTheMode(tokens).Any(token => string.Equals(token.Id, tokenId, StringComparison.Ordinal)) || tokens.Revoke(tokenId) is not { } revoked)
                {
                    return Problems.Missing("The token");
                }

                context.Record(AuditActions.SettingsChanged, $"{context.SignedInUser()?.Name ?? "Someone"} revoked the access token {revoked.Name}.");
                return Results.NoContent();
            })
            .WithName("RevokeModeToken")
            .RequireAccess(AccessAction.ChangeSystemSettings)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> CreateTokenAsync(HttpContext context, AccessTokens tokens)
    {
        JsonBody.Read<CreateModeTokenRequest> body = await JsonBody.ReadAsync<CreateModeTokenRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        string name = body.Value!.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > AccessTokens.MaxNameLength || name.Any(char.IsControl))
        {
            return Problems.Invalid(new FieldError("name", $"Give the token a name of 1 to {AccessTokens.MaxNameLength} characters."));
        }

        UserRecord user = context.SignedInUser()!;
        if (tokens.Create(name, ModeRights, cameras: null, expires: null, user.Id, user.Name, out TokenNotMade? why) is not { } made)
        {
            // An admin no more since the request was let in: refused as anyone who is none.
            return why == TokenNotMade.MakerIsNoAdmin
                ? Access.Refuse(context, context.Principal()!, AccessAction.ChangeSystemSettings, null, AccessReason.AdminOnly)
                : Problems.Invalid(new FieldError("name", "A token with this name exists. Choose another name."));
        }

        context.Record(AuditActions.SettingsChanged, $"{user.Name} made the access token {made.Token.Name}.");

        // The one answer that holds the secret: kept by no cache on the way.
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new ModeTokenCreatedModel(TokenModel(made.Token), made.Key), statusCode: StatusCodes.Status201Created);
    }

    private static ModeTokenModel TokenModel(AccessToken token) => new(token.Id, token.Name, token.CreatedByName, token.Created, token.LastUsed);

    private static async Task<IResult> SwitchAsync(HttpContext context, ModeClock clock)
    {
        JsonBody.Read<SwitchModeRequest> body = await JsonBody.ReadAsync<SwitchModeRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        return Switch(context, clock, body.Value!.Mode, body.Value.Hold) ?? Answer(context, clock);
    }

    /// <summary>Switches to <paramref name="mode"/> for whoever asks, a user or a token, and audits it. The API for programs switches with this too.</summary>
    /// <returns>Null when it is switched; else what is wrong with the request, and nothing has changed.</returns>
    internal static IResult? Switch(HttpContext context, ModeClock clock, string? mode, string? hold)
    {
        var errors = new List<FieldError>();
        if (mode is null || !BuiltInModes.All.Contains(mode, StringComparer.Ordinal))
        {
            errors.Add(new FieldError("mode", $"Choose one of: {string.Join(", ", BuiltInModes.All)}."));
        }

        ManualHold? held = hold switch
        {
            null or HoldSchedule => ManualHold.UntilNextScheduledChange,
            HoldIndefinite => ManualHold.Indefinite,
            _ => null,
        };
        if (held is null)
        {
            errors.Add(new FieldError("hold", "Choose schedule or indefinite."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        clock.Switch(mode!, held!.Value, ActorOf(context));
        return null;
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
        return Answer(context, clock);
    }

    /// <summary>The validator's path (<c>modes.schedule[3]</c>) as the field of this body (<c>hours[3]</c>).</summary>
    private static string FieldOf(string path)
    {
        int bracket = path.IndexOf('[', StringComparison.Ordinal);
        return bracket >= 0 ? "hours" + path[bracket..] : "hours";
    }

    /// <summary>Who a switch is written down under: the token of the request, else its user.</summary>
    internal static ModeActor ActorOf(HttpContext context)
    {
        if (context.Token() is { } token)
        {
            return new ModeActor(ModeActor.Token, token.Id, token.Name, ClientAddress.Of(context)?.ToString());
        }

        UserRecord user = context.SignedInUser()!;
        return new ModeActor(ModeActor.User, user.Id, user.Name, ClientAddress.Of(context)?.ToString());
    }

    /// <summary>The modes for whoever asks. A token is not told who switched: that is a user's or another token's name.</summary>
    private static IResult Answer(HttpContext context, ModeClock clock) => Results.Ok(Model(clock, tellsWho: context.TokenPrincipal() is null));

    private static ModesModel Model(ModeClock clock, bool tellsWho)
    {
        ActiveMode active = clock.Current;
        ModeState state = clock.State;
        // The switch only while it is what decides: once its hold has ended, the schedule does, and no switch is shown.
        ManualModeModel? manual = state.Manual is { } m && active.Reason != ActiveModeReason.Schedule
            ? new ManualModeModel(
                m.Mode,
                m.SetAt,
                m.Hold == ManualHold.Indefinite ? HoldIndefinite : HoldSchedule,
                tellsWho && state.By is { } by ? new ModeActorModel(by.Kind, by.Id, by.Name) : null)
            : null;
        return new ModesModel(
            new ActiveModeModel(active.Mode, ModeClock.ReasonName(active.Reason), active.Until),
            [.. BuiltInModes.All.Select(id => new ModeInfoModel(id, BuiltIn: true))],
            state.Schedule?.Hours,
            manual,
            clock.NextScheduledChange());
    }
}
