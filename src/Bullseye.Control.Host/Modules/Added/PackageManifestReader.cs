using System.Globalization;
using System.Text;
using System.Text.Json;
using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules.Added;
using Bullseye.Control.Host.Api;

namespace Bullseye.Control.Host.Modules.Added;

/// <summary>
/// Reads the manifest an added module sends. The text comes from a program Bullseye does not know, so nothing in it throws: it is read
/// whole, or refused with every mistake at once, each under the field it is in (<c>events[0].icon</c>, or <c>$</c> for the whole text). The
/// answer stays small whatever is sent: at most 50 mistakes, and the name of a field is cut and shows nothing hidden.
/// </summary>
public static class PackageManifestReader
{
    private const int MaxBytes = 64 * 1024;

    private const int MostErrors = 50;

    private const int LongestPath = 120;

    private const string Whole = "$";

    private static readonly HashSet<string> NoIds = [];

    private static readonly ManifestSchema Schema = ManifestSchema.Package();

    /// <summary>
    /// A manifest as <see cref="PackageManifestWriter"/> wrote it; null for what is none, or is one no more in this version. It is not asked again
    /// whether its id is a built-in module's: a later Bullseye may have one of that id, and the module goes on beside it, as nothing is kept
    /// under the id. Nor how long it is, as one put together of two can be longer than either.
    /// </summary>
    public static PackageManifest? ReadWritten(string text) => Look(Encoding.UTF8.GetBytes(text), NoIds).Manifest;

    public static (PackageManifest? Manifest, IReadOnlyList<FieldError> Errors) Read(ReadOnlySpan<byte> json, IReadOnlySet<string> builtinIds)
    {
        ArgumentNullException.ThrowIfNull(builtinIds);

        // Some editors put the mark before the text of a file, and it says nothing but that this is UTF-8.
        if (json.StartsWith(Encoding.UTF8.Preamble))
        {
            json = json[Encoding.UTF8.Preamble.Length..];
        }

        return json.Length > MaxBytes ? (null, [new(Whole, "The manifest must be at most 64 KB.")]) : Look(json.ToArray(), builtinIds);
    }

    private static (PackageManifest? Manifest, IReadOnlyList<FieldError> Errors) Look(byte[] json, IReadOnlySet<string> builtinIds)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return (null, [new(Whole, "The manifest is not JSON.")]);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            var errors = new List<FieldError>();
            CheckReadable(root, () => Whole, errors);
            if (errors.Count > 0)
            {
                return (null, errors);
            }

            errors.AddRange(Schema.Problems(root, MostErrors).Select(problem => new FieldError(FieldOf(problem.Path), problem.Message)));

