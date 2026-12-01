using System.Text.Json;
using System.Text.Json.Nodes;
using Bullseye.Control.Domain.Faces;

namespace Bullseye.Control.Host.Faces;

/// <summary>
/// A stored face row's value as the faces code reads it (the AI host's <c>value_json</c>, with the job the control host adds): its
/// quality and the quality's parts, whether it is small, its body check and its job. The one reader of that value, so the recognition
/// floor (<see cref="FaceClarity"/>) is judged the same way wherever a face is read: the ingest's decision, the groups of unknown faces,
/// the listings and the sample check. A value that cannot be read is a face of quality 0: unclear.
/// </summary>
internal sealed record StoredFace(double Quality, bool Small, double? Body, bool BodyLinked, string? Job, FaceFactors? Factors)
{
    /// <summary>The key of the value that names the job the face came from.</summary>
    public const string JobKey = "job";

    /// <summary>The face's height on the main stream's picture, in pixels (the detector's box); 0 when not stored.</summary>
    public int SizePx { get; init; }

    /// <summary>Why the face is too unclear to recognise; null when it is clear.</summary>
    public FaceUnclear? Unclear => FaceClarity.Judge(Quality, Factors);

    /// <summary>Whether the face may be recognised.</summary>
    public bool Clear => FaceClarity.IsClear(Quality);

    /// <summary>The face of a stored value.</summary>
    public static StoredFace Of(string? json) => Of(Parse(json));

    /// <summary>The face of a parsed value.</summary>
    public static StoredFace Of(JsonObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        FaceFactors? factors = value["factors"] is JsonObject parts
            && Number(parts, "size") is { } size && Number(parts, "sharpness") is { } sharpness
            && Number(parts, "frontal") is { } frontal && Number(parts, "detector") is { } detector
                ? new FaceFactors(size, sharpness, frontal, detector)
                : null;
        return new StoredFace(Number(value, "quality") ?? 0, Flag(value, "small"), Number(value, "body"), Flag(value, "body_linked"),
            value[JobKey] is JsonValue job && job.TryGetValue(out string? jobId) ? jobId : null, factors)
        {
            SizePx = (int)(Number(value, "size_px") ?? 0),
        };
    }

    /// <summary>A stored value as a JSON object; an empty one when it is missing or not an object.</summary>
    public static JsonObject Parse(string? json)
    {
        try
        {
            return JsonNode.Parse(string.IsNullOrEmpty(json) ? "{}" : json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The reason as the web contract names it.</summary>
    public static string Code(FaceUnclear reason) => reason switch
    {
        FaceUnclear.Small => "small",
        FaceUnclear.Blurred => "blurred",
        FaceUnclear.Turned => "turned",
        FaceUnclear.Unsure => "unsure",
        FaceUnclear.Gone => "gone",
        _ => "low_quality",
    };

    /// <summary>A flag of a value: true only when it is the JSON <c>true</c>.</summary>
    public static bool Flag(JsonObject value, string key) => value[key] is JsonValue node && node.TryGetValue(out bool flag) && flag;

    private static double? Number(JsonObject value, string key) =>
        value[key] is JsonValue node && node.TryGetValue(out double number) && double.IsFinite(number) ? number : null;
}
