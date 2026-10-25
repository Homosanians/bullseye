using System.IO.Compression;

namespace Bullseye.Tools.AiSpike;

/// <summary>A packed BGR24 picture.</summary>
internal sealed record BgrImage(int Width, int Height, byte[] Data);

/// <summary>How the picture is brought to the model's input size.</summary>
internal enum ResizeMode
{
    Letterbox,
    Stretch,
}

/// <summary>The preprocessing choices tried per family (Step 2.3).</summary>
internal sealed record Preprocess(ResizeMode Resize, bool Rgb, float Scale, float[]? Mean, float[]? Std, byte Pad = 114)
{
    public override string ToString() =>
        $"{Resize}/{(Rgb ? "RGB" : "BGR")}/x{Scale:0.####}{(Mean is null ? string.Empty : "/imagenet")}";
}

internal readonly record struct LetterboxGeometry(float Scale, float PadX, float PadY, int SourceW, int SourceH);

internal static class Imaging
{
    /// <summary>Resizes (bilinear) and packs a picture into a float CHW tensor of the model's size.</summary>
    public static float[] ToTensor(BgrImage src, int dstW, int dstH, Preprocess p, out LetterboxGeometry geometry)
    {
        float scale;
        float padX = 0;
        float padY = 0;
        int newW;
        int newH;
        if (p.Resize == ResizeMode.Letterbox)
        {
            scale = Math.Min((float)dstW / src.Width, (float)dstH / src.Height);
            newW = (int)MathF.Round(src.Width * scale);
            newH = (int)MathF.Round(src.Height * scale);
            padX = (dstW - newW) / 2f;
            padY = (dstH - newH) / 2f;
        }
        else
        {
            newW = dstW;
            newH = dstH;
            scale = 1;
        }

        geometry = p.Resize == ResizeMode.Letterbox
            ? new LetterboxGeometry(scale, MathF.Floor(padX), MathF.Floor(padY), src.Width, src.Height)
            : new LetterboxGeometry(0, 0, 0, src.Width, src.Height);

        int ox = (int)MathF.Floor(padX);
        int oy = (int)MathF.Floor(padY);
        var tensor = new float[3 * dstW * dstH];
        int plane = dstW * dstH;
        float fill = p.Pad;
        for (int y = 0; y < dstH; y++)
        {
            for (int x = 0; x < dstW; x++)
            {
                float b = fill;
                float g = fill;
                float r = fill;
                int sx = x - ox;
                int sy = y - oy;
                if (sx >= 0 && sy >= 0 && sx < newW && sy < newH)
                {
                    float fx = (sx + 0.5f) * src.Width / newW - 0.5f;
                    float fy = (sy + 0.5f) * src.Height / newH - 0.5f;
                    Sample(src, fx, fy, out b, out g, out r);
                }

                float c0 = p.Rgb ? r : b;
                float c2 = p.Rgb ? b : r;
                int i = (y * dstW) + x;
                tensor[i] = Norm(c0, 0, p);
                tensor[plane + i] = Norm(g, 1, p);
                tensor[(2 * plane) + i] = Norm(c2, 2, p);
            }
        }

        return tensor;
    }

    private static float Norm(float v, int channel, Preprocess p)
    {
        v *= p.Scale;
        if (p.Mean is { } mean && p.Std is { } std)
        {
            v = (v - mean[channel]) / std[channel];
        }

        return v;
    }

    private static void Sample(BgrImage s, float fx, float fy, out float b, out float g, out float r)
    {
        int x0 = Math.Clamp((int)MathF.Floor(fx), 0, s.Width - 1);
        int y0 = Math.Clamp((int)MathF.Floor(fy), 0, s.Height - 1);
        int x1 = Math.Min(x0 + 1, s.Width - 1);
        int y1 = Math.Min(y0 + 1, s.Height - 1);
        float tx = Math.Clamp(fx - x0, 0, 1);
        float ty = Math.Clamp(fy - y0, 0, 1);
        b = Lerp(s, x0, y0, x1, y1, tx, ty, 0);
        g = Lerp(s, x0, y0, x1, y1, tx, ty, 1);
        r = Lerp(s, x0, y0, x1, y1, tx, ty, 2);
    }

    private static float Lerp(BgrImage s, int x0, int y0, int x1, int y1, float tx, float ty, int c)
    {
        float a = s.Data[(((y0 * s.Width) + x0) * 3) + c];
        float b = s.Data[(((y0 * s.Width) + x1) * 3) + c];
        float d = s.Data[(((y1 * s.Width) + x0) * 3) + c];
        float e = s.Data[(((y1 * s.Width) + x1) * 3) + c];
        return ((a + ((b - a) * tx)) * (1 - ty)) + ((d + ((e - d) * tx)) * ty);
    }

    /// <summary>Draws one-pixel rectangles on a copy of the picture and saves it as PNG. For looking at, never committed.</summary>
    public static void SaveAnnotated(BgrImage src, IEnumerable<Detection> boxes, string path)
    {
        byte[] data = (byte[])src.Data.Clone();
        foreach (Detection d in boxes)
        {
            int x1 = Math.Clamp((int)d.X1, 0, src.Width - 1);
            int x2 = Math.Clamp((int)d.X2, 0, src.Width - 1);
            int y1 = Math.Clamp((int)d.Y1, 0, src.Height - 1);
            int y2 = Math.Clamp((int)d.Y2, 0, src.Height - 1);
            for (int x = x1; x <= x2; x++)
            {
                Paint(data, src.Width, x, y1);
                Paint(data, src.Width, x, y2);
            }

            for (int y = y1; y <= y2; y++)
            {
                Paint(data, src.Width, x1, y);
                Paint(data, src.Width, x2, y);
            }
        }

        WritePng(path, src.Width, src.Height, data);
    }

    private static void Paint(byte[] data, int w, int x, int y)
    {
        int i = ((y * w) + x) * 3;
        data[i] = 0;
        data[i + 1] = 255;
        data[i + 2] = 0;
    }

    public static void WritePng(string path, int w, int h, byte[] bgr)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[(w * 3) + 1];
            for (int y = 0; y < h; y++)
            {
                row[0] = 0;
                for (int x = 0; x < w; x++)
                {
                    int s = ((y * w) + x) * 3;
                    row[1 + (x * 3)] = bgr[s + 2];
                    row[2 + (x * 3)] = bgr[s + 1];
                    row[3 + (x * 3)] = bgr[s];
                }

                z.Write(row);
            }
        }

        using FileStream f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        WriteBe(ihdr, 0, w);
        WriteBe(ihdr, 4, h);
        ihdr[8] = 8;
        ihdr[9] = 2;
        Chunk(f, "IHDR", ihdr);
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", []);
    }

    private static void WriteBe(byte[] b, int o, int v)
    {
        b[o] = (byte)(v >> 24);
        b[o + 1] = (byte)(v >> 16);
        b[o + 2] = (byte)(v >> 8);
        b[o + 3] = (byte)v;
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        WriteBe(len, 0, data.Length);
        s.Write(len);
        byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        uint crc = Crc(Crc(0xFFFFFFFF, t), data) ^ 0xFFFFFFFF;
        var c = new byte[4];
        WriteBe(c, 0, (int)crc);
        s.Write(c);
    }

    private static uint Crc(uint crc, byte[] data)
    {
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return crc;
    }
}