            // What a schema cannot say. A field the schema refused already has its error.
            HashSet<string> refused = [.. errors.Select(error => error.Path)];
            errors.AddRange(BeyondTheSchema(root, builtinIds, refused).Where(error => !refused.Contains(error.Path)).Take(MostErrors - errors.Count));
            return errors.Count > 0 ? (null, errors) : (ManifestOf(root), errors);
        }
    }

    /// <summary>
    /// The fields written twice, whose meaning would depend on who reads them, and the strings that are JSON and no text (half a surrogate
    /// pair), which throw when they are read. Everything after may read any string. A path is put together only for an error, and the walk ends with
    /// the last one there is room for: a long name over a long list would otherwise be copied once for each item.
    /// </summary>
    private static void CheckReadable(JsonElement value, Func<string> path, List<FieldError> errors)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    if (errors.Count >= MostErrors)
                    {
                        return;
                    }

                    if (TextOf(() => property.Name) is not { } name)
                    {
                        errors.Add(new(FieldOf(path()), "A field's name is not readable text."));
                        continue;
                    }

                    if (!seen.Add(name))
                    {
                        errors.Add(new(FieldOf(ManifestSchema.Under(path(), name)), "The field is written twice."));
                    }

                    CheckReadable(property.Value, () => ManifestSchema.Under(path(), name), errors);
                }

                break;
            case JsonValueKind.Array:
                int i = 0;
                foreach (JsonElement item in value.EnumerateArray())
                {
                    if (errors.Count >= MostErrors)
                    {
                        return;
                    }

                    int at = i++;
                    CheckReadable(item, () => string.Create(CultureInfo.InvariantCulture, $"{path()}[{at}]"), errors);
                }

                break;
            case JsonValueKind.String when TextOf(value.GetString) is null:
                errors.Add(new(FieldOf(path()), "The field is not readable text."));
                break;
            default:
                break;
        }
    }

    private static string? TextOf(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>A schema's path as the API names fields: without the root, and fit to be shown.</summary>
    private static string FieldOf(string path) => PlainWords.Shown(path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path, LongestPath);

    /// <summary>Asked of a manifest of any shape, so that its other mistakes are told beside a wrong shape: a part that is not there, or a list refused as a whole, is passed over.</summary>
    private static IEnumerable<FieldError> BeyondTheSchema(JsonElement root, IReadOnlySet<string> builtinIds, HashSet<string> refused)
    {
        if (Part(root, "id") is { ValueKind: JsonValueKind.String } id && builtinIds.Contains(id.GetString()!))
        {
            yield return new("id", "A module that is part of Bullseye has this id.");
        }

        if (Part(root, "author") is { } author && !IsPlain(author))
        {
            yield return NotPlain("author");
        }

        IEnumerable<FieldError> lists = (refused.Contains("rights") ? [] : Rights(root)).Concat(refused.Contains("events") ? [] : Events(root, refused));
        foreach (FieldError error in Words(root, "name", refused).Concat(lists))
        {
            yield return error;
        }
    }

    private static IEnumerable<FieldError> Words(JsonElement parent, string path, HashSet<string> refused)
    {
        if (refused.Contains(path) || Part(parent, "name") is not { ValueKind: JsonValueKind.Object } words)
        {
            yield break;
        }

        var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty each in words.EnumerateObject())
        {
            string field = FieldOf(ManifestSchema.Under(path, each.Name));
            if (!languages.Add(each.Name))
            {
                yield return new(field, "The language is written twice.");
            }
            else if (!IsPlain(each.Value))
            {
                yield return NotPlain(field);
            }
        }
    }

    private static IEnumerable<FieldError> Rights(JsonElement root)
    {
        if (Part(root, "rights") is not { ValueKind: JsonValueKind.Array } rights)
        {
            yield break;
        }

        string?[] asked = [.. rights.EnumerateArray().Select(right => right.ValueKind == JsonValueKind.String ? right.GetString() : null)];
        for (int i = 0; i < asked.Length; i++)
        {
            if (NeededBy(asked[i]) is { } needed && !asked.Contains(needed, StringComparer.Ordinal))
            {
                yield return new(string.Create(CultureInfo.InvariantCulture, $"rights[{i}]"), $"{asked[i]} needs the right {needed} too.");
            }
        }
    }

    /// <summary>The right that <paramref name="name"/> cannot stand without, or null when it stands alone or is none.</summary>
    private static string? NeededBy(string? name) =>
        name is null || !ModuleRightRules.TryParse([name], out TokenRights right) || ModuleRightRules.IsClosed(right)
            ? null
            : ModuleRightRules.NamesOf(ModuleRightRules.All)
                .First(other => ModuleRightRules.TryParse([other], out TokenRights with) && ModuleRightRules.IsClosed(right | with));

    private static IEnumerable<FieldError> Events(JsonElement root, HashSet<string> refused)
    {
        if (Part(root, "events") is not { ValueKind: JsonValueKind.Array } events)
        {
            yield break;
        }

        var kinds = new HashSet<string>(StringComparer.Ordinal);
        int i = 0;
        foreach (JsonElement each in events.EnumerateArray())
        {
            string path = string.Create(CultureInfo.InvariantCulture, $"events[{i++}]");
            if (Part(each, "kind") is { ValueKind: JsonValueKind.String } kind && !kinds.Add(kind.GetString()!))
            {
                yield return new($"{path}.kind", "An earlier event has this kind.");
            }

            foreach (FieldError error in Words(each, $"{path}.name", refused))
            {
                yield return error;
            }
        }
    }

    private static FieldError NotPlain(string path) =>
        new(path, "Use plain text: no markup, no line breaks, no hidden characters, and no space at either end.");

    /// <summary>What is no string is the schema's to refuse.</summary>
    private static bool IsPlain(JsonElement value) => value.ValueKind != JsonValueKind.String || PlainWords.IsName(value.GetString()!);

    private static JsonElement? Part(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement part) ? part : null;

    private static PackageManifest ManifestOf(JsonElement root)
    {
        _ = ModuleRightRules.TryParse(root.GetProperty("rights").EnumerateArray().Select(right => right.GetString()!), out TokenRights rights);
        return new PackageManifest(
            root.GetProperty("id").GetString()!,
            root.GetProperty("version").GetString()!,
            WordsOf(root),
            root.GetProperty("author").GetString()!,
            rights,
            [
                .. root.GetProperty("events").EnumerateArray().Select(each => new PackageEvent(
                    each.GetProperty("kind").GetString()!, WordsOf(each), Part(each, "icon")?.GetString())),
            ]);
    }

    private static ModuleWords WordsOf(JsonElement named) =>
        new(named.GetProperty("name").EnumerateObject().ToDictionary(each => each.Name, each => each.Value.GetString()!, StringComparer.Ordinal));
}
