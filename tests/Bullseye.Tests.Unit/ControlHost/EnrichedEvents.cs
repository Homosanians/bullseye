using System.Text.Json;
using Bullseye.Control.Domain.Events;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>What a module's part of an event's data says, for the tests that read or lay one down.</summary>
internal static class EnrichedEvents
{
    public const string Module = "smart_search";

    public static string Key { get; } = EventEnrichment.KeyOf(Module);

    private static JsonElement Part(BoxEvent e) => JsonDocument.Parse(e.Data[Key]).RootElement;

    public static Dictionary<string, string> Attributes(BoxEvent e) =>
        Part(e).GetProperty(EventEnrichment.AttributesName).Deserialize<Dictionary<string, string>>()!;

    public static string[] Rows(BoxEvent e) => Part(e).GetProperty(EventEnrichment.RowsName).Deserialize<string[]>()!;

    public static double Confidence(BoxEvent e) => Part(e).GetProperty(EventEnrichment.ConfidenceName).GetDouble();

    public static int Vectors(BoxEvent e) => Part(e).GetProperty(EventEnrichment.VectorsName).GetInt32();

    /// <summary>A part naming these values, each at its confidence, with these rows.</summary>
    public static string PartOf(IReadOnlyDictionary<string, string> values, IReadOnlyDictionary<string, double> confidences, IEnumerable<string>? rows = null, int vectors = 1, bool quiet = false) =>
        EventEnrichment.Json(values, confidences, rows ?? [], confidences.Values.DefaultIfEmpty(0).Max(), vectors, quiet);
}
