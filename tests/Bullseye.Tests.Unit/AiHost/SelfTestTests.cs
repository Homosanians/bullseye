using Bullseye.Ai.Host;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.AiHost;

// The passing self-test needs a model file, which only the image has: deploy/smoke.sh runs it there.
public sealed class SelfTestTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    private int Run(out string output, out string error)
    {
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();
        int code = SelfTest.Run(new AiHostOptions { ModelsDirectory = _directory.Path }, standardOutput, standardError, TimeProvider.System);
        output = standardOutput.ToString();
        error = standardError.ToString();
        return code;
    }

    [Fact]
    public void The_self_test_fails_and_says_why_when_the_default_model_file_is_missing()
    {
        File.WriteAllText(Path.Combine(_directory.Path, "models.json"), """
            {
              "default": "tiny",
              "models": [
                {
                  "name": "tiny", "version": "1", "family": "yolo", "file": "tiny.onnx",
                  "sha256": "0174f479b56ed842258ab846d705e504a9ba7407aede3d814377bfc0914bd6aa",
                  "inputWidth": 64, "inputHeight": 64, "resize": "letterbox", "channelOrder": "rgb", "scale": 0.003921569,
                  "outputNames": [ "output0" ], "classes": [ { "index": 0, "source": "person", "label": "person" } ],
                  "runtimes": [ "onnx" ]
                }
              ]
            }
            """);

        int code = Run(out string output, out string error);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith("The self-test failed:", error, StringComparison.Ordinal);
        Assert.Contains("tiny", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{ \"default\": \"tiny\", \"models\": [ ")]
    [InlineData("{ \"default\": \"tiny\", \"models\": [ { \"name\": \"tiny\", \"inputWidth\": \"wide\" } ] }")]
    [InlineData("not json at all")]
    public void The_self_test_fails_and_says_why_when_models_json_cannot_be_read(string text)
    {
        File.WriteAllText(Path.Combine(_directory.Path, "models.json"), text);

        int code = Run(out string output, out string error);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith("The self-test failed:", error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_self_test_fails_and_says_why_when_the_models_directory_has_no_models_json()
    {
        int code = Run(out string output, out string error);

        Assert.Equal(1, code);
        Assert.Empty(output);
        Assert.StartsWith("The self-test failed:", error, StringComparison.Ordinal);
    }
}
