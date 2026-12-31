using System.Globalization;
using System.Text.Json.Serialization;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Audit;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Integration;
using Bullseye.Control.Host.Store;
using Bullseye.Control.Host.Tokens;

namespace Bullseye.Control.Host.Api;

/// <summary>The last right a token was refused for: <paramref name="Right"/> as in <see cref="AccessTokenModel.Rights"/>.</summary>
public sealed record RefusedRightModel(string Right, DateTimeOffset At);

/// <summary>An access token as it is listed. Never its key.</summary>
/// <param name="Rights">What it may do: <c>read</c>, <c>images</c>, <c>names</c>, <c>see_mode</c>, <c>switch_mode</c>.</param>
/// <param name="Cameras">The cameras it reads; null for all of them, later ones too, and for a token that reads none of them (without <c>read</c>).</param>
/// <param name="CreatedBy">The name of the administrator who made it, as it was then.</param>
/// <param name="CreatedById">Their id.</param>
/// <param name="MakerActive">False while they are disabled: every request with the token is refused until they are enabled again.</param>
/// <param name="Expires">When it stops working; null for never.</param>
/// <param name="LastUsed">To the minute; null before its first use.</param>
/// <param name="ReplacedBy">The id of the token made to take its place; null while none was, and again once this one is given another end.</param>
/// <param name="Refused">The last right it asked for and does not have, since the server started; null for none.</param>
public sealed record AccessTokenModel(
    string Id,
    string Name,
    IReadOnlyList<string> Rights,
    IReadOnlyList<string>? Cameras,
    string CreatedBy,
    string CreatedById,
    bool MakerActive,
    DateTimeOffset Created,
    DateTimeOffset? Expires,
    DateTimeOffset? LastUsed,
    string? ReplacedBy,
    RefusedRightModel? Refused);

/// <summary>A token just made and its key: the one answer that holds the key.</summary>
public sealed record AccessTokenCreatedModel(AccessTokenModel Token, string Key);

/// <summary>
/// A new token. <paramref name="Cameras"/> null is all cameras, later ones too, and <paramref name="ExpiresInDays"/> (30, 365 or null) null
/// is no end: both must be sent, so that what was left out is never taken for the widest there is.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NewAccessTokenRequest(
    string? Name,
    IReadOnlyList<string?>? Rights,
    [property: JsonRequired] IReadOnlyList<string?>? Cameras,
    [property: JsonRequired] int? ExpiresInDays);

/// <summary>A new token as <see cref="NewAccessTokenRequest"/>, and when the one it replaces stops: <c>now</c> or <c>in24Hours</c>.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReplaceAccessTokenRequest(
    string? Name,
    IReadOnlyList<string?>? Rights,
    [property: JsonRequired] IReadOnlyList<string?>? Cameras,
    [property: JsonRequired] int? ExpiresInDays,
    string? OldStops);

/// <summary>How long a token works from now: 30 or 365 days, or null for no end. It must be sent. Nothing else of a token changes.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccessTokenExpiryRequest([property: JsonRequired] int? ExpiresInDays);

/// <summary>
/// The access tokens, for administrators (<see cref="AccessAction.ManageUsers"/> on every route): listed, made, given another end, replaced
/// and revoked. The key is in the answer that made the token, once, and in no other. Rights and cameras never change: a token that needs
/// more is replaced. Each change is audited with the token's name, and with its id as the target. No message repeats a submitted value.
/// </summary>
public static class AccessTokensApi
{
    /// <summary>The largest body a route here reads. A token names cameras, each at most 64 characters.</summary>
    public const int MaxBodyBytes = 64 * 1024;

    private const AccessAction Action = AccessAction.ManageUsers;

    private const string StopsNow = "now";
    private const string StopsInADay = "in24Hours";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder tokens = api.MapGroup("access-tokens").WithTags("Access tokens");

        tokens.MapGet(string.Empty, (AccessTokens store, AccountStore accounts, RefusedRights refused) =>
                Results.Ok(new ListModel<AccessTokenModel>([.. store.List().Select(token => ModelOf(token, accounts, refused))])))
            .WithName("ListAccessTokens")
            .RequireAccess(Action)
            .Produces<ListModel<AccessTokenModel>>();

        // What a token opens, as OpenAPI: for whoever writes the program. It holds nothing of this server.
        tokens.MapGet("openapi.json", IntegrationDocument.AnswerAsync)
            .WithName("GetApiForProgramsDocument")
            .RequireAccess(Action)
            .Produces(StatusCodes.Status200OK, contentType: "application/json");

