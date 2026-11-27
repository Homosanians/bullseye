using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference.Plates;

namespace Bullseye.Ai.Inference.Faces;

/// <summary>
/// Loads the faces module's models from the AI host's cache of the models the control host sent it, as the plates' are found
/// (<see cref="PlateModelFiles"/>): read at every load, never at start; for each task (<c>face_detect</c>, <c>face_embed</c>) the entry of
/// its family sent last is taken, and its file must lie in the folder with the entry's SHA-256. The library sends only the embedder in use
/// (MobileFaceNet unless the admin installs ResNet-50 alone), so one is found. Nothing is downloaded. Licences refuse nothing.
/// </summary>
public static class FaceModelFiles
{
    /// <summary>Loads both models. Throws <see cref="DetectorLoadException"/> with the reason when one is missing, altered or does not load.</summary>
    public static FaceStages Load(string directory, DetectorOptions options, CancellationToken cancellation, Microsoft.Extensions.Logging.ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<ModelEntry> entries = PlateModelFiles.Entries(directory);
        (ModelEntry detectorEntry, string detectorPath) = PlateModelFiles.Pick(entries, directory, FaceModule.DetectTask, FaceDetectorFamily.Name);
        (ModelEntry embedderEntry, string embedderPath) = PlateModelFiles.Pick(entries, directory, FaceModule.EmbedTask, FaceEmbedderFamily.Name);
        IFaceDetector detector = FaceDetectorFamily.Create(detectorEntry, detectorPath, options, cancellation);
        NoteFixedSize(detector, logger);
        try
        {
            return new FaceStages(detector, FaceEmbedderFamily.Create(embedderEntry, embedderPath, options, cancellation))
            {
                // 1h Task 6: the body re-ID model only when a middle-tier frame first needs it; none sent, no body check.
                Body = bodyCancellation => entries.Any(entry => entry.Task == BodyReid.Task && entry.Family == ReidFamily.Name)
                    ? LoadBody(entries, directory, options, bodyCancellation)
                    : null,
            };
        }
        catch
        {
            detector.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Says once, at the detector's load, when an uploaded photo's faces cannot be counted again on a larger canvas
    /// (<see cref="FaceModule.PhotoCountInput"/>): a detector exported at one size takes that size only, so a small background face may
    /// go uncounted.
    /// </summary>
    public static void NoteFixedSize(IFaceDetector detector, Microsoft.Extensions.Logging.ILogger? logger)
    {
        ArgumentNullException.ThrowIfNull(detector);
        if (!detector.TakesAnySize && logger is not null)
        {
            InferenceLog.PhotoRecountOff(logger, detector.Model, FaceModule.PhotoCountInput);
        }
    }

    private static IBodyEmbedder LoadBody(IReadOnlyList<ModelEntry> entries, string directory, DetectorOptions options, CancellationToken cancellation)
    {
        (ModelEntry entry, string path) = PlateModelFiles.Pick(entries, directory, BodyReid.Task, ReidFamily.Name);
        return ReidFamily.Create(entry, path, options, cancellation);
    }
}
