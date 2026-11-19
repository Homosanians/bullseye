using System.Security.Cryptography;
using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Detection.Decoders;
using Microsoft.Extensions.Logging;

namespace Bullseye.Ai.Inference;

/// <summary>An entry the registry accepted, with the directory its file is in.</summary>
public sealed record RegisteredModel(ModelEntry Entry, string Directory, bool IsUserEntry);

/// <summary>An entry the registry refused, with the reason, for the Intelligence page. <see cref="Entry"/> is null when it could not be read.</summary>
public sealed record RefusedModel(string Name, string Reason, ModelEntry? Entry);

/// <summary>
/// The model registry (D2): the built-in entries (<c>/app/models/models.json</c>), then the ones the control host sent from the
/// library (the cache's <c>models.json</c>, optional), where a sent entry of the same name replaces the built-in one. An entry is
/// refused, with its reason, when its family has no registered <see cref="IDetectorFamily"/>, when its file is missing or
/// lies outside its directory, or when the file's SHA-256 differs from the entry's. A replaced built-in is not a fallback:
/// a refused user entry leaves its name refused, so a user's file is never silently swapped for another. Licences and
/// training data are recorded and refuse nothing. Nothing is downloaded. An entry whose <c>task</c> is not <c>detect</c> (a module's
/// model) is not a detector: it is passed over here, neither usable nor refused.
/// <para>
/// The second directory is the AI host's own cache of the models the control host sent it (1d Task 18b): the control host holds the
/// library and sends each model over its link, so this host reads no folder of the control host's and downloads nothing.
/// </para>
/// </summary>
public sealed class ModelRegistry
{
    /// <summary>The name of the registry file in each models directory.</summary>
    public const string FileName = "models.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Dictionary<string, RegisteredModel> _byName;

    private ModelRegistry(IReadOnlyList<RegisteredModel> models, IReadOnlyList<RefusedModel> refused, string? defaultName, IReadOnlySet<string> userNames)
    {
        UserNames = userNames;
        Models = models;
        Refused = refused;
        Default = defaultName;
        _byName = models.ToDictionary(model => model.Entry.Name, StringComparer.Ordinal);
    }

    /// <summary>The usable entries, built-in first, in file order.</summary>
    public IReadOnlyList<RegisteredModel> Models { get; }

    /// <summary>The refused entries with their reasons.</summary>
    public IReadOnlyList<RefusedModel> Refused { get; }

    /// <summary>The built-in file's <c>default</c>: the entry <c>detection.model</c> names when the user names none.</summary>
    public string? Default { get; }

    /// <summary>The names the user directory (the models the control host sent) gave, usable or refused.</summary>
    public IReadOnlySet<string> UserNames { get; }

    /// <summary>Every entry that could be read, usable or refused.</summary>
    public IReadOnlyList<ModelEntry> Known => [.. Models.Select(model => model.Entry), .. Refused.Where(r => r.Entry is not null).Select(r => r.Entry!)];

    /// <summary>Reads the built-in directory's registry, then the user directory's if it has one.</summary>
    /// <param name="builtInDirectory">The image's models directory, <c>/app/models</c>.</param>
    /// <param name="userDirectory">The AI host's cache of the models the control host sent (<c>&lt;data&gt;/ai/models</c>); null for none.</param>
    /// <param name="families">The registered families: an entry of another family is refused, and so is one of a family that uses a model file but names none.</param>
    /// <param name="logger">Each refusal is logged once, at load.</param>
    /// <exception cref="InvalidDataException">The built-in registry cannot be read: the image is broken.</exception>
    public static ModelRegistry Load(string builtInDirectory, string? userDirectory, IEnumerable<IDetectorFamily> families, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(builtInDirectory);
        ArgumentNullException.ThrowIfNull(families);
        Dictionary<string, bool> usesFile = new(StringComparer.Ordinal);
        foreach (IDetectorFamily family in families)
        {
            foreach (string name in family.Families)
            {
                usesFile[name] = family.UsesModelFile;
            }
        }

        ArgumentNullException.ThrowIfNull(logger);
        var entries = new List<(string Name, RegisteredModel? Model, RefusedModel? Refusal)>();
        var userRefused = new HashSet<RefusedModel>(ReferenceEqualityComparer.Instance);
        string? defaultName;
        try
        {
            defaultName = ReadInto(builtInDirectory, isUser: false, usesFile, entries);
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"The built-in model registry {Path.Combine(builtInDirectory, FileName)} cannot be read: {error.Message}", error);
        }

