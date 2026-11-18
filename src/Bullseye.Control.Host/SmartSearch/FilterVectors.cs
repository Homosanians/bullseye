using Bullseye.Control.Domain.Filters;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// What a filter's <c>describes</c> condition reads of the box (1g D14), for the module that contributes it: a sentence's kept vectors
/// (<see cref="TextVectorCache"/>, never the worker: a saved filter needs it no more once its sentence was read), each with its model's
/// bands from the catalogue, and an object's best cosine to one of them (<see cref="VectorSearch.BestOf"/>). Given to a filter's context by
/// <see cref="Over"/>; nothing is read until a <c>describes</c> condition asks.
/// </summary>
/// <param name="module">The module whose image vectors a sentence is compared with, by its manifest id (core code never names one).</param>
/// <param name="bands">The bands of an embedding model's vectors by model and version; null when the catalogue has none.</param>
public sealed class FilterVectors(string module, TextVectorCache texts, VectorSearch search, Func<string, string, ScoreBands?> bands)
{
    /// <summary>An object's stored attribute values, for an event no module enriched; none is read without it.</summary>
    public Func<string, IReadOnlyList<StoredAttributeValue>>? StoredAttributes { get; init; }

    /// <summary>The module's least confidence on a camera, which a stored attribute value must reach.</summary>
    public Func<string, double>? AttributeLeast { get; init; }

    /// <summary>The box's one, from its services; null when no module contributes <c>describes</c> (a sentence then passes nothing).</summary>
    public static FilterVectors? From(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetService(typeof(IReadOnlyList<FilterVectors>)) is IReadOnlyList<FilterVectors> { Count: > 0 } all ? all[0] : null;
    }

    /// <summary>The module whose vectors these are.</summary>
    public string Module { get; } = string.IsNullOrEmpty(module) ? throw new ArgumentException("A module id is needed.", nameof(module)) : module;

    /// <summary>The sentence's kept vectors, one per model and version that read it; none when it was never read or no longer kept.</summary>
    public IReadOnlyList<TextVector> Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. texts.Kept(text).Select(row => new TextVector(Module, row.Model, row.ModelVersion, row.Vector, bands(row.Model, row.ModelVersion)))];
    }

    /// <summary>Whether the box keeps a vector of the sentence: what <see cref="FilterConditions.Check"/> asks before a filter holding it is saved.</summary>
    public bool IsRead(string text) => Of(text).Count > 0;

    /// <summary>The object's best cosine to the vector over its image vectors of the vector's model and version; null when it has none.</summary>
    public double? Best(string objectId, TextVector vector)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        ArgumentNullException.ThrowIfNull(vector);
        if (!string.Equals(vector.Module, Module, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return search.BestOf(objectId, EmbeddingVectors.Decode(vector.Vector), vector.Model, vector.ModelVersion);
        }
        catch (ArgumentException)
        {
            // A kept vector that cannot be read scores nothing, as the query form's cosine is null for it.
            return null;
        }
    }

    /// <summary>The context with the lookups of the module's conditions: a sentence's vectors and an object's stored attributes.</summary>
    public FilterContext Over(FilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        FilterContext read = context with { TextVectors = Of, BestCosine = Best };
        return StoredAttributes is { } stored && AttributeLeast is { } least
            ? read with { StoredAttributes = stored, StoredAttributesModule = Module, Cameras = [.. context.Cameras.Select(camera => camera with { AttributeLeast = least(camera.CameraId) })] }
            : read;
    }
}