        tokens.MapPost(string.Empty, CreateAsync)
            .WithName("CreateAccessToken")
            .RequireAccess(Action)
            .TakesJson<NewAccessTokenRequest>()
            .Produces<AccessTokenCreatedModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tokens.MapPut("{tokenId}/expiry", ExtendAsync)
            .WithName("SetAccessTokenExpiry")
            .RequireAccess(Action)
            .TakesJson<AccessTokenExpiryRequest>()
            .Produces<AccessTokenModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tokens.MapPost("{tokenId}/replacement", ReplaceAsync)
            .WithName("ReplaceAccessToken")
            .RequireAccess(Action)
            .TakesJson<ReplaceAccessTokenRequest>()
            .Produces<AccessTokenCreatedModel>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        tokens.MapDelete("{tokenId}", (string tokenId, HttpContext context, AccessTokens store) =>
            {
                if (store.Revoke(tokenId) is not { } revoked)
                {
                    return Problems.Missing("The token");
                }

                Record(context, revoked, $"revoked the access token {revoked.Name}.");
                return Results.NoContent();
            })
            .WithName("RevokeAccessToken")
            .RequireAccess(Action)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> CreateAsync(HttpContext context, AccessTokens store, AccountStore accounts, CameraStore cameras, RefusedRights refused, TimeProvider time)
    {
        JsonBody.Read<NewAccessTokenRequest> body = await JsonBody.ReadAsync<NewAccessTokenRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        var errors = new List<FieldError>();
        Wanted wanted = Check(body.Value!, cameras, time, errors);
        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        UserRecord user = context.SignedInUser()!;
        if (store.Create(wanted.Name, wanted.Rights, wanted.Cameras, wanted.Expires, user.Id, user.Name, out TokenNotMade? why) is not { } made)
        {
            return NotMade(context, why);
        }

        return Made(context, made.Token, made.Key, body.Value!.ExpiresInDays, accounts, refused);
    }