        if (userDirectory is not null && File.Exists(Path.Combine(userDirectory, FileName)))
        {
            var user = new List<(string Name, RegisteredModel? Model, RefusedModel? Refusal)>();
            try
            {
                _ = ReadInto(userDirectory, isUser: true, usesFile, user);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                user.Add((string.Empty, null, new RefusedModel(FileName, $"The user registry cannot be read: {error.Message}", null)));
            }

            foreach ((string Name, RegisteredModel? Model, RefusedModel? Refusal) item in user)
            {
                if (item.Refusal is not null)
                {
                    userRefused.Add(item.Refusal);
                }

                int replaced = entries.FindIndex(existing => existing.Name.Length > 0 && existing.Name == item.Name);
                if (replaced >= 0)
                {
                    entries[replaced] = item;
                }
                else
                {
                    entries.Add(item);
                }
            }
        }

        var userNames = new HashSet<string>(StringComparer.Ordinal);
        var models = new List<RegisteredModel>();
        var refused = new List<RefusedModel>();
        foreach ((_, RegisteredModel? model, RefusedModel? refusal) in entries)
        {
            if (model is not null)
            {
                models.Add(model);
                if (model.IsUserEntry)
                {
                    userNames.Add(model.Entry.Name);
                }
            }
            else if (userRefused.Contains(refusal!))
            {
                userNames.Add(refusal!.Name);
                refused.Add(refusal);
                InferenceLog.ModelRefused(logger, refusal.Name, refusal.Reason);
            }
            else
            {
                refused.Add(refusal!);
                InferenceLog.ModelRefused(logger, refusal!.Name, refusal.Reason);
            }
        }

