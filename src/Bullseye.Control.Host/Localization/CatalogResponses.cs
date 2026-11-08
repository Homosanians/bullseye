using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Localization;

namespace Bullseye.Control.Host.Localization;

/// <summary>One namespace in one language as the catalog route sends it: nested JSON and its ETag.</summary>
/// <param name="Body">The UTF-8 JSON.</param>
/// <param name="ETag">A quoted strong tag of the body.</param>
public sealed record CatalogResponse(byte[] Body, string ETag);

/// <summary>
/// The catalog route's answers, made once per resolved language and namespace and kept: the route needs no session, so a request
/// must not cost a merge, a serialisation and a hash each time. The shipped catalogs never change while the process runs; a layer
/// that can (an admin override) will clear this when it changes.
/// </summary>
public sealed class CatalogResponses(CatalogChain catalogs)
{
    private readonly ConcurrentDictionary<(string Locale, string Ns), CatalogResponse> made = new();

    /// <summary>The answer for a language already resolved (<see cref="CatalogChain.Resolve"/>) and a namespace that exists.</summary>
    public CatalogResponse For(string resolvedLocale, string ns) =>
        made.GetOrAdd((resolvedLocale, ns), key =>
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(Nested(catalogs.Merged(key.Locale, key.Ns)));
            return new CatalogResponse(body, $"\"{Convert.ToHexStringLower(SHA256.HashData(body).AsSpan(0, 16))}\"");
        });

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
}