    private static async Task<IResult> ReplaceAsync(string tokenId, HttpContext context, AccessTokens store, AccountStore accounts, CameraStore cameras, RefusedRights refused, TimeProvider time)
    {
        JsonBody.Read<ReplaceAccessTokenRequest> body = await JsonBody.ReadAsync<ReplaceAccessTokenRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        ReplaceAccessTokenRequest request = body.Value!;
        var errors = new List<FieldError>();
        Wanted wanted = Check(new NewAccessTokenRequest(request.Name, request.Rights, request.Cameras, request.ExpiresInDays), cameras, time, errors);
        if (request.OldStops is not (StopsNow or StopsInADay))
        {
            errors.Add(new FieldError("oldStops", "Choose when the old token stops: now, or in 24 hours."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        bool stopNow = request.OldStops == StopsNow;
        UserRecord user = context.SignedInUser()!;
        if (store.Replace(tokenId, wanted.Name, wanted.Rights, wanted.Cameras, wanted.Expires, stopNow, user.Id, user.Name, out TokenNotMade? why) is not { } made)
        {
            return NotMade(context, why);
        }

        Record(context, made.Old, $"replaced the access token {made.Old.Name}. The old one {(stopNow ? "was stopped at once" : "stops in 24 hours at the latest")}.");
        return Made(context, made.Token, made.Key, request.ExpiresInDays, accounts, refused);
    }

    private static async Task<IResult> ExtendAsync(string tokenId, HttpContext context, AccessTokens store, AccountStore accounts, RefusedRights refused, TimeProvider time)
    {
        JsonBody.Read<AccessTokenExpiryRequest> body = await JsonBody.ReadAsync<AccessTokenExpiryRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        int? days = body.Value!.ExpiresInDays;
        if (!IsOffered(days))
        {
            return Problems.Invalid(WrongDays());
        }

        if (store.Extend(tokenId, EndOf(days, time)) is not { } token)
        {
            return Problems.Missing("The token");
        }

        Record(context, token, $"changed when the access token {token.Name} stops: {(days is { } some ? $"in {Days(some)}" : "never")}.");
        return Results.Ok(ModelOf(token, accounts, refused));
    }

    /// <summary>A new token's fields once they are checked.</summary>
    private sealed record Wanted(string Name, TokenRights Rights, IReadOnlyList<string>? Cameras, DateTimeOffset? Expires);

    private static Wanted Check(NewAccessTokenRequest request, CameraStore cameras, TimeProvider time, List<FieldError> errors)
    {
        string name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > AccessTokens.MaxNameLength || name.Any(char.IsControl))
        {
            errors.Add(new FieldError("name", $"Give the token a name of 1 to {AccessTokens.MaxNameLength} characters."));
        }

        IReadOnlyList<string?> asked = request.Rights ?? [];
        if (!TokenRightRules.TryParse(asked.Select(right => right ?? string.Empty), out TokenRights rights))
        {
            errors.Add(new FieldError("rights", "One of these rights does not exist."));
        }
        else if (rights == TokenRights.None)
        {
            errors.Add(new FieldError("rights", "Choose what the token may do."));
        }
        else if (!TokenRightRules.IsClosed(rights))
        {
            errors.Add(new FieldError("rights", "Pictures and names need reading events too, and switching the mode needs seeing it."));
        }

        // Only reading is about cameras: a token of the mode alone has none to choose.
        List<string>? chosen = null;
        if (rights.HasFlag(TokenRights.Read) && request.Cameras is { } named)
        {
            var known = cameras.List().Select(camera => camera.Id).ToHashSet(StringComparer.Ordinal);
            chosen = [.. named.OfType<string>().Where(known.Contains)];
            if (named.Count == 0)
            {
                errors.Add(new FieldError("cameras", "Choose at least one camera, or all of them."));
            }
            else if (chosen.Count < named.Count)
            {
                errors.Add(UnknownCamera());
            }
        }

        if (!IsOffered(request.ExpiresInDays))
        {
            errors.Add(WrongDays());
        }

        return new Wanted(name, rights, chosen, errors.Count == 0 ? EndOf(request.ExpiresInDays, time) : null);
    }

    private static bool IsOffered(int? days) => days is null or 30 or 365;

    private static FieldError WrongDays() => new("expiresInDays", "Choose 30 days, 365 days or no end.");

    private static FieldError UnknownCamera() => new("cameras", "One of these cameras does not exist.");

    private static DateTimeOffset? EndOf(int? days, TimeProvider time) => days is { } some ? time.GetUtcNow().AddDays(some) : null;

    private static IResult NotMade(HttpContext context, TokenNotMade? why) => why switch
    {
        // An administrator no more since the request was let in: refused as anyone who is none.
        TokenNotMade.MakerIsNoAdmin => Access.Refuse(context, context.Principal()!, Action, null, AccessReason.AdminOnly),
        TokenNotMade.NothingToReplace => Problems.Missing("The token"),

        // Deleted since the request's cameras were looked at.
        TokenNotMade.CameraUnknown => Problems.Invalid(UnknownCamera()),
        _ => Problems.Invalid(new FieldError("name", "A token with this name exists. Choose another name.")),
    };

    private static IResult Made(HttpContext context, AccessToken token, string key, int? days, AccountStore accounts, RefusedRights refused)
    {
        string may = string.Join(", ", RightWords.All.Where(one => token.Rights.HasFlag(one.Right)).Select(one => one.Words));
        string where = !token.Rights.HasFlag(TokenRights.Read) ? string.Empty
            : token.Cameras is not { } cameras ? ", on all cameras"
            : cameras.Count == 1 ? ", on 1 camera"
            : string.Create(CultureInfo.InvariantCulture, $", on {cameras.Count} cameras");
        Record(context, token, $"made the access token {token.Name}: {may}{where}, {(days is { } some ? $"for {Days(some)}" : "with no end")}.");

        // The one answer that holds the key: kept by no cache on the way.
        context.Response.Headers.CacheControl = "no-store";
        return Results.Json(new AccessTokenCreatedModel(ModelOf(token, accounts, refused), key), statusCode: StatusCodes.Status201Created);
    }

    private static string Days(int days) => string.Create(CultureInfo.InvariantCulture, $"{days} days");

    /// <summary>The change in the audit log, the token's id its target: a name may be another token's later.</summary>
    private static void Record(HttpContext context, AccessToken token, string did) =>
        context.Record(context.Audit(AuditActions.SettingsChanged, $"{context.SignedInUser()?.Name ?? "Someone"} {did}", target: token.Id));

    private static AccessTokenModel ModelOf(AccessToken token, AccountStore accounts, RefusedRights refused) => new(
        token.Id,
        token.Name,
        [.. RightWords.All.Where(one => token.Rights.HasFlag(one.Right)).Select(one => TokenRightRules.WireName(one.Right))],
        token.Cameras,
        token.CreatedByName,
        token.CreatedBy,
        TokenGate.PrincipalOf(token, accounts) is not null,
        token.Created,
        token.Expires,
        token.LastUsed,
        token.ReplacedBy,
        refused.Of(token.Id) is { } last ? new RefusedRightModel(TokenRightRules.WireName(last.Right), last.At) : null);
}
