namespace Bullseye.Ai.Domain.Faces;

/// <summary>
/// What the AI host knows of the faces module (1h): its id, its model tasks, its enrichment kind and its constants (the 1h spike's picks,
/// the 1h spike notes). The core names no module: only the faces code reads these.
/// </summary>
public static class FaceModule
{
    /// <summary>Its manifest id.</summary>
    public const string Id = "faces";

    /// <summary>Its enrichments' kind: one per face crop kept (D6).</summary>
    public const string Kind = "face";

    /// <summary>The model library's task of the face detector (<c>models.json</c>, the manifest's <c>models</c>).</summary>
    public const string DetectTask = "face_detect";

    /// <summary>The model library's task of the face embedder.</summary>
    public const string EmbedTask = "face_embed";

    /// <summary>
    /// The setting of the least face height, in the main frame's pixels of the detector's box (<c>faces.min_size</c>). A face below it is
    /// neither aligned nor embedded.
    /// </summary>
    public const string MinSizeSetting = "faces.min_size";

    /// <summary>D3: the best this many face crops of a job are embedded, by quality (<see cref="FaceQuality"/>).</summary>
    public const int BestCrops = 3;

    /// <summary>
    /// The face detector's largest square canvas: SCRFD-500M at 320 (the spike's pick, 2026-11-23: 21 ms on the owner's server against 84
    /// at 640). A smaller region gets a canvas of its own size (<see cref="FaceCanvas"/>).
    /// </summary>
    public const int DetectorInput = 320;

    /// <summary>
    /// How much the track's box is widened on each side, as a share of its size, before faces are looked for in it: the spike's cut-out
    /// margin (<c>faces_bench.py cut_out</c>), so a head at the box's edge is still inside.
    /// </summary>
    public const double TargetMargin = 0.1;
}
