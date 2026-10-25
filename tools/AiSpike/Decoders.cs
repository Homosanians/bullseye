namespace Bullseye.Tools.AiSpike;

/// <summary>A detection in the pixel space of the model's input (or, after Unmap, of the source picture).</summary>
internal readonly record struct Detection(float X1, float Y1, float X2, float Y2, float Score, int Class)
{
    public float Area => Math.Max(0, X2 - X1) * Math.Max(0, Y2 - Y1);

    public static float Iou(Detection a, Detection b)
    {
        float ix = Math.Max(0, Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1));
        float iy = Math.Max(0, Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1));
        float inter = ix * iy;
        float union = a.Area + b.Area - inter;
        return union <= 0 ? 0 : inter / union;
    }
}

/// <summary>The output decoders of the four families (decision D2), each with the switches Step 2.3 tries.</summary>
internal static class Decoders
{
    public const float ScoreFloor = 0.3f;

    /// <summary>YOLOX: [1, N, 5 + classes]; with <paramref name="grid"/> the cells and strides are applied (the 2021 export may already do it).</summary>
    public static List<Detection> Yolox(TensorData t, int inW, int inH, bool grid)
    {
        float[] d = t.Floats!;
        int n = (int)t.Shape[1];
        int stride = (int)t.Shape[2];
        int classes = stride - 5;
        var boxes = new List<Detection>();
        var gx = new int[n];
        var gy = new int[n];
        var gs = new int[n];
        if (grid)
        {
            int k = 0;
            foreach (int s in new[] { 8, 16, 32 })
            {
                int w = inW / s;
                int h = inH / s;
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        if (k < n)
                        {
                            gx[k] = x;
                            gy[k] = y;
                            gs[k] = s;
                            k++;
                        }
                    }
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            int o = i * stride;
            float obj = d[o + 4];
            int best = 0;
            float bs = 0;
            for (int c = 0; c < classes; c++)
            {
                float v = d[o + 5 + c];
                if (v > bs)
                {
                    bs = v;
                    best = c;
                }
            }

            float score = obj * bs;
            if (score < ScoreFloor)
            {
                continue;
            }

            float cx = d[o];
            float cy = d[o + 1];
            float w2 = d[o + 2];
            float h2 = d[o + 3];
            if (grid)
            {
                cx = (cx + gx[i]) * gs[i];
                cy = (cy + gy[i]) * gs[i];
                w2 = MathF.Exp(w2) * gs[i];
                h2 = MathF.Exp(h2) * gs[i];
            }

            boxes.Add(new Detection(cx - (w2 / 2), cy - (h2 / 2), cx + (w2 / 2), cy + (h2 / 2), score, best));
        }

        return Nms(boxes, 0.45f);
    }

    /// <summary>YOLO v8/11: [1, 4 + classes, N] (<paramref name="transposed"/> false) or [1, N, 4 + classes]. No objectness.</summary>
    public static List<Detection> Yolo(TensorData t, bool transposed)
    {
        float[] d = t.Floats!;
        int a = (int)t.Shape[1];
        int b = (int)t.Shape[2];
        int rows = transposed ? b : a;
        int n = transposed ? a : b;
        int classes = rows - 4;
        var boxes = new List<Detection>();
        for (int i = 0; i < n; i++)
        {
            float At(int r) => transposed ? d[(i * rows) + r] : d[(r * n) + i];
            int best = 0;
            float bs = 0;
            for (int c = 0; c < classes; c++)
            {
                float v = At(4 + c);
                if (v > bs)
                {
                    bs = v;
                    best = c;
                }
            }

            if (bs < ScoreFloor)
            {
                continue;
            }

            float cx = At(0);
            float cy = At(1);
            float w = At(2);
            float h = At(3);
            boxes.Add(new Detection(cx - (w / 2), cy - (h / 2), cx + (w / 2), cy + (h / 2), bs, best));
        }

        return Nms(boxes, 0.45f);
    }

    /// <summary>Raw DETR style: boxes [1, Q, 4] as normalised cx, cy, w, h and logits [1, Q, C]. No NMS.</summary>
    public static List<Detection> Detr(TensorData boxes, TensorData logits, int inW, int inH, bool sigmoid)
    {
        int q = (int)boxes.Shape[1];
        int c = (int)logits.Shape[2];
        var result = new List<Detection>();
        for (int i = 0; i < q; i++)
        {
            int best = 0;
            float bs = float.NegativeInfinity;
            for (int k = 0; k < c; k++)
            {
                float v = logits.Floats![(i * c) + k];
                if (v > bs)
                {
                    bs = v;
                    best = k;
                }
            }

            float score = sigmoid ? 1f / (1f + MathF.Exp(-bs)) : bs;
            if (score < ScoreFloor)
            {
                continue;
            }

            float cx = boxes.Floats![i * 4] * inW;
            float cy = boxes.Floats![(i * 4) + 1] * inH;
            float w = boxes.Floats![(i * 4) + 2] * inW;
            float h = boxes.Floats![(i * 4) + 3] * inH;
            result.Add(new Detection(cx - (w / 2), cy - (h / 2), cx + (w / 2), cy + (h / 2), score, best));
        }

        return result;
    }

    /// <summary>Exports that include the post-processor: labels [1, Q], boxes [1, Q, 4] in pixels (xyxy), scores [1, Q].</summary>
    public static List<Detection> DetrPost(TensorData labels, TensorData boxes, TensorData scores)
    {
        int q = (int)scores.Shape[1];
        var result = new List<Detection>();
        for (int i = 0; i < q; i++)
        {
            float s = scores.Floats![i];
            if (s < ScoreFloor)
            {
                continue;
            }

            int label = labels.Longs is { } l ? (int)l[i] : (int)labels.Floats![i];
            result.Add(new Detection(boxes.Floats![i * 4], boxes.Floats![(i * 4) + 1], boxes.Floats![(i * 4) + 2], boxes.Floats![(i * 4) + 3], s, label));
        }

        return result;
    }

    public static List<Detection> Nms(List<Detection> boxes, float iou)
    {
        var sorted = boxes.OrderByDescending(b => b.Score).ToList();
        var keep = new List<Detection>();
        foreach (Detection b in sorted)
        {
            if (keep.All(k => k.Class != b.Class || Detection.Iou(k, b) < iou))
            {
                keep.Add(b);
            }
        }

        return keep;
    }

    /// <summary>Back from the model's input space to the source picture.</summary>
    public static Detection Unmap(Detection d, LetterboxGeometry g, int inW, int inH)
    {
        if (g.Scale > 0)
        {
            return d with
            {
                X1 = Math.Clamp((d.X1 - g.PadX) / g.Scale, 0, g.SourceW),
                Y1 = Math.Clamp((d.Y1 - g.PadY) / g.Scale, 0, g.SourceH),
                X2 = Math.Clamp((d.X2 - g.PadX) / g.Scale, 0, g.SourceW),
                Y2 = Math.Clamp((d.Y2 - g.PadY) / g.Scale, 0, g.SourceH),
            };
        }

        float sx = (float)g.SourceW / inW;
        float sy = (float)g.SourceH / inH;
        return d with { X1 = d.X1 * sx, X2 = d.X2 * sx, Y1 = d.Y1 * sy, Y2 = d.Y2 * sy };
    }
}
