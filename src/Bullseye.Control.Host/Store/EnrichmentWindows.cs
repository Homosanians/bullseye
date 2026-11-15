using System.Globalization;
using System.Text.Json;
using Bullseye.Control.Domain.Analysis;

namespace Bullseye.Control.Host.Store;

/// <summary>
/// Where an enrichment's crop and context picture were cut from, in fractions of the frame: the part of the picture a
/// camera's privacy masks are laid over them for. Kept as <c>{"crop":[x,y,w,h],"context":[x,y,w,h]}</c> in <c>enrichments.windows</c>;
/// either is null when the AI host did not say (an older one) or the picture was not made.
/// </summary>
public readonly record struct EnrichmentWindows(PictureWindow? Crop, PictureWindow? Context)
{
    /// <summary>The windows as the AI host sent them: four fractions each, anything else none.</summary>
    public static EnrichmentWindows Of(IReadOnlyList<float>? crop, IReadOnlyList<float>? context) => new(Window(crop), Window(context));

    /// <summary>The windows as kept; null when there is neither.</summary>
    public string? Text => Crop is null && Context is null
        ? null
        : JsonSerializer.Serialize(new Dictionary<string, double[]?> { ["crop"] = Values(Crop), ["context"] = Values(Context) });

    /// <summary>The windows of a kept text; none for null or text that is not theirs.</summary>
    public static EnrichmentWindows Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return default;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return new EnrichmentWindows(Read(document.RootElement, "crop"), Read(document.RootElement, "context"));
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static PictureWindow? Read(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement values) || values.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        float[] read = [.. values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Number).Select(value => (float)value.GetDouble())];
        return Window(read);
    }

    /// <summary>Four finite fractions with a width and a height: clamped into the frame. Anything else is no window.</summary>
    private static PictureWindow? Window(IReadOnlyList<float>? values)
    {
        if (values is not { Count: 4 } || values.Any(value => !float.IsFinite(value)) || values[2] <= 0 || values[3] <= 0)
        {
            return null;
        }

        double x = Math.Clamp(values[0], 0, 1), y = Math.Clamp(values[1], 0, 1);
        double right = Math.Clamp(values[0] + values[2], 0, 1), bottom = Math.Clamp(values[1] + values[3], 0, 1);
        return right > x && bottom > y ? new PictureWindow(x, y, right - x, bottom - y) : null;
    }

    private static double[]? Values(PictureWindow? window) =>
        window is { } part ? [Round(part.X), Round(part.Y), Round(part.Width), Round(part.Height)] : null;

    private static double Round(double value) => double.Parse(value.ToString("0.######", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
