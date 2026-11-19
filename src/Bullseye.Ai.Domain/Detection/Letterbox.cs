namespace Bullseye.Ai.Domain.Detection;

/// <summary>
/// How a frame is brought to a model's input size, and how a box in the input comes back to the frame (Task 1's Step 3):
/// <c>letterbox</c> keeps the aspect, centres the scaled frame and pads with grey 114; <c>stretch</c> scales each axis
/// on its own. Pure: one instance per frame size and entry, reused for every frame of that size.
/// </summary>
public sealed class Letterbox
{
    /// <summary>The grey the padding is filled with, before scaling (the value YOLO's and YOLOX's exports were trained with).</summary>
    public const float PadValue = 114f;

    private readonly int _scaledWidth;
    private readonly int _scaledHeight;
    private readonly int _offsetX;
    private readonly int _offsetY;
    private readonly int[] _x0;
    private readonly int[] _x1;
    private readonly float[] _tx;
    private readonly int[] _y0;
    private readonly int[] _y1;
    private readonly float[] _ty;

    private Letterbox(int sourceWidth, int sourceHeight, int inputWidth, int inputHeight, bool letterbox)
    {
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        InputWidth = inputWidth;
        InputHeight = inputHeight;
        if (letterbox)
        {
            float scale = Math.Min((float)inputWidth / sourceWidth, (float)inputHeight / sourceHeight);
            _scaledWidth = Math.Clamp((int)MathF.Round(sourceWidth * scale), 1, inputWidth);
            _scaledHeight = Math.Clamp((int)MathF.Round(sourceHeight * scale), 1, inputHeight);
            _offsetX = (inputWidth - _scaledWidth) / 2;
            _offsetY = (inputHeight - _scaledHeight) / 2;
            ScaleX = scale;
            ScaleY = scale;
        }
        else
        {
            _scaledWidth = inputWidth;
            _scaledHeight = inputHeight;
            ScaleX = (float)inputWidth / sourceWidth;
            ScaleY = (float)inputHeight / sourceHeight;
        }

        PadX = _offsetX;
        PadY = _offsetY;
        (_x0, _x1, _tx) = Taps(sourceWidth, _scaledWidth);
        (_y0, _y1, _ty) = Taps(sourceHeight, _scaledHeight);
    }

    public int SourceWidth { get; }

    public int SourceHeight { get; }

    public int InputWidth { get; }

    public int InputHeight { get; }

    /// <summary>Input pixels per frame pixel, across.</summary>
    public float ScaleX { get; }

    /// <summary>Input pixels per frame pixel, down.</summary>
    public float ScaleY { get; }

    /// <summary>The padding left of the frame in the input, in input pixels (0 for stretch).</summary>
    public float PadX { get; }

    /// <summary>The padding above the frame in the input, in input pixels (0 for stretch).</summary>
    public float PadY { get; }

