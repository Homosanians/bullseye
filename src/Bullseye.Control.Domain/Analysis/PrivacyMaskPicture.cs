using System.Buffers.Binary;
using System.IO.Compression;

namespace Bullseye.Control.Domain.Analysis;

/// <summary>
/// A camera's privacy masks drawn as a picture to lay over its frames on the box (blacked out wherever the picture is
/// shown): black where a mask is, clear elsewhere. It is drawn generously: every pixel a mask touches at all is black, its edge
/// pixels too, never blended, so no pixel under a mask can show through at its rim. A picture is a PNG of one bit a pixel (black
/// and clear), small enough to hand to ffmpeg as a <c>data:</c> address, so that ffmpeg is still given no file path.
/// </summary>
public sealed class PrivacyMaskPicture
{
    /// <summary>The widest picture drawn: a larger frame takes it scaled up by whole pixels, which keeps every black pixel black.</summary>
    public const int MaxWidth = 1280;

    private readonly bool[] _black;

    private PrivacyMaskPicture(int width, int height, bool[] black)
    {
        Width = width;
        Height = height;
        _black = black;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Whether the pixel at column <paramref name="x"/>, row <paramref name="y"/> is black.</summary>
    public bool IsBlack(int x, int y) => _black[(y * Width) + x];

    /// <summary>
    /// Draws <paramref name="masks"/> (each a polygon of fractions of the whole picture) on a plane of <paramref name="width"/> by
    /// <paramref name="height"/> pixels that shows the part <paramref name="window"/> of the picture (fractions too; the whole
    /// picture when null, as for a frame; a crop's place for a crop).
    /// </summary>
    public static PrivacyMaskPicture Draw(IReadOnlyList<IReadOnlyList<ZonePoint>> masks, int width, int height, PictureWindow? window = null)
    {
        ArgumentNullException.ThrowIfNull(masks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        PictureWindow place = window ?? PictureWindow.Whole;
        var black = new bool[width * height];
        foreach (IReadOnlyList<ZonePoint> mask in masks)
        {
            if (mask.Count < 3)
            {
                continue;
            }

            // In pixels of this plane.
            var points = new (double X, double Y)[mask.Count];
            for (int i = 0; i < mask.Count; i++)
            {
                points[i] = ((mask[i].X - place.X) / place.Width * width, (mask[i].Y - place.Y) / place.Height * height);
            }

            Fill(points, width, height, black);
            for (int i = 0; i < points.Length; i++)
            {
                Edge(points[i], points[(i + 1) % points.Length], width, height, black);
            }
        }

        return new PrivacyMaskPicture(width, height, black);
    }

    /// <summary>Whether any pixel is black: a picture of none needs laying over nothing.</summary>
    public bool Any() => Array.IndexOf(_black, true) >= 0;

    /// <summary>Whether any black pixel lies in <paramref name="part"/> (fractions of the plane), its rim pixels included.</summary>
    public bool Meets(PictureWindow part)
    {
        int left = Math.Clamp((int)Math.Floor(part.X * Width), 0, Width - 1);
        int top = Math.Clamp((int)Math.Floor(part.Y * Height), 0, Height - 1);
        int right = Math.Clamp((int)Math.Ceiling((part.X + part.Width) * Width) - 1, 0, Width - 1);
        int bottom = Math.Clamp((int)Math.Ceiling((part.Y + part.Height) * Height) - 1, 0, Height - 1);
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                if (_black[(y * Width) + x])
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The part of the picture an object was ever in, from its box path as the AI host writes it (D8: a version byte 1, then records of
    /// an int32 millisecond and four uint16 fractions × 65535, little-endian), grown by half its size each way, as a crop's context
    /// picture is cut wider than the object. Null for a path that is missing or unreadable: then where it was is not known.
    /// </summary>
    public static PictureWindow? ObjectReach(ReadOnlySpan<byte> boxPath)
    {
        const int Record = 12;
        if (boxPath.Length < 1 + Record || boxPath[0] != 1)
        {
            return null;
        }

        double x1 = 1, y1 = 1, x2 = 0, y2 = 0;
        for (int at = 1; at + Record <= boxPath.Length; at += Record)
        {
            ReadOnlySpan<byte> record = boxPath[at..];
            double a = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) / 65535.0;
            double b = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]) / 65535.0;
            double c = BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) / 65535.0;
            double d = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]) / 65535.0;
            x1 = Math.Min(x1, Math.Min(a, c));
            y1 = Math.Min(y1, Math.Min(b, d));
            x2 = Math.Max(x2, Math.Max(a, c));
            y2 = Math.Max(y2, Math.Max(b, d));
        }

        double growX = (x2 - x1) / 2, growY = (y2 - y1) / 2;
        double left = Math.Max(0, x1 - growX), top = Math.Max(0, y1 - growY);
        double right = Math.Min(1, x2 + growX), bottom = Math.Min(1, y2 + growY);
        return new PictureWindow(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    /// <summary>The picture as a PNG: one bit a pixel, palette black and clear (the clear entry first).</summary>
    public byte[] ToPng()
    {
        int rowBytes = (Width + 7) / 8;
        var raw = new byte[(rowBytes + 1) * Height];
        for (int y = 0; y < Height; y++)
        {
            int start = y * (rowBytes + 1);
            raw[start] = 0; // filter: none
            for (int x = 0; x < Width; x++)
            {
                if (_black[(y * Width) + x])
                {
                    raw[start + 1 + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(0), Width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        header[8] = 1;  // bits a pixel
        header[9] = 3;  // palette
        Chunk(png, "IHDR", header);
        Chunk(png, "PLTE", [0, 0, 0, 0, 0, 0]);
        Chunk(png, "tRNS", [0, 255]);
        Chunk(png, "IDAT", compressed.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    /// <summary>The PNG as a <c>data:</c> address, which ffmpeg reads as an input with no file behind it.</summary>
    public string ToDataAddress() => "data:image/png;base64," + Convert.ToBase64String(ToPng());

    /// <summary>The size to draw a camera's masks at for a frame of <paramref name="width"/> by <paramref name="height"/>: that size, or scaled down to <see cref="MaxWidth"/>.</summary>
    public static (int Width, int Height) SizeFor(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (width <= MaxWidth)
        {
            return (width, height);
        }

        return (MaxWidth, Math.Max(1, (int)Math.Ceiling((double)height * MaxWidth / width)));
    }

    /// <summary>Every pixel whose centre is inside the polygon (even-odd), row by row.</summary>
    private static void Fill((double X, double Y)[] points, int width, int height, bool[] black)
    {
        var crossings = new List<double>();
        for (int y = 0; y < height; y++)
        {
            double centre = y + 0.5;
            crossings.Clear();
            for (int i = 0; i < points.Length; i++)
            {
                (double X, double Y) a = points[i];
                (double X, double Y) b = points[(i + 1) % points.Length];
                if ((a.Y <= centre) != (b.Y <= centre))
                {
                    crossings.Add(a.X + ((centre - a.Y) / (b.Y - a.Y) * (b.X - a.X)));
                }
            }

            crossings.Sort();
            for (int k = 0; k + 1 < crossings.Count; k += 2)
            {
                int from = Math.Max(0, (int)Math.Ceiling(crossings[k] - 0.5));
                int to = Math.Min(width - 1, (int)Math.Floor(crossings[k + 1] - 0.5));
                for (int x = from; x <= to; x++)
                {
                    black[(y * width) + x] = true;
                }
            }
        }
    }

    /// <summary>Every pixel the edge passes through, however little of it (a supercover walk), so that the rim is black too.</summary>
    private static void Edge((double X, double Y) a, (double X, double Y) b, int width, int height, bool[] black)
    {
        double length = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        // Steps of a quarter pixel: no pixel the line crosses is stepped over, and each touched pixel is marked with its neighbours
        // across a corner the line grazes.
        int steps = Math.Max(1, (int)Math.Ceiling(length * 4));
        for (int s = 0; s <= steps; s++)
        {
            double t = (double)s / steps;
            double x = a.X + ((b.X - a.X) * t);
            double y = a.Y + ((b.Y - a.Y) * t);
            Mark(x, y, width, height, black);
            // On a pixel's edge or corner, the pixels on each side are touched too.
            if (x == Math.Floor(x))
            {
                Mark(x - 1, y, width, height, black);
            }

            if (y == Math.Floor(y))
            {
                Mark(x, y - 1, width, height, black);
            }
        }
    }

    private static void Mark(double x, double y, int width, int height, bool[] black)
    {
        int column = (int)Math.Floor(x);
        int row = (int)Math.Floor(y);
        if (column >= 0 && column < width && row >= 0 && row < height)
        {
            black[(row * width) + column] = true;
        }
    }

    private static void Chunk(Stream png, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        png.Write(number);
        byte[] typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        png.Write(typeBytes);
        png.Write(data);
        uint crc = Crc32(typeBytes, 0xFFFFFFFFu);
        crc = Crc32(data, crc) ^ 0xFFFFFFFFu;
        BinaryPrimitives.WriteUInt32BigEndian(number, crc);
        png.Write(number);
    }

    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static uint Crc32(byte[] bytes, uint crc)
    {
        foreach (byte b in bytes)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc;
    }
}

/// <summary>A part of the whole picture, as fractions of it from its top left: the whole picture for a frame, a crop's place for a crop.</summary>
public readonly record struct PictureWindow(double X, double Y, double Width, double Height)
{
    public static PictureWindow Whole { get; } = new(0, 0, 1, 1);
}