        return new ModelRegistry(models, refused, defaultName, userNames);
    }

    /// <summary>The usable entry of that name.</summary>
    public bool TryGet(string name, out RegisteredModel model) => _byName.TryGetValue(name, out model!);

    /// <summary>The refusal of that name, if the entry was refused.</summary>
    public RefusedModel? RefusalOf(string name) => Refused.FirstOrDefault(r => r.Name == name);

    private static string? ReadInto(string directory, bool isUser, Dictionary<string, bool> usesFile, List<(string Name, RegisteredModel? Model, RefusedModel? Refusal)> into)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, FileName)), new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });
        JsonElement root = document.RootElement;
        string? defaultName = root.TryGetProperty("default", out JsonElement named) && named.ValueKind == JsonValueKind.String ? named.GetString() : null;
        if (!root.TryGetProperty("models", out JsonElement models) || models.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("It has no \"models\" array.");
        }

        int position = 0;
        foreach (JsonElement element in models.EnumerateArray())
        {
            position++;
            string name = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String
                ? n.GetString()!
                : $"#{position}";

            // A module's model is not a detector: its own family reads it, never this registry.
            if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("task", out JsonElement task)
                && task.ValueKind == JsonValueKind.String && task.GetString() != ModelEntry.DetectTask)
            {
                continue;
            }

            ModelEntry entry;
            try
            {
                entry = Normalise(element.Deserialize<ModelEntry>(Json) ?? throw new JsonException("The entry is null."));
            }
            catch (JsonException error)
            {
                into.Add((name, null, new RefusedModel(name, $"The entry cannot be read: {error.Message}", null)));
                continue;
            }

            string? problem = Check(entry, directory, usesFile);
            into.Add(problem is null
                ? (entry.Name, new RegisteredModel(entry, directory, isUser), null)
                : (entry.Name, null, new RefusedModel(entry.Name, problem, entry)));
        }

        return defaultName;
    }

    /// <summary>
    /// Fills what an entry may leave out, and refuses one without what it must have. Required: name, version, family,
    /// the input size, resize, channel order, scale and classes. Optional: the file and its hash (a file-less family), mean,
    /// std, the output names, the size input, the runtimes, and the licence, its URL and the training data, which are
    /// recorded as "not recorded" when missing: a licence is recorded and never a reason to refuse.
    /// </summary>
    /// <exception cref="JsonException">A required field is missing.</exception>
    private static ModelEntry Normalise(ModelEntry entry)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            missing.Add("name");
        }

        if (string.IsNullOrWhiteSpace(entry.Version))
        {
            missing.Add("version");
        }

        if (string.IsNullOrWhiteSpace(entry.Family))
        {
            missing.Add("family");
        }

        if (entry.InputWidth <= 0 || entry.InputHeight <= 0)
        {
            missing.Add("inputWidth and inputHeight");
        }

        if (string.IsNullOrWhiteSpace(entry.Resize))
        {
            missing.Add("resize");
        }

        if (string.IsNullOrWhiteSpace(entry.ChannelOrder))
        {
            missing.Add("channelOrder");
        }

        if (entry.Scale <= 0f || float.IsNaN(entry.Scale))
        {
            missing.Add("scale");
        }

        if (entry.Classes is null || entry.Classes.Any(c => c is null))
        {
            missing.Add("classes");
        }

        if (missing.Count > 0)
        {
            throw new JsonException($"It has no {string.Join(", ", missing)}.");
        }

        const string NotRecorded = "not recorded";
        return entry with
        {
            OutputNames = entry.OutputNames ?? [],
            Runtimes = entry.Runtimes ?? [],
            Licence = string.IsNullOrWhiteSpace(entry.Licence) ? NotRecorded : entry.Licence,
            TrainingData = string.IsNullOrWhiteSpace(entry.TrainingData) ? NotRecorded : entry.TrainingData,
        };
    }

    /// <summary>
    /// Why an entry's stride (a dynamic input sized per frame) cannot be used, or null. Only the yolo-e2e family takes one: its
    /// output, [1, 300, 6] of boxes in input pixels, is the same at every input size, and its decoder reads no input size from the
    /// entry. The frame is letterboxed, and the maximum input is a whole number of strides each way.
    /// </summary>
    internal static string? StrideRefusal(ModelEntry entry)
    {
        if (entry.Stride == 0)
        {
            return null;
        }

        if (entry.Stride < 0)
        {
            return $"The stride {entry.Stride} is negative.";
        }

        if (entry.Family != YoloE2eDecoder.FamilyName)
        {
            return $"A stride (a dynamic input) is supported for the {YoloE2eDecoder.FamilyName} family only, not {entry.Family}.";
        }

        if (entry.Resize != ModelEntry.LetterboxResize)
        {
            return $"A stride needs the resize mode '{ModelEntry.LetterboxResize}'.";
        }

        return entry.InputWidth % entry.Stride != 0 || entry.InputHeight % entry.Stride != 0
            ? $"The input size {entry.InputWidth} x {entry.InputHeight} is not a whole number of strides of {entry.Stride}."
            : null;
    }

    /// <summary>Why the entry cannot be used, or null. Licence and training data are never a reason.</summary>
    private static string? Check(ModelEntry entry, string directory, Dictionary<string, bool> usesFile)
    {
        if (!usesFile.TryGetValue(entry.Family, out bool needsFile))
        {
            return $"No detector family '{entry.Family}' is registered in this build.";
        }

        if (needsFile && entry.File is null)
        {
            return $"The {entry.Family} family runs a model file, and the entry names none.";
        }

        if (entry.InputWidth <= 0 || entry.InputHeight <= 0)
        {
            return "The input size must be positive.";
        }

        if (entry.Resize is not (ModelEntry.LetterboxResize or ModelEntry.StretchResize))
        {
            return $"The resize mode '{entry.Resize}' is neither '{ModelEntry.LetterboxResize}' nor '{ModelEntry.StretchResize}'.";
        }

        if (entry.ChannelOrder is not (ModelEntry.Rgb or ModelEntry.Bgr))
        {
            return $"The channel order '{entry.ChannelOrder}' is neither '{ModelEntry.Rgb}' nor '{ModelEntry.Bgr}'.";
        }

        if (entry.Mean is { Length: not 3 } || entry.Std is { Length: not 3 } || entry.Std?.Any(s => s == 0f) == true)
        {
            return "The mean and std must have three values each, and no std may be 0.";
        }

        if (entry.Classes.GroupBy(c => c.Index).Any(group => group.Count() > 1))
        {
            return "A class index is mapped twice.";
        }

        if (StrideRefusal(entry) is { } stride)
        {
            return stride;
        }

        if (entry.File is null)
        {
            return null;
        }

        if (entry.Sha256 is not { Length: 64 })
        {
            return "The entry names a file but no SHA-256.";
        }

        string root = Path.GetFullPath(directory);
        string path = Path.GetFullPath(Path.Combine(root, entry.File));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return "The file lies outside its models directory.";
        }

        if (!File.Exists(path))
        {
            return $"The file {entry.File} is not in the models directory.";
        }

        string actual;
        using (FileStream stream = File.OpenRead(path))
        {
            actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        return string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The file {entry.File} has the SHA-256 {actual}, not the entry's {entry.Sha256}.";
    }
}
