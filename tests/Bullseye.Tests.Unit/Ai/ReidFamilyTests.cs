using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Faces;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Faces;
using Bullseye.Control.Host.Library;
using Bullseye.Control.Host.Modules;
using Bullseye.Control.Domain.Modules;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1h Task 5: the <c>osnet</c> family's input, and the faces module's <c>reid</c> requirement.</summary>
public sealed class ReidFamilyTests
{
    /// <summary>The entry the owner's export will carry (the file, hash and size are his export's).</summary>
    public static readonly ModelEntry Osnet = new(
        BodyReid.OsnetX025, "test", ReidFamily.Name, "osnet_x0_25.onnx", new string('0', 64),
        BodyReid.InputWidth, BodyReid.InputHeight, "stretch", ModelEntry.Rgb, 1 / 255f,
        [0.485f, 0.456f, 0.406f], [0.229f, 0.224f, 0.225f], [], [], "MIT", null, "Market-1501, MSMT17", ["onnx"],
        Task: BodyReid.Task);

    [Fact]
    public void The_input_is_the_crop_stretched_to_256_by_128_in_rgb_planes_with_imagenet_statistics()
    {
        // A 40 x 100 crop of pure red (packed BGR).
        byte[] crop = [.. Enumerable.Range(0, 40 * 100).SelectMany(_ => new byte[] { 0, 0, 255 })];
        var input = new float[3 * BodyReid.InputWidth * BodyReid.InputHeight];

        ReidFamily.Fill(crop, 40, 100, input, Osnet);

        int plane = BodyReid.InputWidth * BodyReid.InputHeight;
        Assert.All(input[..plane], value => Assert.Equal((1 - 0.485f) / 0.229f, value, 4));
        Assert.All(input[plane..(2 * plane)], value => Assert.Equal(-0.456f / 0.224f, value, 4));
        Assert.All(input[(2 * plane)..], value => Assert.Equal(-0.406f / 0.225f, value, 4));
    }

    [Theory]
    [InlineData(128, 128, "rgb")]
    [InlineData(256, 128, "rgb")]
    [InlineData(128, 256, "bgr")]
    public void An_entry_that_does_not_fit_the_family_is_refused_before_loading(int width, int height, string order)
    {
        ModelEntry entry = Osnet with { InputWidth = width, InputHeight = height, ChannelOrder = order };

        DetectorLoadException error = Assert.Throws<DetectorLoadException>(() =>
            ReidFamily.Create(entry, "missing.onnx", new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default));

        Assert.Contains("256 x 128", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1f, 0.485f, 0.229f)]
    [InlineData(1 / 255f, 0.5f, 0.229f)]
    [InlineData(1 / 255f, 0.485f, 0.5f)]
    public void An_entry_without_torchreid_s_normalisation_is_refused_before_loading(float scale, float firstMean, float firstStd)
    {
        ModelEntry entry = Osnet with { Scale = scale, Mean = [firstMean, 0.456f, 0.406f], Std = [firstStd, 0.224f, 0.225f] };

        DetectorLoadException error = Assert.Throws<DetectorLoadException>(() =>
            ReidFamily.Create(entry, "missing.onnx", new DetectorOptions { DeviceOrder = [InferenceRuntimes.Cpu] }, default));

        Assert.Contains("ImageNet", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_faces_module_needs_a_catalogued_reid_model_and_is_not_available_without_one()
    {
        ModuleManifest faces = ModuleRegistry.Builtin().Find("faces")!;
        ModelCatalogue catalogue = ModelCatalogue.Builtin();

        Assert.Contains(BodyReid.Task, faces.Models);

        // No reid entry until the owner's export gives the file its SHA-256 and size: a file-less entry would count as present.
        Assert.DoesNotContain(catalogue.Models, model => model.Task == BodyReid.Task);
        Assert.False(ModulesApi.ModelsCatalogued(catalogue, faces));
    }
}
