using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Faces;
using Bullseye.Ai.Inference.Plates;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1h Task 4: the catalogue's face entries as the AI host reads them from its cache of sent models.</summary>
public sealed class FaceModelFilesTests : IDisposable
{
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "bullseye-face-models-" + Guid.NewGuid().ToString("N"));

    public FaceModelFilesTests()
    {
        Directory.CreateDirectory(_cache);
        File.Copy(SolutionFiles.File("src", "Bullseye.Ai.Inference", "models.json"), Path.Combine(_cache, "models.json"));
    }

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Fact]
    public void The_catalogue_s_face_entries_fit_their_families()
    {
        IReadOnlyList<ModelEntry> entries = PlateModelFiles.Entries(_cache);

        // The detector: a square RGB canvas of a multiple of 32, normalised as insightface's (x - 127.5) / 128.
        ModelEntry detector = Assert.Single(entries, entry => entry.Task == FaceModule.DetectTask);
        Assert.Equal(FaceDetectorFamily.Name, detector.Family);
        Assert.Equal(FaceModule.DetectorInput, detector.InputWidth);
        Assert.Equal(detector.InputWidth, detector.InputHeight);
        Assert.Equal(0, detector.InputWidth % FaceCanvas.Multiple);
        Assert.Equal(ModelEntry.Rgb, detector.ChannelOrder);
        Assert.Equal(-127.5 / 128, Normalised(detector, 0), 6);
        Assert.Equal(127.5 / 128, Normalised(detector, 255), 6);

        // The embedders: the aligned 112 px crop in RGB, normalised as insightface's (x - 127.5) / 127.5; MobileFaceNet first.
        ModelEntry[] embedders = [.. entries.Where(entry => entry.Task == FaceModule.EmbedTask)];
        Assert.Equal(["arcface-mbf-w600k", "arcface-r50-w600k"], embedders.Select(entry => entry.Name));
        Assert.All(embedders, embedder =>
        {
            Assert.Equal(FaceEmbedderFamily.Name, embedder.Family);
            Assert.Equal((FaceAlign.Size, FaceAlign.Size), (embedder.InputWidth, embedder.InputHeight));
            Assert.Equal(ModelEntry.Rgb, embedder.ChannelOrder);
            Assert.Equal(-1.0, Normalised(embedder, 0), 6);
            Assert.Equal(1.0, Normalised(embedder, 255), 6);
            Assert.Matches("^[0-9a-f]{64}$", embedder.Sha256);
        });
    }

    [Fact]
    public void A_face_model_not_sent_fails_the_load_with_the_reason()
    {
        DetectorLoadException error = Assert.Throws<DetectorLoadException>(() =>
            FaceModelFiles.Load(_cache, new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default));

        Assert.Contains(FaceModule.DetectTask, error.Message, StringComparison.Ordinal);
    }

    private static double Normalised(ModelEntry entry, byte value) => ((value * entry.Scale) - entry.Mean![0]) / entry.Std![0];
}
