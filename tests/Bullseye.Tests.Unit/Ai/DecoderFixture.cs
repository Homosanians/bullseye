using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Tests.Unit.Contracts;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>
/// One family's captured output tensors from <c>tests/fixtures/decoders/</c> (Task 1's spike, ONNX Runtime CPU, one frame
/// of the owner's person-only clip at 640 x 360): the tensors, the preprocessing that made them, and the boxes the spike
/// decoded, in pixels of the 640 x 360 source, at its score floor of 0.3, best first.
/// </summary>
internal sealed record DecoderFixture(
    string Model,
    string Family,
    ModelEntry Entry,
    IReadOnlyList<OutputTensor> Outputs,
    int SourceWidth,
    int SourceHeight,
    float PadX,
    float PadY,
    IReadOnlyList<DecoderFixture.ExpectedBox> Expected)
{
    /// <summary>A tensor shape.</summary>
    public static ReadOnlyMemory<int> Dims(params int[] dimensions) => dimensions;

    /// <summary>The floor the spike decoded <see cref="Expected"/> at.</summary>
    public const float SpikeFloor = 0.3f;

    public sealed record ExpectedBox(int Class, float Score, float X1, float Y1, float X2, float Y2);

    public static DecoderFixture Load(string model)
    {
        string folder = SolutionFiles.File("tests", "fixtures", "decoders");
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, model + ".json")));
        JsonElement root = json.RootElement;
        JsonElement input = root.GetProperty("input");
        JsonElement geometry = root.GetProperty("geometry");

        byte[] bytes;
        using (var gzip = new GZipStream(File.OpenRead(Path.Combine(folder, model + ".outputs.f32.gz")), CompressionMode.Decompress))
        using (var copy = new MemoryStream())
        {
            gzip.CopyTo(copy);
            bytes = copy.ToArray();
        }

        var outputs = new List<OutputTensor>();
        foreach (JsonElement output in root.GetProperty("outputs").EnumerateArray())
        {
            int[] shape = [.. output.GetProperty("shape").EnumerateArray().Select(d => d.GetInt32())];
            int offset = output.GetProperty("offset").GetInt32();
            int length = output.GetProperty("bytes").GetInt32();
            ReadOnlySpan<byte> raw = bytes.AsSpan(offset, length);
            float[] values;
            if (output.GetProperty("dtype").GetString() == "int64")
            {
                values = new float[length / 8];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = BinaryPrimitives.ReadInt64LittleEndian(raw[(i * 8)..]);
                }
            }
            else
            {
                values = new float[length / 4];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = BinaryPrimitives.ReadSingleLittleEndian(raw[(i * 4)..]);
                }
            }

            outputs.Add(new OutputTensor(output.GetProperty("name").GetString()!, shape, values));
        }

        string family = root.GetProperty("family").GetString()!;
        float[]? mean = input.GetProperty("mean").ValueKind == JsonValueKind.Null ? null : [.. input.GetProperty("mean").EnumerateArray().Select(v => v.GetSingle())];
        float[]? std = input.GetProperty("std").ValueKind == JsonValueKind.Null ? null : [.. input.GetProperty("std").EnumerateArray().Select(v => v.GetSingle())];
        var entry = new ModelEntry(
            model, "fixture", family, null, null,
            input.GetProperty("Width").GetInt32(), input.GetProperty("Height").GetInt32(),
            input.GetProperty("resize").GetString()!.ToLowerInvariant(),
            input.GetProperty("rgb").GetBoolean() ? ModelEntry.Rgb : ModelEntry.Bgr,
            input.GetProperty("scale").GetSingle(), mean, std,
            [.. outputs.Select(o => o.Name)], [], "fixture", null, "fixture", ["onnx"]);

        IReadOnlyList<ExpectedBox> expected = [.. root.GetProperty("expected").EnumerateArray().Select(e => new ExpectedBox(
            e.GetProperty("Class").GetInt32(), e.GetProperty("Score").GetSingle(),
            e.GetProperty("X1").GetSingle(), e.GetProperty("Y1").GetSingle(), e.GetProperty("X2").GetSingle(), e.GetProperty("Y2").GetSingle()))];

        return new DecoderFixture(
            model, family, entry, outputs,
            geometry.GetProperty("SourceW").GetInt32(), geometry.GetProperty("SourceH").GetInt32(),
            geometry.GetProperty(nameof(PadX)).GetSingle(), geometry.GetProperty(nameof(PadY)).GetSingle(),
            expected);
    }

    /// <summary>The detections, through the decoder and back through the letterbox into pixels of the 640 x 360 source, best first.</summary>
    public IReadOnlyList<ExpectedBox> Decode(IOutputDecoder decoder, float floor)
    {
        var raw = new List<RawDetection>();
        decoder.Decode(Outputs, Entry, floor, raw);
        var letterbox = Letterbox.For(SourceWidth, SourceHeight, Entry.InputWidth, Entry.InputHeight, Entry.Resize);

        // The spike's own geometry for that frame: the padding must be the same, or the boxes would only agree by chance.
        Assert.Equal(PadX, letterbox.PadX);
        Assert.Equal(PadY, letterbox.PadY);
        return [.. raw.OrderByDescending(d => d.Score).Select(d =>
        {
            Box box = letterbox.ToFrame(d.X1, d.Y1, d.X2, d.Y2);
            return new ExpectedBox(d.ClassIndex, d.Score, box.X1 * SourceWidth, box.Y1 * SourceHeight, box.X2 * SourceWidth, box.Y2 * SourceHeight);
        })];
    }

    /// <summary>Asserts the decoded boxes are the recorded ones: same classes, in the same order, scores and corners within a hair.</summary>
    public void AssertRecorded(IReadOnlyList<ExpectedBox> decoded)
    {
        Assert.Equal(Expected.Count, decoded.Count);
        for (int i = 0; i < Expected.Count; i++)
        {
            ExpectedBox want = Expected[i];
            ExpectedBox got = decoded[i];
            Assert.Equal(want.Class, got.Class);
            Assert.Equal(want.Score, got.Score, 4);
            Assert.Equal(want.X1, got.X1, 0.05f);
            Assert.Equal(want.Y1, got.Y1, 0.05f);
            Assert.Equal(want.X2, got.X2, 0.05f);
            Assert.Equal(want.Y2, got.Y2, 0.05f);
        }
    }
}
