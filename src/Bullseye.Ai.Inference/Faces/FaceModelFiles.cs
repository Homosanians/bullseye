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
    public static FaceStages Load(string directory, DetectorOptions options, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<ModelEntry> entries = PlateModelFiles.Entries(directory);
        (ModelEntry detectorEntry, string detectorPath) = PlateModelFiles.Pick(entries, directory, FaceModule.DetectTask, FaceDetectorFamily.Name);
        (ModelEntry embedderEntry, string embedderPath) = PlateModelFiles.Pick(entries, directory, FaceModule.EmbedTask, FaceEmbedderFamily.Name);
        IFaceDetector detector = FaceDetectorFamily.Create(detectorEntry, detectorPath, options, cancellation);
        try
        {
            return new FaceStages(detector, FaceEmbedderFamily.Create(embedderEntry, embedderPath, options, cancellation));
        }
        catch
        {
            detector.Dispose();
            throw;
        }
    }
}
