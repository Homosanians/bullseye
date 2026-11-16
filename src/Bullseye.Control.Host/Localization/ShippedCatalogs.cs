using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bullseye.Control.Domain.Localization;

namespace Bullseye.Control.Host.Localization;

/// <summary>
/// The catalogs shipped in the control host: <c>locales/&lt;lang&gt;/&lt;ns&gt;.json</c> from the repository's root, embedded at build
/// (the same files the web app's types are made from), read once. Nested JSON objects become dotted keys.
/// </summary>
public sealed partial class ShippedCatalogs : ICatalogLayer
{
    private const string Prefix = "locales/";

    private readonly Dictionary<string, Dictionary<string, IReadOnlyDictionary<string, string>>> byLocale;

    private ShippedCatalogs(Dictionary<string, Dictionary<string, IReadOnlyDictionary<string, string>>> byLocale)
    {
        this.byLocale = byLocale;
    }

    public CatalogLayerKind Kind => CatalogLayerKind.Shipped;

    public IReadOnlyCollection<string> Locales => byLocale.Keys;

    public IReadOnlyDictionary<string, string>? Messages(string locale, string ns) =>
        byLocale.TryGetValue(locale, out var namespaces) && namespaces.TryGetValue(ns, out var messages) ? messages : null;

    /// <summary>The catalogs embedded in this assembly.</summary>
    public static ShippedCatalogs Builtin()
    {
        Assembly assembly = typeof(ShippedCatalogs).Assembly;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string name in assembly.GetManifestResourceNames())
        {
            // MSBuild writes the folder with the build machine's separator.
            string path = name.Replace('\\', '/');
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            using Stream stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The embedded catalog {name} cannot be read.");
            using var reader = new StreamReader(stream);
            files[path[Prefix.Length..]] = reader.ReadToEnd();
        }

        return FromFiles(files);
    }

    /// <summary>Catalogs from <c>"&lt;lang&gt;/&lt;ns&gt;.json"</c> to its text.</summary>
    public static ShippedCatalogs FromFiles(IReadOnlyDictionary<string, string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var byLocale = new Dictionary<string, Dictionary<string, IReadOnlyDictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, string json) in files)
        {
            Match match = CatalogPath().Match(path);
            if (!match.Success)
            {
                throw new InvalidOperationException($"{path} is not <lang>/<ns>.json.");
            }

            var messages = new Dictionary<string, string>(StringComparer.Ordinal);
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                Flatten(document.RootElement, string.Empty, messages, path);
            }

            string locale = match.Groups["locale"].Value;
            if (!byLocale.TryGetValue(locale, out var namespaces))
            {
                namespaces = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
                byLocale[locale] = namespaces;
            }

            namespaces[match.Groups["ns"].Value] = messages;
        }

        return new ShippedCatalogs(byLocale);
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> into, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"{path}: {(prefix.Length == 0 ? "the catalog" : prefix)} is not an object of messages.");
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            string key = prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}";
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                into[key] = property.Value.GetString()!;
            }
            else
            {
                Flatten(property.Value, key, into, path);
            }
        }
    }

    [GeneratedRegex(@"^(?<locale>[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*)/(?<ns>[a-z][a-z0-9_-]{0,63})\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex CatalogPath();
}
