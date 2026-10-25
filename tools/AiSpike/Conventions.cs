using System.IO.Compression;
using System.Text.Json;

namespace Bullseye.Tools.AiSpike;

/// <summary>Step 2.3: each family's output convention and preprocessing, tried on a still; and the seam check (same tensors from two runtimes).</summary>
internal static class Conventions
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static BgrImage LoadBgr(string path, int w, int h)
    {
        byte[] data = File.ReadAllBytes(path);
        if (data.Length != w * h * 3)
        {
            throw new InvalidDataException($"{path} is {data.Length} bytes, not {w}x{h} BGR24.");
        }

        return new BgrImage(w, h, data);
    }

    private static IEnumerable<Preprocess> Candidates(string family)
    {
        float[] mean = [0.485f, 0.456f, 0.406f];
        float[] std = [0.229f, 0.224f, 0.225f];
        switch (family)
        {
            case "yolox":
                yield return new(ResizeMode.Letterbox, false, 1f, null, null);
                yield return new(ResizeMode.Letterbox, true, 1f, null, null);
                yield return new(ResizeMode.Stretch, false, 1f, null, null);
                yield return new(ResizeMode.Letterbox, false, 1f / 255f, null, null);
                break;
            case "yolo":
                yield return new(ResizeMode.Letterbox, true, 1f / 255f, null, null);
                yield return new(ResizeMode.Letterbox, false, 1f / 255f, null, null);
                yield return new(ResizeMode.Letterbox, true, 1f, null, null);
                yield return new(ResizeMode.Stretch, true, 1f / 255f, null, null);
                break;
            case "detr":
                yield return new(ResizeMode.Stretch, true, 1f / 255f, mean, std);
                yield return new(ResizeMode.Letterbox, true, 1f / 255f, mean, std);
                yield return new(ResizeMode.Stretch, true, 1f / 255f, null, null);
                yield return new(ResizeMode.Stretch, false, 1f / 255f, mean, std);
                break;
            default:
                yield return new(ResizeMode.Stretch, true, 1f / 255f, null, null);
                yield return new(ResizeMode.Letterbox, true, 1f / 255f, null, null);
                yield return new(ResizeMode.Stretch, false, 1f / 255f, null, null);
                yield return new(ResizeMode.Stretch, true, 1f / 255f, mean, std);
                yield return new(ResizeMode.Stretch, true, 1f, null, null);
                break;
        }
    }

    public static int Run(string[] args)
    {
        string? only = ModelBench.Arg(args, "--model");
        string frame = ModelBench.Arg(args, "--frame") ?? "/app/fixtures/frame_640x360.bgr";
        string modelsDir = ModelBench.Arg(args, "--models") ?? "/app/models";
        string outDir = ModelBench.Arg(args, "--out") ?? "/work/out";
        bool seam = args.Contains("--fixtures");
        BgrImage img = LoadBgr(frame, 640, 360);
        Directory.CreateDirectory(outDir);
        var runtime = new OrtCpuRuntime(2);
        foreach (ModelSpec m in Catalog.All.Where(m => only is null || m.Name == only))
        {
            string path = Path.Combine(modelsDir, m.File);
            if (!File.Exists(path))
            {
                Console.WriteLine($"[{m.Name}] SKIPPED: not found");
                continue;
            }

            Console.WriteLine($"## {m.Name} (family guess {m.Family}, input {m.Width}x{m.Height})");
            using IInferenceSession session = runtime.Load(path);
            Console.WriteLine($"   io: in {string.Join(", ", session.Inputs.Select(i => i.Name + "[" + string.Join('x', i.Shape) + "]:" + i.ElementType))}  out {string.Join(", ", session.Outputs.Select(o => o.Name + "[" + string.Join('x', o.Shape) + "]:" + o.ElementType))}");
            int idx = 0;
            foreach (Preprocess p in Candidates(m.Family))
            {
                List<TensorData> inputs = Catalog.Inputs(m, session, img, p, out LetterboxGeometry g);
                IReadOnlyList<TensorData> outputs = session.Run(inputs);
                foreach (bool variant in new[] { false, true })
                {
                    if (m.Family == "detr-post" && variant)
                    {
                        continue;
                    }

                    List<Detection> dets;
                    try
                    {
                        dets = Catalog.Decode(m, outputs, variant);
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"   {p} variant={variant}: decode failed ({e.GetType().Name})");
                        continue;
                    }

                    var mapped = dets.Select(d => Decoders.Unmap(d, g, m.Width, m.Height)).OrderByDescending(d => d.Score).ToList();
                    string top = string.Join(" | ", mapped.Take(4).Select(d => $"c{d.Class} {d.Score:0.00} [{d.X1:0},{d.Y1:0},{d.X2:0},{d.Y2:0}]"));
                    Console.WriteLine($"   {p} variant={variant}: {mapped.Count} boxes >= {Decoders.ScoreFloor}; {top}");
                    if (mapped.Count > 0 && mapped.Count < 60)
                    {
                        Imaging.SaveAnnotated(img, mapped, Path.Combine(outDir, $"{m.Name}-{idx}-{(variant ? "v1" : "v0")}.png"));
                    }
                }

                idx++;
            }

            if (seam)
            {
                SeamAndFixture(m, path, session, img, outDir);
            }
        }

        return 0;
    }

    /// <summary>Same tensors through ORT CPU and the OpenVINO plugin on CPU: outputs compared, decodes compared; the fixture is written from the ORT CPU run.</summary>
    private static void SeamAndFixture(ModelSpec m, string path, IInferenceSession cpu, BgrImage img, string outDir)
    {
        Preprocess p = m.Default;
        List<TensorData> inputs = Catalog.Inputs(m, cpu, img, p, out LetterboxGeometry g);
        IReadOnlyList<TensorData> a = cpu.Run(inputs);
        bool variant = m.Family switch { "yolox" => ChosenVariant.YoloxGrid, "yolo" => ChosenVariant.YoloTransposed, "detr" => ChosenVariant.DetrSigmoid, _ => false };
        List<Detection> da = Catalog.Decode(m, a, variant);
        try
        {
            using IInferenceSession ov = new OpenVinoRuntime("CPU", null).Load(path);
            IReadOnlyList<TensorData> b = ov.Run(inputs);
            double maxDiff = 0;
            foreach (TensorData x in a)
            {
                TensorData y = b.First(t => t.Name == x.Name);
                if (x.Floats is not null)
                {
                    for (int i = 0; i < x.Floats.Length; i++)
                    {
                        maxDiff = Math.Max(maxDiff, Math.Abs(x.Floats[i] - y.Floats![i]));
                    }
                }
            }

            List<Detection> db = Catalog.Decode(m, b, variant);
            int matched = da.Count(d => db.Any(e => e.Class == d.Class && Detection.Iou(d, e) > 0.95f && Math.Abs(d.Score - e.Score) < 0.02f));
            Console.WriteLine($"   SEAM ort-cpu vs openvino-cpu: max |output diff| {maxDiff:0.0000}; decoded boxes {da.Count} vs {db.Count}; {matched} of {da.Count} match (IoU > 0.95, score within 0.02)");
        }
        catch (Exception e)
        {
            Console.WriteLine($"   SEAM openvino-cpu did not run: {e.GetType().Name}: {e.Message}");
        }

        WriteFixture(m, p, g, a, da, variant, outDir);
    }

    private static void WriteFixture(ModelSpec m, Preprocess p, LetterboxGeometry g, IReadOnlyList<TensorData> outputs, List<Detection> dets, bool variant, string outDir)
    {
        string bin = Path.Combine(outDir, m.Name + ".outputs.f32.gz");
        var meta = new List<object>();
        long offset = 0;
        using (FileStream fs = File.Create(bin))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
        {
            foreach (TensorData t in outputs)
            {
                if (t.Floats is not null)
                {
                    var bytes = new byte[t.Floats.Length * 4];
                    Buffer.BlockCopy(t.Floats, 0, bytes, 0, bytes.Length);
                    gz.Write(bytes);
                    meta.Add(new { name = t.Name, dtype = "float32", shape = t.Shape, offset, bytes = bytes.Length });
                    offset += bytes.Length;
                }
                else
                {
                    var bytes = new byte[t.Longs!.Length * 8];
                    Buffer.BlockCopy(t.Longs, 0, bytes, 0, bytes.Length);
                    gz.Write(bytes);
                    meta.Add(new { name = t.Name, dtype = "int64", shape = t.Shape, offset, bytes = bytes.Length });
                    offset += bytes.Length;
                }
            }
        }

        var doc = new
        {
            model = m.Name,
            family = m.Family,
            input = new { m.Width, m.Height, resize = p.Resize.ToString(), rgb = p.Rgb, scale = p.Scale, mean = p.Mean, std = p.Std, pad = (int)p.Pad },
            geometry = new { g.Scale, g.PadX, g.PadY, g.SourceW, g.SourceH },
            decodeVariant = variant,
            outputs = meta,
            expected = dets.Select(d => Decoders.Unmap(d, g, m.Width, m.Height)).OrderByDescending(d => d.Score).Select(d => new { d.Class, d.Score, d.X1, d.Y1, d.X2, d.Y2 }),
        };
        File.WriteAllText(Path.Combine(outDir, m.Name + ".json"), JsonSerializer.Serialize(doc, JsonOpts));
        Console.WriteLine($"   fixture written: {m.Name}.json + {m.Name}.outputs.f32.gz ({new FileInfo(bin).Length / 1024} KB)");
    }
}

/// <summary>The decode switches the findings settled on, in one place.</summary>
internal static class ChosenVariant
{
    public static bool YoloxGrid { get; set; } = true;

    public static bool YoloTransposed { get; set; }

    public static bool DetrSigmoid { get; set; } = true;
}
