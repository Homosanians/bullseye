using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;

namespace Bullseye.Ai.Testing;

/// <summary>
/// The CI fake detector (D19): every connected patch of saturated magenta is class 0 and of saturated cyan class 1, mapped
/// through the entry's label map (person and vehicle in <c>colorblob.models.json</c>). Deterministic, with no model: the e2e
/// and pipeline tests run on CameraSim's walker camera with it. The frame is read on a grid of every second pixel, so a
/// block survives the encoder's chroma blur; the box is the patch's extent, the score its fill of the box.
/// </summary>
public sealed class ColorBlobDetector : IDetector
{
    public const int Magenta = 0;
    public const int Cyan = 1;

    private const int Step = 2;
    private const int MinimumCells = 24;

    private readonly ModelEntry _entry;
    private readonly LabelMap _labels;

    public ColorBlobDetector(ModelEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entry = entry;
        _labels = new LabelMap(entry.Classes);
    }

    public string Model => _entry.Name;

    public string ModelVersion => _entry.Version;

    public string Family => ColorBlobFamily.FamilyName;

    public string Device => "fake";

    public int InputWidth => _entry.InputWidth;

    public int InputHeight => _entry.InputHeight;

    public IReadOnlyList<Detection> Detect(DecodedFrame frame, float floor)
    {
        ArgumentNullException.ThrowIfNull(frame);
        int across = frame.Width / Step;
        int down = frame.Height / Step;
        var colour = new sbyte[across * down];
        ReadOnlySpan<byte> bgr = frame.Bgr.Span;
        for (int gy = 0; gy < down; gy++)
        {
            for (int gx = 0; gx < across; gx++)
            {
                int at = (((gy * Step) * frame.Width) + (gx * Step)) * 3;
                colour[(gy * across) + gx] = Classify(bgr[at], bgr[at + 1], bgr[at + 2]);
            }
        }

        var raw = new List<RawDetection>();
        var seen = new bool[colour.Length];
        var queue = new Queue<int>();
        for (int start = 0; start < colour.Length; start++)
        {
            if (seen[start] || colour[start] < 0)
            {
                continue;
            }

            sbyte cls = colour[start];
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, cells = 0;
            seen[start] = true;
            queue.Enqueue(start);
            while (queue.TryDequeue(out int cell))
            {
                int x = cell % across;
                int y = cell / across;
                cells++;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
                Visit(x - 1, y);
                Visit(x + 1, y);
                Visit(x, y - 1);
                Visit(x, y + 1);
            }

            if (cells < MinimumCells)
            {
                continue;
            }

            float fill = (float)cells / ((maxX - minX + 1) * (maxY - minY + 1));
            float score = Math.Min(0.95f, 0.5f + (0.5f * fill));
            if (score >= floor)
            {
                raw.Add(new RawDetection(minX * Step, minY * Step, (maxX + 1) * Step, (maxY + 1) * Step, score, cls));
            }

            void Visit(int x, int y)
            {
                if (x < 0 || y < 0 || x >= across || y >= down)
                {
                    return;
                }

                int next = (y * across) + x;
                if (!seen[next] && colour[next] == cls)
                {
                    seen[next] = true;
                    queue.Enqueue(next);
                }
            }
        }

        // Boxes are in frame pixels here: a stretch "input" of the frame's own size maps them to fractions.
        var detections = new List<Detection>(raw.Count);
        _labels.MapInto(raw, Letterbox.For(frame.Width, frame.Height, frame.Width, frame.Height, ModelEntry.StretchResize), detections);
        return detections;
    }

    public void Dispose()
    {
    }

    private static sbyte Classify(byte b, byte g, byte r)
    {
        if (r >= 160 && b >= 160 && g <= 100)
        {
            return Magenta;
        }

        if (g >= 160 && b >= 160 && r <= 100)
        {
            return Cyan;
        }

        return -1;
    }
}
