using Bullseye.Control.Domain.Access;
using Bullseye.Control.Domain.Modules;
using Bullseye.Control.Domain.Settings;
using Bullseye.Control.Domain.SmartSearch;
using Bullseye.Control.Host.Api;
using Bullseye.Control.Host.Hosting;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Host.Store;
using Bullseye.Security;

namespace Bullseye.Control.Host.SmartSearch;

/// <summary>
/// The object a search by an example is by, as the answer says it: enough for its chip without asking again. <paramref name="NotComparable"/>
/// says why it cannot be searched by (<see cref="SmartSearchApi.NoVectors"/>, <see cref="SmartSearchApi.OtherModel"/>,
/// <see cref="SmartSearchApi.NotMeasured"/>); null when it was.
/// </summary>
public sealed record SmartSearchSimilarModel(
    string ObjectId, string? EventId, string CameraId, DateTimeOffset From, DateTimeOffset To, string? Label, string? Type, string? NotComparable);

/// <summary>"Find similar": the ranked search by an object's own crops, <c>similarTo</c>.</summary>
public static partial class SmartSearchApi
{
    /// <summary>The reason kind of a result found by an example.</summary>
    public const string SimilarReason = "similar";

    /// <summary>Why an object cannot be searched by: it has no image vector.</summary>
    public const string NoVectors = "no_vectors";

    /// <summary>Why an object cannot be searched by: its vectors are of a model no longer in use.</summary>
    public const string OtherModel = "other_model";

    /// <summary>Why an object cannot be searched by: the catalogue has no image bands for the model in use.</summary>
    public const string NotMeasured = "not_measured";

    /// <summary>The longest object id taken, as <c>objects/{id}</c> takes it.</summary>
    private const int MaxObjectId = 64;

    /// <summary>The checks of <c>similarTo</c>, added to the request's.</summary>
    private static void CheckSimilar(SmartSearchRequest request, string text, List<FieldError> errors)
    {
        if (request.SimilarTo is not { } similarTo)
        {
            return;
        }

        if (similarTo.Length is 0 or > MaxObjectId)
        {
            errors.Add(new FieldError("similarTo", "Give the id of an object."));
        }

        if (text.Length > 0)
        {
            errors.Add(new FieldError("similarTo", "Ask for a description or an example, not both."));
        }
    }

    /// <summary>
    /// The object asked for, with the crops it is compared by: those of the first model in use it has any of, read whatever the search's time.
    /// Null when it does not exist or its camera's recordings are not the viewer's to see: the same answer for both.
    /// </summary>
    private static SimilarSource? FindSimilar(IServiceProvider services, ModuleManifest module, Principal viewer, string id)
    {
        if (services.GetRequiredService<ObjectStore>().Find(id) is not { } row
            || !AccessControl.Decide(viewer, AccessAction.ViewRecordings, row.CameraId).Allowed)
        {
            return null;
        }

        Comparison comparison = Compare(services, module, row.Id);
        string? type = row.EventId is { } eventId && services.GetRequiredService<EventStore>().Find(eventId) is { } detection
            ? $"{detection.Source}.{detection.Kind}"
            : null;
        return new SimilarSource(
            new SmartSearchSimilarModel(row.Id, row.EventId, row.CameraId, row.Start, row.End ?? row.Start, row.Label, type, comparison.NotComparable),
            comparison);
    }

    /// <summary>What an object can be compared by, or why it cannot.</summary>
    private static Comparison Compare(IServiceProvider services, ModuleManifest module, string objectId)
    {
        if (services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == module.Id) is not { } index)
        {
            return new Comparison(null, null, [], null, NoVectors);
        }

        IReadOnlyList<ObjectCrop> crops = index.CropsOf(objectId);
        if (crops.Count == 0)
        {
            return new Comparison(null, null, [], null, NoVectors);
        }

        Library.ModelLibrary library = services.GetRequiredService<Library.ModelLibrary>();
        IReadOnlyList<(string Model, string ModelVersion)> inUse = ControlApp.TextModelsInUse(
            library, services.GetRequiredService<ModuleRegistry>(), services.GetRequiredService<SettingsStore>());
        foreach ((string model, string version) in inUse)
        {
            float[][] own = [.. crops.Where(crop => crop.Model == model && crop.ModelVersion == version).Select(crop => crop.Vector)];
            if (own.Length > 0)
            {
                return library.Catalogue.ImageScoreBands(model, version) is { } bands
                    ? new Comparison(model, version, own, bands, null)
                    : new Comparison(null, null, [], null, NotMeasured);
            }
        }

        return new Comparison(null, null, [], null, OtherModel);
    }

    /// <summary>The other models' hours in the scope: they were not compared, and are named as a sentence names them.</summary>
    private static IEnumerable<SmartSearchNotSearchedModel> OtherModelSpans(
        IServiceProvider services, ModuleManifest module, Comparison comparison, HashSet<string> scope, DateTimeOffset from, DateTimeOffset to)
    {
        if (services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == module.Id) is not { } index)
        {
            return [];
        }

        return index.Pairs()
            .Where(pair => pair != (comparison.Model, comparison.ModelVersion))
            .SelectMany(pair => Spans(services, module.Id, pair.Model, pair.ModelVersion, scope, from, to, SentenceRead.NotIndexed));
    }

    /// <summary>The model, version and crops an object is compared by, with the model's bands; or why it cannot be.</summary>
    private sealed record Comparison(string? Model, string? ModelVersion, float[][] Crops, ImageScoreBands? Bands, string? NotComparable);

    /// <summary>An object searched by: what the answer says of it, and what it is compared by.</summary>
    private sealed record SimilarSource(SmartSearchSimilarModel Model, Comparison Comparison);

    private sealed partial class Search
    {
        /// <summary>
        /// The objects most like the example, each by its best pair of crops (<see cref="VectorSearch.QueryByExample"/>), held to the floor
        /// read from the best in the scope (<see cref="ExampleFloor"/>): surer words first, and by score within a word.
        /// </summary>
        public List<SmartSearchItemModel> Similar(SimilarSource source, int limit)
        {
            Comparison comparison = source.Comparison;
            if (scope.Count == 0 || comparison is not { Model: { } model, ModelVersion: { } version, Bands: { } bands, Crops: [{ } first, ..] }
                || services.GetRequiredService<IReadOnlyList<VectorSearch>>().FirstOrDefault(search => search.Module == module.Id) is not { } index)
            {
                return [];
            }

            var query = new VectorQuery(first, model, version, scope, from, to, limit)
            {
                Owners = admitted is null ? null : (_, id) => admitted.ContainsKey(id),
            };
            if (index.QueryByExample(query, comparison.Crops, source.Model.ObjectId) is not { } answer)
            {
                return [];
            }

            var items = new List<SmartSearchItemModel>();
            foreach (WordedOwner one in RelativeFloor.Merge([ExampleFloor.Keep(answer, bands)], bands.Words))
            {
                var reason = new SmartSearchReasonModel(SimilarReason, source.Model.ObjectId, Math.Round(one.Owner.Score, 4), one.Word);
                if (Item(one.Owner, reason) is { } item)
                {
                    items.Add(item);
                }

                if (items.Count == limit)
                {
                    break;
                }
            }

            return items;
        }
    }
}
