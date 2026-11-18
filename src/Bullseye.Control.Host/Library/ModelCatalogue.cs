using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Contracts.Ai;

namespace Bullseye.Control.Host.Library;

/// <summary>
/// One model of the catalogue: what the library shows and checks. <paramref name="Entry"/> is the whole entry as the
/// catalogue has it, which the AI host's registry reads when the model is sent to it; the library reads only these fields.
/// </summary>
/// <param name="Task">What the model does: <c>detect</c>, or a module's task as its manifest's <c>models</c> names it.</param>
/// <param name="File">The file's plain name; null for an entry without a file.</param>
/// <param name="Source">The public address the file is downloaded from; null when it comes only as an upload.</param>
/// <param name="BuiltIn">The image ships its file: it is never downloaded, sent or removed.</param>
public sealed record CatalogueModel(
    string Name, string Version, string Task, string Family, string? File, string? Sha256, long Size, Uri? Source,
    string Licence, string? LicenceUrl, string TrainingData, bool BuiltIn, JsonObject Entry)
{
    /// <summary>
    /// The entry's <c>optional</c>: a model that adds to its task but cannot do it alone (a plate reader of another script beside the
    /// fixed-slot one), so its presence never makes the task's module ready.
    /// </summary>
    public bool Optional => Entry["optional"] is JsonValue value && value.TryGetValue(out bool optional) && optional;
}

/// <summary>
/// The catalogue of the model library (1d Task 18b): <c>src/Bullseye.Ai.Inference/models.json</c>, the same file the AI host's
/// registry reads, embedded in this assembly. The control host owns the library, so it reads the catalogue itself, never through the AI
/// host, which may be on another machine. An entry whose name, file, hash, size or address cannot be used safely is left
/// out: a name is never a path, a file is a plain name, and an address is https.
/// </summary>
public sealed class ModelCatalogue
{
    /// <summary>The embedded resource's name.</summary>
    public const string ResourceName = "model-catalogue.json";

    /// <summary>The task of the detector, and of an entry that names none.</summary>
    public const string DetectTask = "detect";

    private const string NotRecorded = "not recorded";

    private readonly Dictionary<string, CatalogueModel> _byName;

    /// <param name="json">The catalogue's text: <c>{ "default": ..., "models": [ ... ] }</c>, comments allowed.</param>
    /// <exception cref="JsonException">The text is not a catalogue.</exception>
    public ModelCatalogue(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonNode? root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (root?["models"] is not JsonArray list)
        {
            throw new JsonException("The catalogue has no \"models\" array.");
        }

        Default = root["default"] is JsonValue named && named.TryGetValue(out string? name) ? name : null;
        var models = new List<CatalogueModel>();
        foreach (JsonObject entry in list.OfType<JsonObject>())
        {
            if (Read(entry) is { } model && !models.Exists(other => other.Name == model.Name))
            {
                models.Add(model);
            }
        }

        Models = models;
        _byName = models.ToDictionary(model => model.Name, StringComparer.Ordinal);
    }

    /// <summary>The catalogue's default: the model <c>detection.model</c> names when no one has chosen.</summary>
    public string? Default { get; }

    /// <summary>The catalogue's models, in its order.</summary>
    public IReadOnlyList<CatalogueModel> Models { get; }

