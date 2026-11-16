using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Plates;

namespace Bullseye.Ai.Inference.Plates;

/// <summary>
/// Loads the plate module's models from the AI host's cache of the models the control host sent it (<c>&lt;data&gt;/ai/models</c>,
/// whose <c>models.json</c> the control host's library fills through <c>PutModel</c>). Read at every load, never at start: the models may
/// come later. For each task (<c>plate_detect</c>, <c>plate_ocr</c>) the entry of its family sent last is taken; its file must lie in the
/// folder and have the entry's SHA-256. Every CTC reader of another script sent (<see cref="PlateCtcFamily"/>) comes too, checked the same
/// way and opened at its first plate. Nothing is downloaded. Licences are recorded in the catalogue and refuse nothing.
/// </summary>
public static class PlateModelFiles
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Loads both models. Throws <see cref="DetectorLoadException"/> with the reason when one is missing, altered or does not load.</summary>
    public static PlateStages Load(string directory, DetectorOptions options, CancellationToken cancellation, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<ModelEntry> entries = Entries(directory);
        (ModelEntry finderEntry, string finderPath) = Pick(entries, directory, PlateModule.DetectTask, PlateDetectorFamily.Name);
        (ModelEntry readerEntry, string readerPath) = Pick(entries, directory, PlateModule.ReadTask, PlateOcrFamily.Name);
        Calibrated(readerEntry);
        IReadOnlyList<IPlateSequenceReader> sequences = SequenceReaders(entries, directory, options, logger);
        IPlateFinder finder = PlateDetectorFamily.Create(finderEntry, finderPath, options, cancellation);
        try
        {
            return new PlateStages(finder, PlateOcrFamily.Create(readerEntry, readerPath, options, cancellation)) { SequenceReaders = sequences };
        }
        catch
        {
            finder.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The CTC readers of other scripts the control host sent (<see cref="PlateCtcFamily"/>), the last sent of each name, in the order
    /// sent; none when it sent none, and their formats are then passed over as before. Each file is checked by its hash now and opened at
    /// its first plate. They are optional: one whose file is missing or altered, or whose entry lacks what it needs, is left out with a
    /// warning, and the finder and the fixed-slot reader load as before.
    /// </summary>
    internal static IReadOnlyList<IPlateSequenceReader> SequenceReaders(IReadOnlyList<ModelEntry> entries, string directory, DetectorOptions options, ILogger? logger = null)
    {
        ModelEntry[] sent = [.. entries
            .Select((entry, order) => (Entry: entry, Order: order))
            .Where(each => each.Entry.Task == PlateModule.ReadTask && each.Entry.Family == PlateCtcFamily.Name)
            .GroupBy(each => each.Entry.Name, StringComparer.Ordinal)
            .Select(group => group.Last())
            .OrderBy(each => each.Order)
            .Select(each => each.Entry)];
        var readers = new List<IPlateSequenceReader>();
        foreach (ModelEntry entry in sent)
        {
            try
            {
                readers.Add(PlateCtcFamily.Lazy(entry, Checked(entry, directory, PlateModule.ReadTask), options, logger));
            }
            catch (DetectorLoadException error)
            {
                if (logger is not null)
                {
                    InferenceLog.OptionalModelLeftOut(logger, entry.Name, error.Message);
                }
            }
        }

        return readers;
    }

    /// <summary>
    /// Refuses a reader the plate decoder is not calibrated for (<see cref="PlateDecoder.Gate"/> was set on cct-xs-v2: 10 slots, its
    /// <c>plate</c> output). A box upgraded from cct-xs-v1 keeps that file in its cache: read with the new decoder, nearly every read
    /// would be of unknown format, so the module fails "model" with the way out instead.
    /// </summary>
    internal static void Calibrated(ModelEntry reader)
    {
        if (reader.Slots != PlateOcrFamily.CalibratedSlots || reader.OutputNames is not [PlateOcrFamily.CalibratedOutput])
        {
            throw new DetectorLoadException(
                $"The plate reader {reader.Name} is not one the plate formats are calibrated for: install {PlateOcrFamily.CalibratedModel} from the model library.");
        }
    }

    /// <summary>The entry the task takes and its file's path. Throws <see cref="DetectorLoadException"/> when there is none or its file is not the entry's.</summary>
    internal static (ModelEntry Entry, string Path) Pick(IReadOnlyList<ModelEntry> entries, string directory, string task, string family)
    {
        ModelEntry entry = entries.LastOrDefault(each => each.Task == task && each.Family == family)
            ?? throw new DetectorLoadException($"No {task} model of the {family} family has been sent to this AI host: install it in the model library.");
        return (entry, Checked(entry, directory, task));
    }

    /// <summary>The entry's file's path. Throws <see cref="DetectorLoadException"/> when it names none, or its file is not the entry's.</summary>
    private static string Checked(ModelEntry entry, string directory, string task)
    {
        if (entry.File is null || entry.Sha256 is not { Length: 64 } sha256)
        {
            throw new DetectorLoadException($"The {task} model {entry.Name} names no file with its SHA-256.");
        }

        string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string path = Path.GetFullPath(Path.Combine(root, entry.File));
        if (!path.StartsWith(root, StringComparison.Ordinal) || !File.Exists(path))
        {
            throw new DetectorLoadException($"The {task} model {entry.Name}'s file is not in the AI host's model cache.");
        }

        string actual;
        using (FileStream stream = File.OpenRead(path))
        {
            actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        return string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new DetectorLoadException($"The {task} model {entry.Name}'s file has the SHA-256 {actual}, not the entry's {sha256}.");
    }

    /// <summary>The cache's entries that can be read; none when it has no list.</summary>
    internal static IReadOnlyList<ModelEntry> Entries(string directory)
    {
        string list = Path.Combine(directory, ModelRegistry.FileName);
        if (!File.Exists(list))
        {
            return [];
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(list), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException error)
        {
            throw new DetectorLoadException(
                $"The AI host's list of sent models ({ModelRegistry.FileName}) cannot be read, so its plate models cannot be found: {error.Message} Send the models again from the model library.",
                error);
        }

        using JsonDocument owned = document;
        if (!owned.RootElement.TryGetProperty("models", out JsonElement models) || models.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var entries = new List<ModelEntry>();
        foreach (JsonElement element in models.EnumerateArray())
        {
            try
            {
                if (element.Deserialize<ModelEntry>(Json) is { Name: not null, Family: not null } entry)
                {
                    entries.Add(entry);
                }
            }
            catch (JsonException)
            {
                // An entry that cannot be read is no plate model; the detector's registry reports it.
            }
        }

        return entries;
    }
}
