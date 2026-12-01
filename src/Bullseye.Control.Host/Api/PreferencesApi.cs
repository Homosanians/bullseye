using Bullseye.Control.Domain.Access;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Api;

/// <summary>The signed-in user's preferences: the theme (<c>system</c>, <c>light</c>, <c>dark</c>) and the language; null for never saved.</summary>
public sealed record PreferencesModel(string? Theme, string? Language);

/// <summary>The body of <c>PUT me/preferences</c>. What is left out (or null) keeps what is stored.</summary>
public sealed record PreferencesRequest(string? Theme, string? Language);

/// <summary>
/// What follows one person from browser to browser: Preferences › Account's theme and language. Both routes are the
/// signed-in user's own and take no user id, so nobody, an admin included, reads or changes another user's. Not audited: a theme is no
/// change to what Bullseye does, and the top bar's quick switch would fill the log.
/// </summary>
public static class PreferencesApi
{
    public const int MaxBodyBytes = 4 * 1024;

    private static readonly string[] Themes = ["system", "light", "dark"];

    /// <summary>The languages the app has catalogs for; more join as translations ship.</summary>
    private static readonly string[] Languages = ["en"];

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        RouteGroupBuilder group = api.MapGroup(string.Empty).WithTags("Preferences");

        group.MapGet("me/preferences", GetMine)
            .RequireAccess(AccessAction.UseApp)
            .WithName("GetMyPreferences")
            .Produces<PreferencesModel>();

        group.MapPut("me/preferences", PutMineAsync)
            .RequireAccess(AccessAction.UseApp)
            .WithName("SaveMyPreferences")
            .TakesJson<PreferencesRequest>()
            .Produces<PreferencesModel>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static PreferencesModel Describe(UserPreferences preferences) => new(preferences.Theme, preferences.Language);

    private static IResult GetMine(HttpContext context, UserPreferencesStore store) =>
        Results.Ok(Describe(store.Of(context.SignedInUser()!.Id)));

    private static async Task<IResult> PutMineAsync(HttpContext context, UserPreferencesStore store)
    {
        JsonBody.Read<PreferencesRequest> body = await JsonBody.ReadAsync<PreferencesRequest>(context, MaxBodyBytes).ConfigureAwait(false);
        if (body.Problem is not null)
        {
            return body.Problem;
        }

        PreferencesRequest request = body.Value!;
        var errors = new List<FieldError>();
        if (request.Theme is { } theme && !Themes.Contains(theme, StringComparer.Ordinal))
        {
            errors.Add(new FieldError("theme", $"Must be one of {string.Join(", ", Themes)}."));
        }

        if (request.Language is { } language && !Languages.Contains(language, StringComparer.Ordinal))
        {
            errors.Add(new FieldError("language", $"Must be one of {string.Join(", ", Languages)}."));
        }

        if (errors.Count > 0)
        {
            return Problems.Invalid([.. errors]);
        }

        string userId = context.SignedInUser()!.Id;
        UserPreferences before = store.Of(userId);
        UserPreferences saved = store.Save(userId, new UserPreferences(request.Theme ?? before.Theme, request.Language ?? before.Language));
        return Results.Ok(Describe(saved));
    }
}