    /// <summary>The catalogue this build carries.</summary>
    public static ModelCatalogue Builtin()
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The resource {ResourceName} is missing from the build.");
        using var reader = new StreamReader(stream);
        return new ModelCatalogue(reader.ReadToEnd());
    }

    public CatalogueModel? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>
    /// The score bands of the vectors one embedding model makes (1g D13): those of the entry whose <c>embedModel</c> and <c>version</c> are
    /// the vectors' own and which carries <c>scoreBands</c>. Null when no entry has them: such a score earns no word.
    /// </summary>
    public Domain.SmartSearch.ScoreBands? ScoreBands(string embedModel, string version)
    {
        ArgumentNullException.ThrowIfNull(embedModel);
        ArgumentNullException.ThrowIfNull(version);
        return Models
            .Where(model => model.Version == version && Text(model.Entry, "embedModel") == embedModel)
            .Select(model => Domain.SmartSearch.ScoreBands.Parse(model.Entry["scoreBands"]))
            .FirstOrDefault(bands => bands is not null);
    }

    /// <summary>
    /// The scores for comparing pictures of one embedding model with each other ("Find similar"): those of the entry whose <c>embedModel</c> and
    /// <c>version</c> are the vectors' own and which carries <c>imageScoreBands</c>. Null when no entry has them.
    /// </summary>
    public Domain.SmartSearch.ImageScoreBands? ImageScoreBands(string embedModel, string version)
    {
        ArgumentNullException.ThrowIfNull(embedModel);
        ArgumentNullException.ThrowIfNull(version);
        return Models
            .Where(model => model.Version == version && Text(model.Entry, "embedModel") == embedModel)
            .Select(model => Domain.SmartSearch.ImageScoreBands.Parse(model.Entry["imageScoreBands"]))
            .FirstOrDefault(bands => bands is not null);
    }

    /// <summary>
    /// The embedding models a sentence can be read with (1g D11): each entry of the text task (<see cref="Domain.Modules.ModuleContributions.TextModelTask"/>)
    /// by its <c>embedModel</c> (the name the worker is asked for, and the vectors' own) and its version, in the catalogue's order.
    /// </summary>
    public IReadOnlyList<(string Model, string ModelVersion)> TextModels() => TextModels(_ => true);

    /// <summary>The same, of the catalogue entries <paramref name="taken"/> takes by name: those its module uses now (2026-11-16).</summary>
    public IReadOnlyList<(string Model, string ModelVersion)> TextModels(Func<string, bool> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        return [.. Models.Where(model => model.Task == Domain.Modules.ModuleContributions.TextModelTask && Text(model.Entry, "embedModel") is { Length: > 0 } && taken(model.Name))
            .Select(model => (Text(model.Entry, "embedModel")!, model.Version)).Distinct()];
    }

    /// <summary>
    /// The cosine at or above which a new scene of an image model extends the camera's last one (1g D8, amended): the <c>sceneExtend</c>
    /// of the entry whose <c>embedModel</c> and version are those a vector carries. Null when no entry gives one: such scenes never extend.
    /// </summary>
    public double? SceneExtendOf(string embedModel, string version)
    {
        ArgumentNullException.ThrowIfNull(embedModel);
        ArgumentNullException.ThrowIfNull(version);
        foreach (CatalogueModel model in Models)
        {
            if (model.Version == version && Text(model.Entry, "embedModel") == embedModel
                && model.Entry["sceneExtend"] is JsonValue value && value.TryGetValue(out double least) && least is > 0 and <= 1)
            {
                return least;
            }
        }

        return null;
    }

    /// <summary>Whether a file name is a plain one: never a path, never hidden, never one of the library's own.</summary>
    public static bool IsPlainFileName(string? file) =>
        file is { Length: > 0 and <= 128 }
        && file[0] != '.'
        && !file.Contains("..", StringComparison.Ordinal)
        && file.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_')
        && !string.Equals(file, "models.json", StringComparison.OrdinalIgnoreCase);

    private static CatalogueModel? Read(JsonObject entry)
    {
        string? name = Text(entry, "name");
        string? family = Text(entry, "family");
        if (!ModelLimits.IsName(name) || family is null)
        {
            return null;
        }

        string? file = Text(entry, "file");
        string? sha256 = Text(entry, "sha256")?.ToLowerInvariant();
        long size = entry["size"] is JsonValue s && s.TryGetValue(out long bytes) ? bytes : 0;
        if (file is not null && (!IsPlainFileName(file) || !ModelLimits.IsSha256(sha256) || size is <= 0 or > ModelLimits.MaxFileBytes))
        {
            return null;
        }

        Uri? source = null;
        if (Text(entry, "source") is { } address)
        {
            if (file is null || !Uri.TryCreate(address, UriKind.Absolute, out source) || source.Scheme != Uri.UriSchemeHttps)
            {
                return null;
            }
        }

        return new CatalogueModel(
            name!,
            Text(entry, "version") ?? string.Empty,
            Text(entry, "task") ?? DetectTask,
            family,
            file,
            file is null ? null : sha256,
            file is null ? 0 : size,
            source,
            Text(entry, "licence") ?? NotRecorded,
            Text(entry, "licenceUrl"),
            Text(entry, "trainingData") ?? NotRecorded,
            entry["builtIn"] is JsonValue b && b.TryGetValue(out bool builtIn) && builtIn,
            (JsonObject)entry.DeepClone());
    }

    private static string? Text(JsonObject entry, string key) =>
        entry[key] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}
