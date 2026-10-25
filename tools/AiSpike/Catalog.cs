namespace Bullseye.Tools.AiSpike;

/// <summary>One candidate model (Q1). The licence, the training data and the published COCO AP are for the record and the pick.</summary>
internal sealed record ModelSpec(
    string Name,
    string File,
    string Family,
    int Width,
    int Height,
    double CocoAp,
    string ApSource,
    string License,
    string TrainingData,
    Preprocess Default);

internal static class Catalog
{
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    // The default preprocess of each family is the combination Step 2.3 found (see the 1d spike notes).
    public static readonly Preprocess Yolox = new(ResizeMode.Letterbox, false, 1f, null, null);
    public static readonly Preprocess Yolo = new(ResizeMode.Letterbox, true, 1f / 255f, null, null);
    public static readonly Preprocess Detr = new(ResizeMode.Stretch, true, 1f / 255f, Mean, Std);
    public static readonly Preprocess DetrPost = new(ResizeMode.Stretch, true, 1f / 255f, null, null);

    public static readonly IReadOnlyList<ModelSpec> All =
    [
        new("yolox-s", "yolox_s.onnx", "yolox", 640, 640, 40.5, "YOLOX README (640 px)", "Apache-2.0", "COCO train2017, from scratch (YOLOX paper)", Yolox),
        new("yolo11n", "yolo11n.onnx", "yolo", 640, 640, 39.5, "Ultralytics docs, yolo11.md (val 640 px)", "AGPL-3.0 or Ultralytics Enterprise", "COCO train2017, pre-trained weights by Ultralytics", Yolo),
        new("yolo11s", "yolo11s.onnx", "yolo", 640, 640, 47.0, "Ultralytics docs, yolo11.md (val 640 px)", "AGPL-3.0 or Ultralytics Enterprise", "COCO train2017, pre-trained weights by Ultralytics", Yolo),
        new("rtdetr-r18", "rtdetr-r18.onnx", "detr-post", 640, 640, 46.5, "RT-DETR README (46.4 in rtdetr_pytorch/README)", "Apache-2.0", "COCO train2017, backbone ImageNet pre-trained (converted from PaddlePaddle)", DetrPost),
        new("rfdetr-n", "rfdetr-n.onnx", "detr", 384, 384, 48.4, "RF-DETR README (384 px)", "Apache-2.0", "COCO train2017; DINOv2 backbone pre-trained by Meta", Detr),
        new("rfdetr-s", "rfdetr-s.onnx", "detr", 512, 512, 53.0, "RF-DETR README (512 px)", "Apache-2.0", "COCO train2017; DINOv2 backbone pre-trained by Meta", Detr),
        new("dfine-n", "dfine-n.onnx", "detr-post", 640, 640, 42.8, "D-FINE README (COCO val, 640 px)", "Apache-2.0", "COCO train2017", DetrPost),
        new("dfine-s", "dfine-s.onnx", "detr-post", 640, 640, 48.5, "D-FINE README (COCO val, 640 px)", "Apache-2.0", "COCO train2017", DetrPost),
    ];

    public static ModelSpec Find(string name) => All.First(m => m.Name == name);

    /// <summary>The input tensors of a model for one picture, by the family's conventions.</summary>
    public static List<TensorData> Inputs(ModelSpec m, IInferenceSession session, BgrImage img, Preprocess p, out LetterboxGeometry geometry)
    {
        float[] pixels = Imaging.ToTensor(img, m.Width, m.Height, p, out geometry);
        var inputs = new List<TensorData>();
        foreach (TensorInfo info in session.Inputs)
        {
            if (info.Shape.Length == 4)
            {
                inputs.Add(new TensorData(info.Name, [1, 3, m.Height, m.Width], pixels));
            }
            else
            {
                // orig_target_sizes: width then height, as the DETR post-processors take them.
                inputs.Add(new TensorData(info.Name, [1, 2], null, [m.Width, m.Height]));
            }
        }

        return inputs;
    }

    public static List<Detection> Decode(ModelSpec m, IReadOnlyList<TensorData> outputs, bool variant)
    {
        TensorData ByName(string n) => outputs.First(o => o.Name == n);
        switch (m.Family)
        {
            case "yolox":
                return Decoders.Yolox(outputs[0], m.Width, m.Height, variant);
            case "yolo":
                return Decoders.Yolo(outputs[0], variant);
            case "detr-post":
                return Decoders.DetrPost(ByName("labels"), ByName("boxes"), ByName("scores"));
            default:
                TensorData boxes = outputs.First(o => o.Shape[^1] == 4);
                TensorData logits = outputs.First(o => o != boxes);
                return Decoders.Detr(boxes, logits, m.Width, m.Height, variant);
        }
    }
}
