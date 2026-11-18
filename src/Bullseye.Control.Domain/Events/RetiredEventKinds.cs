using System.Reflection;
using System.Text.Json;

namespace Bullseye.Control.Domain.Events;

/// <summary>
/// The event kinds modules made once and make no more (their manifests' <c>retiredEventKinds</c>, read from the manifests this assembly
/// embeds, so no module is named here). Rows of them stay in the log until retention removes them, but nothing a person sees reads them: no
/// list, count, kind picker, filter or notice.
/// </summary>
public static class RetiredEventKinds
{
    private static readonly Lazy<IReadOnlySet<(string Source, string Kind)>> Read = new(ReadManifests);

    /// <summary>Every retired kind, as source and kind.</summary>
    public static IReadOnlySet<(string Source, string Kind)> All => Read.Value;

    /// <summary>Whether events of this source and kind are retired.</summary>
    public static bool Has(string source, string kind) => All.Contains((source, kind));

    /// <summary>The query condition that leaves retired kinds out, over the two columns; empty when there are none.</summary>
    public static string NotRetired(string source, string kind) =>
        All.Count == 0
            ? string.Empty
            : "NOT (" + string.Join(" OR ", All.Order().Select(each => $"({source} = {Quoted(each.Source)} AND {kind} = {Quoted(each.Kind)})")) + ")";

    /// <summary>Splits a manifest's <c>source.kind</c> at its first dot.</summary>
    public static (string Source, string Kind) Parts(string sourceKind)
    {
        ArgumentNullException.ThrowIfNull(sourceKind);
        return sourceKind.IndexOf('.', StringComparison.Ordinal) is int dot and > 0 ? (sourceKind[..dot], sourceKind[(dot + 1)..]) : (sourceKind, string.Empty);
    }

    private static string Quoted(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static HashSet<(string Source, string Kind)> ReadManifests()
    {
        var kinds = new HashSet<(string Source, string Kind)>();
        Assembly assembly = typeof(RetiredEventKinds).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("modules/", StringComparison.Ordinal)))
        {
            using Stream stream = assembly.GetManifestResourceStream(name)!;
            using var document = JsonDocument.Parse(stream);
            if (document.RootElement.TryGetProperty("retiredEventKinds", out JsonElement retired))
            {
                foreach (JsonElement kind in retired.EnumerateArray())
                {
                    kinds.Add(Parts(kind.GetString()!));
                }
            }
        }

        return kinds;
    }
}
