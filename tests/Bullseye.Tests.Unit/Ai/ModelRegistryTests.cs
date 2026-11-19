using System.Security.Cryptography;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bullseye.Tests.Unit.Ai;

public sealed class ModelRegistryTests : IDisposable
{
    private static readonly IDetectorFamily[] Families = [new OnnxDetectorFamily(new DetectorOptions(), NullLogger.Instance), new ColorBlobFamily()];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "bullseye-registry-" + Guid.NewGuid().ToString("N"));
    private readonly string _builtIn;
    private readonly string _user;

    public ModelRegistryTests()
    {
        _builtIn = Directory.CreateDirectory(Path.Combine(_root, "app-models")).FullName;
        _user = Directory.CreateDirectory(Path.Combine(_root, "data-models")).FullName;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_model_whose_hash_differs_is_refused()
    {
        string good = ModelFile(_builtIn, "good.onnx", "the tested export");
        _ = ModelFile(_builtIn, "changed.onnx", "a re-export");
        Registry(_builtIn, Entry("good", "yolo", "good.onnx", good), Entry("changed", "yolo", "changed.onnx", good));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("good", out _));
        Assert.False(registry.TryGet("changed", out _));
        RefusedModel refused = Assert.Single(registry.Refused);
        Assert.Equal("changed", refused.Name);
        Assert.Contains("SHA-256", refused.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_of_an_unknown_family_is_refused_with_its_reason()
    {
        string hash = ModelFile(_builtIn, "m.onnx", "bytes");
        Registry(_builtIn, Entry("future", "segformer", "m.onnx", hash));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        RefusedModel refused = Assert.Single(registry.Refused);
        Assert.Equal("future", refused.Name);
        Assert.Contains("segformer", refused.Reason, StringComparison.Ordinal);
        Assert.Empty(registry.Models);
        Assert.Equal("future", Assert.Single(registry.Known).Name);
    }

    [Fact]
    public void A_missing_file_and_a_file_outside_the_directory_are_refused()
    {
        string hash = ModelFile(_root, "outside.onnx", "bytes");
        Registry(_builtIn, Entry("missing", "yolo", "missing.onnx", hash), Entry("escape", "yolo", "../outside.onnx", hash));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.Equal(["missing", "escape"], registry.Refused.Select(r => r.Name));
        Assert.Contains("outside", registry.RefusalOf("escape")!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_user_entry_in_the_data_directory_is_added_and_overrides_a_built_in_of_the_same_name()
    {
        string builtInHash = ModelFile(_builtIn, "m.onnx", "built in");
        string userHash = ModelFile(_user, "mine.onnx", "the user's own");
        Registry(_builtIn, Entry("shared", "yolo", "m.onnx", builtInHash, version: "built-in"), Entry("other", "yolo", "m.onnx", builtInHash));
        Registry(_user, Entry("shared", "yolo", "mine.onnx", userHash, version: "user"), Entry("extra", "colorblob", null, null));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, _user, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("shared", out RegisteredModel shared));
        Assert.Equal("user", shared.Entry.Version);
        Assert.Equal(_user, shared.Directory);
        Assert.True(shared.IsUserEntry);
        Assert.True(registry.TryGet("extra", out RegisteredModel extra));
        Assert.True(extra.IsUserEntry);
        Assert.True(registry.TryGet("other", out RegisteredModel other));
        Assert.False(other.IsUserEntry);
        Assert.Equal(["shared", "other", "extra"], registry.Models.Select(m => m.Entry.Name));
    }

    [Fact]
    public void A_refused_user_entry_does_not_fall_back_to_the_built_in_of_its_name()
    {
        string hash = ModelFile(_builtIn, "m.onnx", "built in");
        Registry(_builtIn, Entry("shared", "yolo", "m.onnx", hash));
        Registry(_user, Entry("shared", "yolo", "absent.onnx", hash));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, _user, Families, NullLogger.Instance);

        Assert.False(registry.TryGet("shared", out _));
        Assert.NotNull(registry.RefusalOf("shared"));
    }

    [Fact]
    public void A_malformed_entry_is_refused_and_the_others_load()
    {
        string hash = ModelFile(_builtIn, "m.onnx", "bytes");
        File.WriteAllText(Path.Combine(_builtIn, ModelRegistry.FileName), $$"""
            { "models": [ { "name": "broken", "family": "yolo" }, {{Entry("fine", "yolo", "m.onnx", hash)}} ] }
            """);

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("fine", out _));
        Assert.Equal("broken", Assert.Single(registry.Refused).Name);
    }

    [Fact]
    public void Every_entry_names_its_family_input_labels_licence_and_training_data()
    {
        // The shipped registry, as the image carries it.
        IReadOnlyList<ModelEntry> shipped = LabelMapTests.BuiltIn();

        Assert.NotEmpty(shipped);
        Assert.All(shipped, entry =>
        {
            Assert.Contains(entry.Family, (string[])["yolox", "yolo", "yolo-e2e", "detr", "detr-post"]);
            Assert.True(entry.InputWidth > 0 && entry.InputHeight > 0);
            Assert.Contains(entry.Resize, (string[])[ModelEntry.LetterboxResize, ModelEntry.StretchResize]);
            Assert.Contains(entry.ChannelOrder, (string[])[ModelEntry.Rgb, ModelEntry.Bgr]);
            Assert.NotEmpty(entry.OutputNames);
            Assert.Contains(entry.Classes, c => c.Label == "person");
            Assert.False(string.IsNullOrWhiteSpace(entry.Licence));
            Assert.False(string.IsNullOrWhiteSpace(entry.TrainingData));
            Assert.Matches("^[0-9a-f]{64}$", entry.Sha256!);
            Assert.NotEmpty(entry.Runtimes);
            Assert.DoesNotContain(entry.Runtimes, r => r.Contains("openvino", StringComparison.OrdinalIgnoreCase));
        });
    }

    [Fact]
    public void A_module_s_model_is_not_a_detector_and_an_entry_without_task_is_one()
    {
        string hash = ModelFile(_builtIn, "d.onnx", "a detector");
        Registry(
            _builtIn,
            Entry("plain", "yolo", "d.onnx", hash),
            "{ \"name\": \"reader\", \"task\": \"plate_ocr\", \"family\": \"plate-ocr-slots\", \"file\": \"r.onnx\", \"sha256\": \"" + new string('a', 64) + "\" }");

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("plain", out _));
        Assert.DoesNotContain(registry.Known, entry => entry.Name == "reader");
        Assert.Empty(registry.Refused);
    }

    [Fact]
    public void An_entry_without_task_is_a_detector()
    {
        string hash = ModelFile(_user, "d.onnx", "a sent detector");
        Registry(_builtIn, Entry("own", "colorblob", null, null));
        Registry(_user, Entry("untasked", "yolo", "d.onnx", hash));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, _user, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("untasked", out RegisteredModel model));
        Assert.Null(model.Entry.Task);
        Assert.Contains("untasked", registry.UserNames);
    }

    [Fact]
    public void A_sent_model_s_name_is_known_as_sent_even_when_refused()
    {
        Registry(_builtIn, Entry("own", "colorblob", null, null));
        Registry(_user, Entry("sent", "yolo", "missing.onnx", new string('a', 64)));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, _user, Families, NullLogger.Instance);

        Assert.Equal(["sent"], registry.UserNames);
        Assert.Equal("sent", Assert.Single(registry.Refused).Name);
    }

    [Fact]
    public void The_shipped_registry_names_its_default_and_the_default_is_an_entry()
    {
        ModelRegistry registry = ModelRegistry.Load(Path.Combine(AppContext.BaseDirectory, "models"), null, Families, NullLogger.Instance);

        Assert.Equal("yolo26n", registry.Default);
        Assert.Contains(registry.Known, e => e.Name == registry.Default);
    }

    [Fact]
    public void A_licence_refuses_nothing()
    {
        string hash = ModelFile(_builtIn, "m.onnx", "bytes");
        Registry(_builtIn, Entry("copyleft", "yolo", "m.onnx", hash, licence: "AGPL-3.0"));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("copyleft", out _));
    }

    [Fact]
    public void An_entry_of_a_family_that_runs_a_file_and_names_none_is_refused_at_load()
    {
        Registry(_builtIn, Entry("no-file", "yolo", null, null), Entry("fake", "colorblob", null, null));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.Contains("names none", registry.RefusalOf("no-file")!.Reason, StringComparison.Ordinal);
        Assert.True(registry.TryGet("fake", out _));
    }

    [Fact]
    public void A_user_entry_without_its_licence_or_other_optional_fields_loads()
    {
        string hash = ModelFile(_user, "mine.onnx", "the user's own");
        File.WriteAllText(Path.Combine(_builtIn, ModelRegistry.FileName), """{ "models": [] }""");
        File.WriteAllText(Path.Combine(_user, ModelRegistry.FileName), $$"""
            { "models": [ {
              "name": "mine", "version": "1", "family": "yolo", "file": "mine.onnx", "sha256": "{{hash}}",
              "inputWidth": 320, "inputHeight": 320, "resize": "letterbox", "channelOrder": "rgb", "scale": 0.0039,
              "outputNames": [ "output0" ], "classes": [ { "index": 0, "source": "person", "label": "person" } ]
            } ] }
            """);

        ModelRegistry registry = ModelRegistry.Load(_builtIn, _user, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("mine", out RegisteredModel mine), registry.RefusalOf("mine")?.Reason);
        Assert.Equal("not recorded", mine.Entry.Licence);
        Assert.Equal("not recorded", mine.Entry.TrainingData);
        Assert.Null(mine.Entry.LicenceUrl);
        Assert.Null(mine.Entry.Mean);
        Assert.Empty(mine.Entry.Runtimes);
    }

    [Fact]
    public void The_shipped_detr_post_entry_names_its_size_input()
    {
        ModelEntry dfine = Assert.Single(LabelMapTests.BuiltIn(), e => e.Family == "detr-post");

        Assert.Equal("orig_target_sizes", dfine.SizeInput);
        Assert.All(LabelMapTests.BuiltIn().Where(e => e.Family != "detr-post"), e => Assert.Null(e.SizeInput));
    }

    [Fact]
    public void Only_the_shipped_default_has_a_dynamic_input_and_every_other_entry_keeps_its_one_size()
    {
        ModelEntry yolo26n = Assert.Single(LabelMapTests.BuiltIn(), e => e.Name == "yolo26n");

        Assert.Equal((640, 640, 32), (yolo26n.InputWidth, yolo26n.InputHeight, yolo26n.Stride));
        Assert.All(LabelMapTests.BuiltIn().Where(e => e.Name != "yolo26n"), e => Assert.Equal(0, e.Stride));
        Assert.Null(ModelRegistry.StrideRefusal(yolo26n));
    }

    [Fact]
    public void A_stride_loads_on_a_letterboxed_yolo_e2e_entry_and_is_refused_elsewhere()
    {
        string hash = ModelFile(_builtIn, "m.onnx", "bytes");
        Registry(
            _builtIn,
            Strided(Entry("rect", "yolo-e2e", "m.onnx", hash), 32),
            Strided(Entry("anchors", "yolo", "m.onnx", hash), 32),
            Strided(Entry("stretched", "yolo-e2e", "m.onnx", hash).Replace("\"letterbox\"", "\"stretch\"", StringComparison.Ordinal), 32),
            Strided(Entry("uneven", "yolo-e2e", "m.onnx", hash), 48),
            Strided(Entry("negative", "yolo-e2e", "m.onnx", hash), -32),
            Entry("fixed", "yolo-e2e", "m.onnx", hash));

        ModelRegistry registry = ModelRegistry.Load(_builtIn, null, Families, NullLogger.Instance);

        Assert.True(registry.TryGet("rect", out RegisteredModel rect), registry.RefusalOf("rect")?.Reason);
        Assert.Equal(32, rect.Entry.Stride);
        Assert.True(registry.TryGet("fixed", out RegisteredModel fixedSize));
        Assert.Equal(0, fixedSize.Entry.Stride);
        Assert.Contains("yolo-e2e family only", registry.RefusalOf("anchors")!.Reason, StringComparison.Ordinal);
        Assert.Contains("letterbox", registry.RefusalOf("stretched")!.Reason, StringComparison.Ordinal);
        Assert.Contains("whole number of strides", registry.RefusalOf("uneven")!.Reason, StringComparison.Ordinal);
        Assert.Contains("negative", registry.RefusalOf("negative")!.Reason, StringComparison.Ordinal);
    }

    private static string Strided(string entry, int stride) =>
        entry.Replace("\"inputHeight\": 640,", $"\"inputHeight\": 640, \"stride\": {stride},", StringComparison.Ordinal);

    private static string ModelFile(string directory, string name, string content)
    {
        string path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    }

    private static void Registry(string directory, params string[] entries) =>
        File.WriteAllText(Path.Combine(directory, ModelRegistry.FileName), $$"""
            // A test registry.
            { "models": [ {{string.Join(",\n", entries)}} ] }
            """);

    private static string Entry(string name, string family, string? file, string? sha256, string version = "1", string licence = "Apache-2.0") => $$"""
        {
          "name": "{{name}}", "version": "{{version}}", "family": "{{family}}",
          "file": {{(file is null ? "null" : $"\"{file}\"")}}, "sha256": {{(sha256 is null ? "null" : $"\"{sha256}\"")}},
          "inputWidth": 640, "inputHeight": 640, "resize": "letterbox", "channelOrder": "rgb", "scale": 0.0039, "mean": null, "std": null,
          "outputNames": [ "output0" ],
          "classes": [ { "index": 0, "source": "person", "label": "person", "subLabel": null } ],
          "licence": "{{licence}}", "licenceUrl": null, "trainingData": "COCO", "runtimes": [ "onnx" ]
        }
        """;
}
