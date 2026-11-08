using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Localization;

namespace Bullseye.Control.Host.Api;

/// <summary>
/// The UI text catalogs: <c>GET i18n/{locale}/{ns}.json</c>, one namespace in one language as nested JSON, the way
/// i18next reads it. Open without a session (the sign-in form needs its words, and a catalog says nothing about the box) and to a
/// user who must change their password first (that screen needs them too). A language the box has no catalog for gets its nearest
/// one, else English, and <c>Content-Language</c> says which. An ETag with <c>no-cache</c> lets the browser ask each time and get
/// a 304 while the catalog is unchanged.
/// </summary>
public static partial class I18nApi
{
    /// <summary>The route's path below the API, for the password-change gate.</summary>
    public const string PathPrefix = "/api/v1/i18n/";

    public static void Map(RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("i18n/{locale}/{ns}.json", (string locale, string ns, HttpContext context, CatalogChain catalogs) => Catalog(locale, ns, context, catalogs))
            .WithName("GetCatalog").WithTags("I18n")
            .AllowWithoutSession()
            .Produces<JsonObject>()
            .Produces(StatusCodes.Status304NotModified);
    }

    private static IResult Catalog(string locale, string ns, HttpContext context, CatalogChain catalogs)
    {
        if (!Locale().IsMatch(locale) || !Namespace().IsMatch(ns) || !catalogs.HasNamespace(ns))
        {
            return Problems.Missing("The catalog");
        }

        string resolved = catalogs.Resolve(locale);
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(Nested(catalogs.Merged(resolved, ns)));
        string etag = $"\"{Convert.ToHexStringLower(SHA256.HashData(body).AsSpan(0, 16))}\"";
        HttpResponse response = context.Response;
        response.Headers.CacheControl = "no-cache";
        response.Headers.ETag = etag;
        response.Headers.ContentLanguage = resolved;
        if (context.Request.Headers.IfNoneMatch.Any(value => value is not null && value.Split(',').Any(tag => tag.Trim() == etag)))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        return Results.Bytes(body, "application/json; charset=utf-8");
    }

    /// <summary>Dotted keys back into nested objects, in key order.</summary>
    private static JsonObject Nested(IReadOnlyDictionary<string, string> messages)
    {
        var root = new JsonObject();
        foreach ((string key, string message) in messages.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            string[] parts = key.Split('.');
            JsonObject at = root;
            foreach (string part in parts[..^1])
            {
                if (at[part] is not JsonObject next)
                {
                    next = new JsonObject();
                    at[part] = next;
                }

                at = next;
            }

            at[parts[^1]] = message;
        }

        return root;
    }

    [GeneratedRegex(@"^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex Locale();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex Namespace();
}
