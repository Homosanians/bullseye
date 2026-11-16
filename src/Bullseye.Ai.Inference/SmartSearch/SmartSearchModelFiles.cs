using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.SmartSearch;
using Bullseye.Ai.Inference.Plates;

namespace Bullseye.Ai.Inference.SmartSearch;

/// <summary>
/// Finds the smart search module's towers in the AI host's cache of the models the control host sent it, as the plates' are found
/// (<see cref="PlateModelFiles"/>): read at every load, never at start; the entry sent last of its task wins; its file must be in the
/// folder with the entry's SHA-256. An image tower and a text tower are one model only when they name the same <c>embedModel</c> and
/// version (<see cref="Paired"/>), so a sentence is only ever compared with pictures of its own model. Nothing is downloaded.
/// </summary>
public static class SmartSearchModelFiles
{
    /// <summary>The family of an image tower: a picture in (<c>pixels</c>, NCHW RGB), a vector out (<c>vector</c>).</summary>
    public const string ImageFamily = "embed-image";

    /// <summary>The family of a text tower: <c>input_ids</c> and <c>attention_mask</c> in, a vector out, its tokenizer in its metadata.</summary>
    public const string TextFamily = "embed-text";

    /// <summary>The embedding models whose text towers a catalogue lists (the image's own, at start: names only, no file is opened).</summary>
    public static IReadOnlyList<string> TextModels(string catalogueDirectory) =>
        [.. PlateModelFiles.Entries(catalogueDirectory)
            .Where(entry => entry.Task == SmartSearchModule.TextTask && entry.Family == TextFamily && entry.EmbedModel is { Length: > 0 })
            .Select(entry => entry.EmbedModel!)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>The same text towers with their versions, in the catalogue's order: the name and version a model's vectors carry.</summary>
    public static IReadOnlyList<(string Model, string Version)> TextModelVersions(string catalogueDirectory) =>
        [.. PlateModelFiles.Entries(catalogueDirectory)
            .Where(entry => entry.Task == SmartSearchModule.TextTask && entry.Family == TextFamily && entry.EmbedModel is { Length: > 0 })
            .Select(entry => (entry.EmbedModel!, entry.Version))
            .Distinct()];

    /// <summary>The image tower sent last, and its file. Throws <see cref="DetectorLoadException"/> when there is none or its file is not the entry's.</summary>
    public static (ModelEntry Entry, string Path) Image(string directory)
    {
        IReadOnlyList<ModelEntry> entries = PlateModelFiles.Entries(directory);
        (ModelEntry entry, string path) = PlateModelFiles.Pick(entries, directory, SmartSearchModule.ImageTask, ImageFamily);
        if (entry.EmbedModel is not { Length: > 0 })
        {
            throw new DetectorLoadException($"The image model {entry.Name} names no embedModel.");
        }

        return (entry, path);
    }

    /// <summary>
    /// The text tower of <paramref name="model"/> sent last, and its file, checked against the image tower of the same model.
    /// Throws <see cref="DetectorLoadException"/> when there is none, its file is not the entry's, or no image tower of its model and version was sent.
    /// </summary>
    public static (ModelEntry Entry, string Path) Text(string directory, string model)
    {
        IReadOnlyList<ModelEntry> entries = [.. PlateModelFiles.Entries(directory).Where(entry => entry.EmbedModel == model)];
        (ModelEntry text, string path) = PlateModelFiles.Pick(entries, directory, SmartSearchModule.TextTask, TextFamily);
        ModelEntry image = entries.LastOrDefault(entry => entry.Task == SmartSearchModule.ImageTask && entry.Family == ImageFamily)
            ?? throw new DetectorLoadException($"No image model of {model} has been sent to this AI host: its sentences would match no picture.");
        Paired(image, text);
        return (text, path);
    }

    /// <summary>
    /// Refuses an image and a text tower that are not one model: a different <c>embedModel</c>, or the same one at different versions.
    /// Their vectors would carry the same name and still not be comparable.
    /// </summary>
    /// <exception cref="DetectorLoadException">They are not one model.</exception>
    public static void Paired(ModelEntry image, ModelEntry text)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(text);
        if (image.EmbedModel is not { Length: > 0 } model || text.EmbedModel != model)
        {
            throw new DetectorLoadException($"The image model {image.Name} and the text model {text.Name} are not towers of one model.");
        }

        if (!string.Equals(image.Version, text.Version, StringComparison.Ordinal))
        {
            throw new DetectorLoadException(
                $"The towers of {model} differ in version (image {image.Version}, text {text.Version}): install both of one version from the model library.");
        }
    }
}
