using Bullseye.Control.Host.Store;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// The faces' crop files (1h D7), kept by the one owner of <c>&lt;data&gt;/crops/</c> (<see cref="EnrichmentCropStore"/>, VMS-1) in two
/// folders:
/// <list type="bullet">
/// <item>A sighting's crop under the module's own folder: it follows its object and unknown-face retention, and the folder is held under
/// the manifest's <c>cropCapMiB</c> (1 GiB), oldest first.</item>
/// <item>A gallery sample's crop under <see cref="GalleryFolder"/>, which no cap reaches: its own copy of the sighting's file, never the
/// sighting's <c>crop_ref</c> (PR 183's review), kept until the sample is removed or its person deleted.</item>
/// </list>
/// The crop sweep takes only files no <c>enrichments</c> or <c>faces_samples</c> row names, so neither folder loses a named file to it.
/// </summary>
public sealed class FaceCropStore(EnrichmentCropStore crops, string module)
{
    /// <summary>What <see cref="GalleryFolder"/> adds to the module's id.</summary>
    public const string GallerySuffix = "_gallery";

    /// <summary>The folder of the gallery samples' crops: not a module id, so no module's cap takes them.</summary>
    public string GalleryFolder { get; } = module + GallerySuffix;

    /// <summary>Writes a sighting's face crop under the module's folder, by camera and day; returns its ref.</summary>
    public string WriteSighting(string camera, DateTimeOffset day, string name, ReadOnlySpan<byte> jpeg) => crops.Write(module, camera, day, name, jpeg);

    /// <summary>
    /// Copies a sighting's crop into the gallery folder, by person and day, as a file of its own; returns the copy's ref, or null when the
    /// sighting's file is gone (its object purged, or unknown-face retention took it).
    /// </summary>
    public string? CopyToGallery(string sightingRef, string identityId, string name, DateTimeOffset day)
    {
        ArgumentNullException.ThrowIfNull(sightingRef);
        if (crops.PathOf(sightingRef) is not { } path)
        {
            return null;
        }

        byte[] jpeg;
        try
        {
            jpeg = File.ReadAllBytes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        return crops.Write(GalleryFolder, identityId, day, name, jpeg);
    }

    /// <summary>
    /// Writes an uploaded photo's face crop into the gallery folder, by person and day (1h Q6); returns its ref. The bytes are the crop the
    /// AI host cut, its metadata stripped (<see cref="FacePhotos.StripMetadata"/>); the photo itself is never written.
    /// </summary>
    public string WriteGallery(string identityId, string name, DateTimeOffset day, ReadOnlySpan<byte> jpeg) => crops.Write(GalleryFolder, identityId, day, name, jpeg);

    /// <summary>Deletes crop files by ref (a job's crops whose rows were not stored).</summary>
    public void Delete(IReadOnlyList<string> references) => crops.Delete(references);
}