    /// <exception cref="ArgumentOutOfRangeException">A size is not positive.</exception>
    /// <exception cref="ArgumentException">The resize mode is neither letterbox nor stretch.</exception>
    public static Letterbox For(int sourceWidth, int sourceHeight, int inputWidth, int inputHeight, string resize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputHeight);
        return resize switch
        {
            ModelEntry.LetterboxResize => new Letterbox(sourceWidth, sourceHeight, inputWidth, inputHeight, letterbox: true),
            ModelEntry.StretchResize => new Letterbox(sourceWidth, sourceHeight, inputWidth, inputHeight, letterbox: false),
            _ => throw new ArgumentException($"The resize mode '{resize}' is neither '{ModelEntry.LetterboxResize}' nor '{ModelEntry.StretchResize}'.", nameof(resize)),
        };
    }

    /// <summary>
    /// The input a frame gets from a model with a dynamic input (<see cref="ModelEntry.Stride"/>), as Ultralytics' rect inference
    /// sizes it: the frame scaled to fit <paramref name="maxWidth"/> x <paramref name="maxHeight"/> keeping its aspect, then each
    /// side rounded up to a multiple of <paramref name="stride"/>, never past the maximum. 640 x 360 gives 640 x 384, 704 x 576
    /// gives 640 x 544 and 360 x 640 gives 384 x 640 (with a maximum of 640 x 640 and a stride of 32). Exact in integers, so a
    /// side that scales to a multiple of the stride stays that multiple.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A size or the stride is not positive.</exception>
    public static (int Width, int Height) InputFor(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight, int stride)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sourceHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHeight);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stride);

        // The scale is maxWidth / sourceWidth when the width limits (sourceWidth * maxHeight >= sourceHeight * maxWidth), else
        // maxHeight / sourceHeight; each side is ceil(side * scale / stride) * stride, here as one integer division.
        long w = sourceWidth;
        long h = sourceHeight;
        (long numerator, long denominator) = w * maxHeight >= h * maxWidth ? (maxWidth, w) : (maxHeight, h);
        int Side(long side, int max) => (int)Math.Clamp(((side * numerator) + (denominator * stride) - 1) / (denominator * stride) * stride, stride, Math.Max(stride, max));
        return (Side(w, maxWidth), Side(h, maxHeight));
    }

    /// <summary>
    /// Fills a planar (CHW) float input from a packed BGR24 frame: bilinear scaling, the channel order, then
    /// <c>(value × scale − mean) / std</c> per channel. The padding gets <see cref="PadValue"/> through the same arithmetic.
    /// </summary>
    /// <exception cref="ArgumentException">A buffer is too short, or the channel order is neither rgb nor bgr.</exception>
    public void Fill(ReadOnlySpan<byte> bgr, Span<float> input, string channelOrder, float scale, float[]? mean, float[]? std)
    {
        int plane = InputWidth * InputHeight;
        if (bgr.Length < SourceWidth * SourceHeight * 3)
        {
            throw new ArgumentException("The frame is shorter than its size.", nameof(bgr));
        }

        if (input.Length < plane * 3)
        {
            throw new ArgumentException("The input is shorter than three planes of the model's size.", nameof(input));
        }

        // Plane p of the input takes source channel source[p] (0 B, 1 G, 2 R).
        ReadOnlySpan<int> source = channelOrder switch
        {
            ModelEntry.Rgb => [2, 1, 0],
            ModelEntry.Bgr => [0, 1, 2],
            _ => throw new ArgumentException($"The channel order '{channelOrder}' is neither '{ModelEntry.Rgb}' nor '{ModelEntry.Bgr}'.", nameof(channelOrder)),
        };

        int stride = SourceWidth * 3;
        for (int p = 0; p < 3; p++)
        {
            float a = scale / (std is null ? 1f : std[p]);
            float b = -(mean is null ? 0f : mean[p]) / (std is null ? 1f : std[p]);
            float pad = (PadValue * a) + b;
            int channel = source[p];
            Span<float> target = input.Slice(p * plane, plane);
            for (int y = 0; y < InputHeight; y++)
            {
                Span<float> row = target.Slice(y * InputWidth, InputWidth);
                int sy = y - _offsetY;
                if (sy < 0 || sy >= _scaledHeight)
                {
                    row.Fill(pad);
                    continue;
                }

                int top = _y0[sy] * stride;
                int bottom = _y1[sy] * stride;
                float ty = _ty[sy];
                row[.._offsetX].Fill(pad);
                row[(_offsetX + _scaledWidth)..].Fill(pad);
                for (int sx = 0; sx < _scaledWidth; sx++)
                {
                    int left = (_x0[sx] * 3) + channel;
                    int right = (_x1[sx] * 3) + channel;
                    float tx = _tx[sx];
                    float upper = bgr[top + left] + ((bgr[top + right] - bgr[top + left]) * tx);
                    float lower = bgr[bottom + left] + ((bgr[bottom + right] - bgr[bottom + left]) * tx);
                    row[_offsetX + sx] = ((upper + ((lower - upper) * ty)) * a) + b;
                }
            }
        }
    }

    /// <summary>A box in pixels of the model's input, back in fractions of the frame, clamped to 0..1.</summary>
    public Box ToFrame(float x1, float y1, float x2, float y2) => new(
        Math.Clamp((x1 - PadX) / ScaleX / SourceWidth, 0f, 1f),
        Math.Clamp((y1 - PadY) / ScaleY / SourceHeight, 0f, 1f),
        Math.Clamp((x2 - PadX) / ScaleX / SourceWidth, 0f, 1f),
        Math.Clamp((y2 - PadY) / ScaleY / SourceHeight, 0f, 1f));

    /// <summary>For each of <paramref name="scaled"/> target pixels, the two source pixels it lies between and the weight of the second.</summary>
    private static (int[] First, int[] Second, float[] Weight) Taps(int sourceSize, int scaled)
    {
        var first = new int[scaled];
        var second = new int[scaled];
        var weight = new float[scaled];
        for (int i = 0; i < scaled; i++)
        {
            float at = ((i + 0.5f) * sourceSize / scaled) - 0.5f;
            int lower = Math.Clamp((int)MathF.Floor(at), 0, sourceSize - 1);
            first[i] = lower;
            second[i] = Math.Min(lower + 1, sourceSize - 1);
            weight[i] = Math.Clamp(at - lower, 0f, 1f);
        }

        return (first, second, weight);
    }
}
